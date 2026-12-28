using System.Diagnostics;
using Fcc.Gateway.Cola;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.RateLimiting;
using Fcc.Gateway.Security;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// Pipeline del gateway dentro de YARP (SPEC-008 §6), en este orden:
/// limpieza de X-Fcc-* → verificación según auth_mode → estado del tenant → límite del plan
/// → encabezados internos → reenvío (o la cola, para Meta, si está activa) → registro.
/// No contiene lógica de ningún cliente ni industria: todo sale de la configuración del esquema edge.
/// </summary>
public sealed class EdgeMiddleware(
    RequestDelegate next,
    EdgeState state,
    TenantRateLimiter limiter,
    TrafficLog log,
    JwtVerifier jwt,
    IConfiguration configuration,
    ILogger<EdgeMiddleware> logger,
    IColaEntrada? cola = null)
{
    private const int MaxBodyBytes = 1024 * 1024;
    // Meta junta varios avisos en un envío de hasta 3 MB. Con un 413 lo reintentaría igual hasta descartarlo (AV-21).
    // nginx.conf tiene el mismo límite para /webhooks/: se cambian juntos.
    private const int MaxMetaBodyBytes = 3 * 1024 * 1024;
    // API pública de FCC, que acepta hasta 64 KiB (CAMBIOS-GATEWAY-15).
    private const int MaxApiBodyBytes = 128 * 1024;

    public async Task InvokeAsync(HttpContext ctx)
    {
        var started = Stopwatch.GetTimestamp();
        var route = ctx.GetReverseProxyFeature().Route.Config;
        var authMode = route.Metadata?.GetValueOrDefault("auth_mode") ?? "none";
        var family = route.Metadata?.GetValueOrDefault("route_family") ?? "default";
        var traceId = Activity.Current?.TraceId.ToString() ?? ctx.TraceIdentifier;
        var data = state.Data;                       // una sola foto para toda la llamada

        ctx.Response.Headers["X-Correlation-Id"] = traceId;
        Verification verification = new(0);
        string? limitState = null;

        try
        {
            // 1. Nadie de afuera puede inyectar encabezados internos.
            foreach (var key in ctx.Request.Headers.Keys.Where(k => k.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)).ToList())
                ctx.Request.Headers.Remove(key);

            // 2. Cuerpo crudo, si la estrategia firma el cuerpo o si es /v1 o un proveedor de WhatsApp: ahí se lee antes de
            //    reenviar para que un cuerpo que se pasa no llegue a FCC ni en parte. Las demás rutas (la consola) pasan sin leerse.
            byte[] body = [];
            int? maximo = authMode switch
            {
                "meta_signature" => MaxMetaBodyBytes,
                "connection" => MaxBodyBytes,
                _ when LimitePorIp.EsApi(ctx.Request.Path) => MaxApiBodyBytes,
                _ when RutaProveedor.Es(ctx.Request.Path) => MaxBodyBytes,
                _ => null,
            };
            if (maximo is { } maxBytes)
            {
                var read = await ReadBodyAsync(ctx, maxBytes);
                if (read is null)
                {
                    verification = Verification.Fail(413, "body_too_large");
                    await RespondAsync(ctx, verification, traceId);
                    return;
                }
                body = read;
            }

            // 3. Identificar y verificar.
            var authorization = ctx.Request.Headers.Authorization.ToString();
            verification = authMode switch
            {
                "meta_signature" => InboundVerifiers.Meta(body, ctx.Request.Headers["X-Hub-Signature-256"],
                    configuration["Meta:AppSecret"] ?? "", data),
                "api_key" => InboundVerifiers.ApiKey(ctx.Request.Headers["X-Api-Key"], data),
                "jwt" => await jwt.VerifyAsync(authorization, ctx.RequestAborted),
                // API pública: JWT si viene Authorization: Bearer; si no, API key.
                "jwt_or_api_key" => authorization.Length > 0
                    ? await jwt.VerifyAsync(authorization, ctx.RequestAborted)
                    : InboundVerifiers.ApiKey(ctx.Request.Headers["X-Api-Key"], data),
                "connection" => InboundVerifiers.Connection(ctx.Request.RouteValues["connectionId"]?.ToString(),
                    body, ctx.Request.Headers, data, DateTimeOffset.UtcNow),
                _ => new Verification(0),
            };

            // 4. Estado del tenant.
            TenantEdge? tenant = null;
            if (verification.Continue && verification.TenantId is { } tenantId)
            {
                if (!data.Tenants.TryGetValue(tenantId, out tenant))
                    verification = verification with { StatusCode = 403, Error = "unknown_tenant" };
                else if (!tenant.IsActive && authMode != "meta_signature")
                    verification = verification with { StatusCode = 403, Error = "tenant_suspended" };
                // Meta con tenant suspendido: se reenvía marcado X-Fcc-Tenant-Status: suspended,
                // para que la ingesta lo guarde sin atenderlo y no se pierda el mensaje.
            }

            // 5. Límite del plan.
            if (verification.Continue && tenant is not null)
            {
                var (st, limit, _) = await limiter.CheckAsync(tenant, family);
                limitState = st == LimitState.Over ? "over" : "ok";
                if (st == LimitState.Over && authMode != "meta_signature")
                {
                    // Los webhooks de Meta nunca se rechazan por plan: se marcan y se dejan pasar (ADR-021 D4).
                    var reset = limit!.WindowSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds() % limit.WindowSeconds;
                    ctx.Response.Headers.RetryAfter = reset.ToString();
                    ctx.Response.Headers["RateLimit-Limit"] = limit.Permits.ToString();
                    ctx.Response.Headers["RateLimit-Remaining"] = "0";
                    ctx.Response.Headers["RateLimit-Reset"] = reset.ToString();
                    limitState = "rejected";
                    verification = verification with { StatusCode = 429, Error = "plan_limit_exceeded" };
                }
            }

            if (!verification.Continue)
            {
                await RespondAsync(ctx, verification, traceId);
                return;
            }

            // 6. Encabezados internos para los servicios de atrás.
            if (verification.TenantId is { } t) ctx.Request.Headers["X-Fcc-Tenant-Id"] = t.ToString();
            if (tenant is not null) ctx.Request.Headers["X-Fcc-Tenant-Status"] = tenant.Status;
            if (verification.CredentialId is { } cred) ctx.Request.Headers["X-Fcc-Credential-Id"] = cred;
            if (verification.TenantMarker is { } marker) ctx.Request.Headers["X-Fcc-Tenant-Marker"] = marker;
            ctx.Request.Headers["X-Fcc-Route-Id"] = route.RouteId;
            ctx.Request.Headers["X-Fcc-Limit-State"] = limitState ?? "ok";
            ctx.Request.Headers["X-Fcc-Replica"] = state.Replica;

            // 7. Meta con la cola activa: se guarda y recién entonces se responde. Nunca un 200 sin confirmación.
            if (cola is not null && authMode == "meta_signature")
            {
                verification = verification with
                {
                    StatusCode = await cola.PublicarAsync(ParaLaCola(ctx, body)) ? 200 : 503,
                };
                if (verification.StatusCode == 503) verification = verification with { Error = "queue_unavailable" };
                ctx.Response.StatusCode = verification.StatusCode;
                await ctx.Response.WriteAsJsonAsync(verification.Error is null
                    ? new { status = "queued", traceId }
                    : (object)new { error = verification.Error, traceId });
                return;
            }

            //    Todo lo demás: reenvío.
            await next(ctx);

            // Ingesta caída o colgada: 503 para que Meta o el proveedor reintente (SPEC-008 RF-03).
            if ((authMode == "meta_signature" || RutaProveedor.Es(ctx.Request.Path)) && !ctx.Response.HasStarted
                && ctx.Features.Get<IForwarderErrorFeature>() is not null)
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
        catch (Exception ex)
        {
            var (status, error) = Errores.Clasificar(ctx, ex);
            verification = verification with { StatusCode = status, Error = error };
            if (status == 500) logger.LogError(ex, "Error interno en la ruta {Route}, traza {TraceId}", route.RouteId, traceId);
            if (ctx.Response.HasStarted) throw;      // ya no se puede cambiar la respuesta: se corta la conexión
            ctx.Response.Clear();
            ctx.Response.Headers["X-Correlation-Id"] = traceId;
            if (error == "client_closed") ctx.Response.StatusCode = status;
            else await RespondAsync(ctx, verification, traceId);
        }
        finally
        {
            // Atributos de la traza (COR-06). Nunca la consulta, los encabezados ni el cuerpo: ver FiltroDeAtributos.
            Activity.Current?.SetTag("fcc.tenant_id", verification.TenantId?.ToString())
                .SetTag("fcc.route_id", route.RouteId)
                .SetTag("fcc.direction", "in");

            // 8. Registro, sin frenar la llamada.
            log.Write(new TrafficEntry(
                DateTimeOffset.UtcNow, state.Replica, verification.TenantId, verification.TenantMarker,
                route.RouteId, verification.CredentialId, ctx.Request.Method, RutaProveedor.ParaRegistro(ctx.Request.Path),
                ctx.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                ctx.Request.ContentLength, limitState, traceId, verification.Error));
        }
    }

    private static MensajeEntrada ParaLaCola(HttpContext ctx, byte[] body)
    {
        var encabezados = ctx.Request.Headers
            .Where(h => h.Key.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)       // los del paso 6: los de afuera ya se quitaron
                || h.Key.Equals("X-Hub-Signature-256", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => h.Value.ToString());
        encabezados["x-ruta"] = ctx.Request.Path;
        if (Activity.Current?.Id is { } traza) encabezados["traceparent"] = traza;
        return new MensajeEntrada(Guid.NewGuid(), body, ctx.Request.ContentType, encabezados, Reparto.Llave(body), DateTimeOffset.UtcNow);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpContext ctx, int maxBytes)
    {
        if (ctx.Request.ContentLength > maxBytes) return null;
        var buffer = new byte[16 * 1024];
        // Un bloque más que el máximo: así el exceso se ve aquí (413) y no como una excepción del búfer (500).
        ctx.Request.EnableBuffering(bufferThreshold: 64 * 1024, bufferLimit: maxBytes + buffer.Length);
        using var ms = new MemoryStream();
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
        {
            if (ms.Length + n > maxBytes) return null;
            ms.Write(buffer, 0, n);
        }
        ctx.Request.Body.Position = 0;           // YARP reenvía el mismo cuerpo
        return ms.ToArray();
    }

    private static Task RespondAsync(HttpContext ctx, Verification v, string traceId)
    {
        ctx.Response.StatusCode = v.StatusCode;
        return ctx.Response.WriteAsJsonAsync(v.StatusCode == 200
            ? new { status = "ignored", reason = v.Error, traceId }
            : (object)new { error = v.Error, traceId });
    }
}
