using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Pipeline;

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
    SalidaClients clients,
    OAuth2Tokens tokens,
    ILogger<SalidaHandler> logger)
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
                // Existe pero está mal configurada (p. ej. falta la credencial). El motivo no va en la respuesta:
                // está en /edge/status y en el registro. La llave lleva el negocio: la de otro sigue dando 404.
                if (data.OutboundInvalidas.Contains(EdgeData.OutboundKey(tid, conexion))) await Fail(409, "invalid_connection");
                else await Fail(404, "unknown_connection");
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
        catch (Exception ex)
        {
            // FCC siempre recibe X-Fcc-Error si el ERP no contestó, y el registro guarda el código real (AV-20).
            (var status, error) = Errores.Clasificar(ctx, ex);
            if (status == 500) logger.LogError(ex, "Error interno en la salida {Conexion}, traza {TraceId}", conexion, traceId);
            if (ctx.Response.HasStarted) throw;
            ctx.Response.Clear();
            ctx.Response.Headers["X-Correlation-Id"] = traceId;
            if (error == "client_closed") ctx.Response.StatusCode = status;
            else await Fail(status, error);
        }
        finally
        {
            // FCC cortó antes de recibir la respuesta: sin esto quedaba guardada como 200.
            if (error is null && !ctx.Response.HasStarted && ctx.RequestAborted.IsCancellationRequested)
            {
                error = "client_closed";
                ctx.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }

            // Atributos de la traza (COR-06): la conexión hace de route_id, como en el registro.
            Activity.Current?.SetTag("fcc.tenant_id", tenantId?.ToString())
                .SetTag("fcc.route_id", conexion.Length > 0 ? conexion : null)
                .SetTag("fcc.direction", "out");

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
        // 8. Se reintenta lo que se puede repetir sin efectos: GET, HEAD, o con Idempotency-Key si el sistema la reconoce
        //    (CAMBIOS-GATEWAY-13). Lo demás, solo si no se pudo abrir la conexión: ver SinConexion.
        var retriable = HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            || (connection.ReconoceIdempotencia && ctx.Request.Headers["Idempotency-Key"].ToString().Length > 0);
        var timeoutMs = contrato is not null && connection.ContractTimeouts.TryGetValue(contrato, out var t) ? t : connection.TimeoutMs;
        var client = clients.For(connection);
        // 5. Traza propia hacia el ERP: no recibe la de FCC. La misma en todos los intentos.
        var erpTraceparent = $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01";

        // 6b. oauth2_cc: la URL del token pasa por la misma revisión que el destino (HTTPS, allowed_hosts, IP),
        //     y al conectar por la misma revisión SSRF. Si no, pedir el token sería otra forma de llegar a la red interna.
        async Task<string?> TokenAsync(string? rechazado)
        {
            try
            {
                return await tokens.ObtenerAsync(connection, client, rechazado, ctx.RequestAborted);
            }
            catch (TokenUnavailableException ex)
            {
                AvisarFalla(connection, connection.OAuth2!.TokenUrl, "token_unavailable", ex.Message);
                await fail(502, "token_unavailable");
            }
            catch (Exception ex) when (IsBlocked(ex))
            {
                AvisarFalla(connection, connection.OAuth2!.TokenUrl, "destination_blocked", Causa(ex));
                await fail(403, "destination_blocked");
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
            }
            return null;
        }

        string? token = null;
        var tokenRenovado = false;
        if (connection.OAuth2 is not null)
        {
            if (!DestinoPermitido(connection, connection.OAuth2.TokenUrl))
            {
                await fail(403, "destination_blocked");
                return CallOutcome.Neutral;
            }
            token = await TokenAsync(null);
            if (token is null) return CallOutcome.Neutral;      // el servidor de tokens no es el ERP
        }

        for (var attempt = 0; ; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            attemptCts.CancelAfter(timeoutMs);
            using var request = BuildRequest(ctx, connection, target, body, erpTraceparent, token);
            string? failure;
            string causa;
            var sinConexion = false;
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);
                var status = (int)response.StatusCode;

                // Un 401 con oauth2_cc: el token venció o lo revocaron. Uno nuevo y un solo reintento, aunque la llamada
                // no se pueda repetir: con 401 el ERP no hizo nada. No cuenta como reintento.
                if (status == 401 && connection.OAuth2 is not null && !tokenRenovado)
                {
                    tokenRenovado = true;
                    token = await TokenAsync(token);
                    if (token is null) return CallOutcome.Neutral;
                    attempt--;
                    continue;
                }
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
                AvisarFalla(connection, target, "destination_blocked", Causa(ex));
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
                causa = $"sin respuesta en {timeoutMs} ms";
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                failure = "upstream_unreachable";
                causa = Causa(ex);
                sinConexion = SinConexion(ex);
            }

            if ((retriable || sinConexion) && attempt < options.MaxRetries)
            {
                try { await BackoffAsync(attempt, ctx.RequestAborted); }
                catch (OperationCanceledException) { return CallOutcome.Neutral; }
                continue;
            }
            AvisarFalla(connection, target, failure, causa);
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

        return DestinoPermitido(c, target) ? target : null;
    }

    /// <summary>
    /// Lo que se revisa antes de conectar, para el destino y para la URL del token de oauth2_cc:
    /// HTTPS (HTTP solo en un sistema de prueba), host en allowed_hosts y que una IP escrita no sea interna.
    /// La IP a la que resuelve un nombre se revisa al conectar (SsrfGuard).
    /// </summary>
    public static bool DestinoPermitido(OutboundConnection c, Uri destino)
    {
        if (destino.Scheme != Uri.UriSchemeHttps && !(c.EsSistemaPrueba && destino.Scheme == Uri.UriSchemeHttp))
            return false;
        if (!c.AllowedHosts.Contains(destino.IdnHost, StringComparer.OrdinalIgnoreCase))
            return false;
        if (System.Net.IPAddress.TryParse(destino.IdnHost.Trim('[', ']'), out var ip) && SsrfGuard.IsBlocked(ip, c.EsSistemaPrueba))
            return false;
        return true;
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
            if (valor.Split('/', '\\').Any(p => p.Split(';')[0] is "." or "..")) return null;   // ..;x es .. en Tomcat y Jetty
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

    private static HttpRequestMessage BuildRequest(HttpContext ctx, OutboundConnection c, Uri target, byte[] body, string traceparent,
        string? token)
    {
        var request = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
        // DELETE lleva un cuerpo aunque esté vacío: sin él, .NET lo repite por su cuenta (hasta 4 envíos) si el sistema
        // corta sin responder, y ese reintento no pasa por la regla 8.
        if (body.Length > 0 || HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method)
            || HttpMethods.IsPatch(ctx.Request.Method) || HttpMethods.IsDelete(ctx.Request.Method))
            request.Content = new ByteArrayContent(body);

        foreach (var (name, value) in ctx.Request.Headers)
        {
            if (DroppedRequestHeaders.Contains(name) || name.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)
                || (c.AuthStrategy is "api_key" or "hmac" && name.Equals(c.AuthHeader, StringComparison.OrdinalIgnoreCase))
                || (c.Hmac is not null && name.Equals(c.Hmac.TimestampHeader, StringComparison.OrdinalIgnoreCase)))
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
            case "oauth2_cc":
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                break;
            case "hmac":
                var (firma, timestamp) = FirmaHmac(c.Secret ?? "", body, DateTimeOffset.UtcNow);
                request.Headers.TryAddWithoutValidation(c.Hmac!.Header, c.Hmac.Prefix + firma);
                request.Headers.TryAddWithoutValidation(c.Hmac.TimestampHeader, timestamp);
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

    /// <summary>Un aviso por llamada fallida, ya sin reintentos. Solo el host: la ruta puede traer datos de una persona.</summary>
    private void AvisarFalla(OutboundConnection c, Uri destino, string error, string causa) =>
        logger.LogWarning("Salida {Tenant}/{Conexion} hacia {Host}: {Error}. {Causa}", c.TenantId, c.Conexion, destino.IdnHost, error, causa);

    /// <summary>
    /// Por qué no se pudo llamar (DNS, conexión rechazada, certificado...). El mensaje solo se usa si es de la conexión o de
    /// TLS: los de HTTP pueden repetir parte de la respuesta del ERP.
    /// </summary>
    public static string Causa(Exception ex)
    {
        var tipo = ex is HttpRequestException http ? http.HttpRequestError.ToString() : ex.GetType().Name;
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is SocketException or AuthenticationException or DestinationBlockedException) return $"{tipo}: {e.Message}";
        return tipo;
    }

    /// <summary>
    /// No se pudo abrir la conexión (DNS, TCP o TLS): al sistema no le llegó la llamada y se puede repetir.
    /// Un tiempo agotado no entra, aunque fuera al conectar: no se distingue de un sistema que la recibió y tardó.
    /// </summary>
    public static bool SinConexion(Exception ex) => ex is HttpRequestException
    {
        HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
    };

    private static bool IsBlocked(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is DestinationBlockedException) return true;
        return false;
    }

    /// <summary>
    /// hex(HMAC-SHA256(secreto, timestamp + "." + cuerpo)), con el timestamp en segundos Unix. Es el formato que la
    /// entrada acepta en /hooks con timestampHeader, así un ERP puede usar el mismo código para firmar y verificar.
    /// </summary>
    public static (string Firma, string Timestamp) FirmaHmac(string secreto, byte[] cuerpo, DateTimeOffset ahora)
    {
        var timestamp = ahora.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firmado = Encoding.UTF8.GetBytes(timestamp + ".").Concat(cuerpo).ToArray();
        return (Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secreto), firmado)), timestamp);
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
