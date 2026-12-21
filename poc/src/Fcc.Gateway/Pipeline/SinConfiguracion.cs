using System.Diagnostics;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Security;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// CA-12 (CAMBIOS-GATEWAY-8, 3.2): una réplica que arrancó sin PostgreSQL no tiene configuración y falla de forma ordenada.
/// - /healthz responde 200: el proceso está vivo.
/// - /readyz responde 503 no_config: el balanceador (el ALB en AWS) no le manda tráfico.
/// - Cualquier otra llamada responde 503 con X-Fcc-Error: no_config, sin reenviar nada.
/// - /edge/status sigue disponible para ver lastReloadError.
/// No hay caché en disco: guardaría los secretos de los ERP y los hashes de las claves en el contenedor.
/// Una réplica que ya tenía configuración sigue con ella si PostgreSQL se cae (CA-19): eso no pasa por aquí.
/// </summary>
public static class SinConfiguracion
{
    public const string Error = "no_config";

    public static IApplicationBuilder UseSinConfiguracion(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var state = ctx.RequestServices.GetRequiredService<EdgeState>();
        if (state.Cargada || Libre(ctx.Request.Path))
        {
            await next(ctx);
            return;
        }

        var traceId = Activity.Current?.TraceId.ToString() ?? ctx.TraceIdentifier;
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.Headers["X-Fcc-Error"] = Error;
        ctx.Response.Headers["X-Correlation-Id"] = traceId;
        ctx.Response.Headers.RetryAfter = "5";
        await ctx.Response.WriteAsJsonAsync(new { error = Error, traceId });
    });

    /// <summary>
    /// Salud (SPEC-008 RF-08). Redis o PostgreSQL caídos no sacan a una réplica que ya tiene configuración, porque ambos
    /// tienen degradación; solo la saca no haber cargado nunca (CA-12). Sin límite por IP: si el balanceador recibe 429
    /// aquí, sacaría de servicio a la réplica.
    /// </summary>
    public static IEndpointRouteBuilder MapSalud(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", () => Results.Ok(new { status = "alive" })).DisableRateLimiting();
        app.MapGet("/readyz", (EdgeState s, IServiceProvider sp) =>
        {
            if (!s.Cargada) return Results.Json(new { status = Error }, statusCode: StatusCodes.Status503ServiceUnavailable);
            // FCC-07: con Jwt:Authority, sin ninguna llave del JWKS no se puede validar ningún token de la API.
            // Si ya tenía llaves y la identidad se cae, sigue lista con las que tiene (jwksStale en /edge/status).
            if (sp.GetService<JwtVerifier>() is { UsaJwks: true, LlavesJwks: 0 })
                return Results.Json(new { status = "jwks_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            return Results.Ok(new { status = "ready", version = s.Data.Version });
        }).DisableRateLimiting();
        return app;
    }

    private static bool Libre(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/edge/status", StringComparison.OrdinalIgnoreCase);
}
