using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;

namespace Fcc.Gateway.Salida;

public sealed class SalidaOptions
{
    public int MaxRetries { get; init; } = 2;
    public int RetryBaseMs { get; init; } = 200;
    public int CircuitFailures { get; init; } = 5;
    public int CircuitBreakSeconds { get; init; } = 30;
    public int MaxConcurrentPerTenant { get; init; } = 10;
    public int MaxRequestBytes { get; init; } = 1024 * 1024;
    public int MaxResponseBytes { get; init; } = 1024 * 1024;
}

/// <summary>Los dos HttpClient de la salida: uno normal y otro para sistemas de prueba (permite IP privadas).</summary>
public sealed class SalidaClients : IDisposable
{
    public HttpClient Normal { get; } = SsrfGuard.CreateClient(sistemaPrueba: false);
    public HttpClient SistemaPrueba { get; } = SsrfGuard.CreateClient(sistemaPrueba: true);
    public HttpClient For(OutboundConnection c) => c.EsSistemaPrueba ? SistemaPrueba : Normal;

    public void Dispose()
    {
        Normal.Dispose();
        SistemaPrueba.Dispose();
    }
}

/// <summary>
/// Salida hacia el sistema de cada negocio (ADR-021 D6, contrato v1 de CAMBIOS-GATEWAY-6):
/// FCC llama a /salida/{conexion}{ruta} sin host ni clave, y el gateway pone el destino y la credencial.
///
/// FCC distingue dos tipos de respuesta:
/// - El ERP respondió: su código y su cuerpo, con X-Fcc-Upstream-Status.
/// - El gateway no llegó o no dejó pasar: X-Fcc-Error y {"error","traceId"}, sin X-Fcc-Upstream-Status.
/// </summary>
public sealed class SalidaHandler(
    EdgeState state,
    TrafficLog log,
    SalidaOptions options,
    CircuitBreakers circuits,
    Bulkheads bulkheads,
    SalidaClients clients)
{
    // Lo que FCC manda y no debe llegar al ERP. Los X-Fcc-* se quitan aparte.
    private static readonly HashSet<string> DroppedRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Trailer", "Upgrade", "Expect",
        "Proxy-Authorization", "Proxy-Connection", "Content-Length",
        "Authorization", "Cookie", "traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context",
        "Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Real-IP",
    };

    // Lo que el ERP responde y no debe llegar a FCC. Los X-Fcc-* también: el ERP no puede fingir un error del gateway.
    private static readonly HashSet<string> DroppedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Trailer", "Upgrade", "Proxy-Authenticate",
        "Content-Length", "Set-Cookie", "Server", "Alt-Svc",
    };

    public async Task HandleAsync(HttpContext ctx)
    {
        var started = Stopwatch.GetTimestamp();
        // Con el rol de salida se continúa la traza de FCC: es tráfico interno.
        var traceId = Activity.Current?.TraceId.ToString() ?? ctx.TraceIdentifier;
        var data = state.Data;
        var conexion = ctx.Request.RouteValues["conexion"]?.ToString() ?? "";
        var contrato = ctx.Request.Headers["X-Fcc-Contrato"].ToString() is { Length: > 0 and <= 64 } k ? k : null;
        Guid? tenantId = null;
        string? credentialId = null;
        string? error = null;

        ctx.Response.Headers["X-Correlation-Id"] = traceId;

        async Task Fail(int status, string code)
        {
            error = code;
            ctx.Response.StatusCode = status;
            ctx.Response.Headers["X-Fcc-Error"] = code;
            await ctx.Response.WriteAsJsonAsync(new { error = code, traceId });
        }

        try
        {
            // 1. Clave de servicio de FCC. La API key de un negocio no sirve aquí.
            var key = ctx.Request.Headers["X-Fcc-Service-Key"].ToString();
            if (key.Length == 0 || !data.ServiceKeys.TryGetValue(Sha256Hex(key), out var credential))
            {
                await Fail(401, "invalid_service_key");
                return;
            }
            credentialId = credential.CredentialId;

            // 2. Negocio. X-Fcc-Tenant-Id solo se acepta con una clave de servicio válida.
            if (!Guid.TryParse(ctx.Request.Headers["X-Fcc-Tenant-Id"].ToString(), out var tid)
                || !data.Tenants.TryGetValue(tid, out var tenant))
            {
                await Fail(404, "unknown_tenant");
                return;
            }
            tenantId = tid;
            if (!tenant.IsActive)
            {
                await Fail(403, "tenant_suspended");
                return;
            }

            // 3. Conexión del negocio.
            if (!data.Outbound.TryGetValue(EdgeData.OutboundKey(tid, conexion), out var connection))
            {
                await Fail(404, "unknown_connection");
                return;
            }

            // 4. Destino: HTTPS, host permitido. La IP se revisa al conectar (SsrfGuard).
            var target = BuildTarget(connection, ctx.Request);
            if (target is null)
            {
                await Fail(403, "destination_blocked");
                return;
            }

            var body = await ReadBodyAsync(ctx, options.MaxRequestBytes);
            if (body is null)
            {
                await Fail(413, "body_too_large");
                return;
            }

            // 10. Límite de llamadas a la vez por negocio.
            if (!bulkheads.TryEnter(tid))
            {
                await Fail(429, "too_many_outbound");
                return;
            }
            try
            {
                // 9. Circuit breaker por (negocio, host).
                var circuitKey = CircuitBreakers.Key(tid, target.IdnHost);
                if (!circuits.TryEnter(circuitKey))
                {
                    await Fail(503, "circuit_open");
                    return;
                }
                var outcome = CallOutcome.Neutral;
                try
                {
                    outcome = await ForwardAsync(ctx, connection, target, body, contrato, Fail);
                }
                finally
                {
                    circuits.Report(circuitKey, outcome);
                }
            }
            finally
            {
                bulkheads.Exit(tid);
            }
        }
        finally
        {
            // 11. Registro: solo /salida/{conexion}, sin la ruta ni la parte ?...: el mapa del negocio puede poner
            //     el documento de una persona en cualquiera de las dos. El contrato dice qué se pidió.
            log.Write(new TrafficEntry(
                DateTimeOffset.UtcNow, state.Replica, tenantId, null, conexion.Length > 0 ? conexion : null, credentialId,
                ctx.Request.Method, conexion.Length > 0 ? "/salida/" + conexion : "/salida", ctx.Response.StatusCode,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, ctx.Request.ContentLength, null, traceId, error,
                Direction: "out", Contrato: contrato));
        }
    }

    private async Task<CallOutcome> ForwardAsync(HttpContext ctx, OutboundConnection connection, Uri target, byte[] body,
        string? contrato, Func<int, string, Task> fail)
    {
        var method = ctx.Request.Method;
        // 8. Solo se reintenta lo que se puede repetir sin efectos: GET, HEAD o con Idempotency-Key.
        var retriable = HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            || ctx.Request.Headers.ContainsKey("Idempotency-Key");
        var timeoutMs = contrato is not null && connection.ContractTimeouts.TryGetValue(contrato, out var t) ? t : connection.TimeoutMs;
        var client = clients.For(connection);
        // 5. Traza propia hacia el ERP: no recibe la de FCC. La misma en todos los intentos.
        var erpTraceparent = $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01";

        for (var attempt = 0; ; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            attemptCts.CancelAfter(timeoutMs);
            using var request = BuildRequest(ctx, connection, target, body, erpTraceparent);
            string? failure;
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);
                var status = (int)response.StatusCode;
                var unavailable = status is 502 or 503 or 504;
                if (unavailable && retriable && attempt < options.MaxRetries)
                {
                    await BackoffAsync(attempt, ctx.RequestAborted);
                    continue;
                }

                var content = await ReadLimitedAsync(response, options.MaxResponseBytes, attemptCts.Token);
                if (content is null)
                {
                    await fail(502, "upstream_too_large");
                    return CallOutcome.Success;            // el ERP está vivo
                }

                await WriteUpstreamResponseAsync(ctx, response, content);
                return unavailable ? CallOutcome.Failure : CallOutcome.Success;
            }
            catch (Exception ex) when (IsBlocked(ex))
            {
                await fail(403, "destination_blocked");
                return CallOutcome.Neutral;
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
                return CallOutcome.Neutral;                // FCC se fue: no es culpa del ERP
            }
            catch (OperationCanceledException)
            {
                failure = "upstream_timeout";
            }
            catch (HttpRequestException)
            {
                failure = "upstream_unreachable";
            }
            catch (IOException)
            {
                failure = "upstream_unreachable";
            }

            if (retriable && attempt < options.MaxRetries)
            {
                try { await BackoffAsync(attempt, ctx.RequestAborted); }
                catch (OperationCanceledException) { return CallOutcome.Neutral; }
                continue;
            }
            await fail(failure == "upstream_timeout" ? 504 : 502, failure);
            return CallOutcome.Failure;
        }
    }

    /// <summary>base_url + ruta + consulta, o null si el destino no está permitido.</summary>
    public static Uri? BuildTarget(OutboundConnection c, HttpRequest request)
    {
        var basePath = c.BaseUrl.AbsolutePath.TrimEnd('/');
        var path = RutaSegura(request);
        if (path is null) return null;
        if (!Uri.TryCreate(c.BaseUrl.GetLeftPart(UriPartial.Authority) + basePath + path + request.QueryString.Value,
                UriKind.Absolute, out var target))
            return null;

        // La ruta no puede cambiar el host ni salirse de la ruta base (p. ej. con /../).
        if (!string.Equals(target.GetLeftPart(UriPartial.Authority), c.BaseUrl.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            || !(target.AbsolutePath + "/").StartsWith(basePath + "/", StringComparison.Ordinal))
            return null;

        // Solo HTTPS, salvo un sistema de prueba de FCC.
        if (target.Scheme != Uri.UriSchemeHttps && !(c.EsSistemaPrueba && target.Scheme == Uri.UriSchemeHttp))
            return null;

        // El host tiene que estar en la lista de la conexión.
        if (!c.AllowedHosts.Contains(target.IdnHost, StringComparer.OrdinalIgnoreCase))
            return null;

        // Una IP escrita en la URL se revisa ya, sin esperar a conectar.
        if (System.Net.IPAddress.TryParse(target.IdnHost.Trim('[', ']'), out var ip) && SsrfGuard.IsBlocked(ip, c.EsSistemaPrueba))
            return null;

        return target;
    }

    /// <summary>
    /// La ruta tal como la mandó FCC: se toma de RawTarget (sin decodificar), se decodifica UNA vez por segmento
    /// y se vuelve a codificar. Así %252e llega al ERP como %252e y no como %2e.
    /// /salida/{conexion} sin ruta llama a la raíz de base_url, como antes.
    /// null si algún segmento, partido por / o \ ya decodificado, es "." o "..", o trae un carácter de control:
    /// ..%2F, ..%5C y ..\ no pasan aunque el ERP decodifique las barras.
    /// </summary>
    public static string? RutaSegura(HttpRequest request)
    {
        var raw = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw) || raw[0] != '/') return null;
        var q = raw.IndexOf('?');
        if (q >= 0) raw = raw[..q];

        var conexion = request.RouteValues["conexion"]?.ToString();
        if (string.IsNullOrEmpty(conexion)) return null;
        var prefijo = "/salida/" + conexion + "/";
        if (string.Equals(raw, prefijo[..^1], StringComparison.OrdinalIgnoreCase)) return "/";
        if (!raw.StartsWith(prefijo, StringComparison.OrdinalIgnoreCase)) return null;

        var segmentos = raw[prefijo.Length..].Split('/');
        for (var i = 0; i < segmentos.Length; i++)
        {
            var valor = Uri.UnescapeDataString(segmentos[i]);
            if (valor.Any(char.IsControl)) return null;
            if (valor.Split('/', '\\').Any(p => p is "." or "..")) return null;
            segmentos[i] = EscaparSegmento(valor);
        }
        return "/" + string.Join('/', segmentos);
    }

    /// <summary>
    /// Codifica un segmento de ruta según RFC 3986 (pchar): letras, números, - . _ ~ y ! $ &amp; ' ( ) * + , ; = : @
    /// quedan como están; lo demás, incluidos / \ % ? # y los espacios, va como %XX en UTF-8.
    /// Uri.EscapeDataString codificaría también ( ) ' : @ + , ; = y cambiaría rutas válidas,
    /// como las de OData: Clientes('0801').
    /// </summary>
    public static string EscaparSegmento(string valor)
    {
        var sb = new StringBuilder(valor.Length);
        foreach (var b in Encoding.UTF8.GetBytes(valor))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-._~!$&'()*+,;=:@".Contains(c))) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    private static HttpRequestMessage BuildRequest(HttpContext ctx, OutboundConnection c, Uri target, byte[] body, string traceparent)
    {
        var request = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
        if (body.Length > 0 || HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method)
            || HttpMethods.IsPatch(ctx.Request.Method))
            request.Content = new ByteArrayContent(body);

        foreach (var (name, value) in ctx.Request.Headers)
        {
            if (DroppedRequestHeaders.Contains(name) || name.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)
                || (c.AuthStrategy == "api_key" && name.Equals(c.AuthHeader, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)value))
                request.Content?.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)value);
        }

        // 6. Credencial de la conexión. FCC nunca la ve.
        switch (c.AuthStrategy)
        {
            case "api_key":
                request.Headers.TryAddWithoutValidation(c.AuthHeader, c.Secret);
                break;
            case "bearer":
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Secret);
                break;
            case "basic":
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(c.Secret ?? "")));
                break;
        }

        request.Headers.TryAddWithoutValidation("traceparent", traceparent);
        return request;
    }

    private static async Task WriteUpstreamResponseAsync(HttpContext ctx, HttpResponseMessage response, byte[] content)
    {
        var status = (int)response.StatusCode;
        ctx.Response.StatusCode = status;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            if (DroppedResponseHeaders.Contains(name) || name.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)) continue;
            ctx.Response.Headers.Append(name, values.ToArray());
        }
        ctx.Response.Headers["X-Fcc-Upstream-Status"] = status.ToString();

        if (HttpMethods.IsHead(ctx.Request.Method) || status is 204 or 304) return;
        ctx.Response.ContentLength = content.Length;
        await ctx.Response.Body.WriteAsync(content, ctx.RequestAborted);
    }

    /// <summary>Cuerpo del ERP con límite. null si pasa del límite.</summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpResponseMessage response, int max, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > max) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + n > max) return null;
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>Cuerpo de FCC con límite, en memoria para poder reintentar. null si pasa del límite.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpContext ctx, int max)
    {
        if (ctx.Request.ContentLength > max) return null;
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
        {
            if (ms.Length + n > max) return null;
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private Task BackoffAsync(int attempt, CancellationToken ct) =>
        Task.Delay(options.RetryBaseMs * (1 << attempt) + Random.Shared.Next(0, Math.Max(1, options.RetryBaseMs / 2)), ct);

    private static bool IsBlocked(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is DestinationBlockedException) return true;
        return false;
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
