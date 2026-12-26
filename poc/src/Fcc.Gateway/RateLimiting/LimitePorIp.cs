using System.Threading.RateLimiting;

namespace Fcc.Gateway.RateLimiting;

/// <summary>Límite global de protección por IP, independiente del tenant (SPEC-008 RF-05).</summary>
public static class LimitePorIp
{
    /// <summary>La API pública de FCC (CAMBIOS-GATEWAY-15): tiene cupo por IP y tamaño del cuerpo propios.</summary>
    public static bool EsApi(PathString ruta) => ruta.StartsWithSegments("/v1");

    public static IServiceCollection AddLimitePorIp(this IServiceCollection services, IConfiguration configuration) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                // Meta tiene su propio contador: el ruido en otras rutas no le quita cupo.
                // Todo /webhooks: /webhooks/meta y /webhooks/whatsapp, la que usa FCC en fcc-local.sql.
                // /v1 también: es pública, y su abuso no debe dejar sin cupo a la consola ni a Meta.
                // El cupo es por réplica: con dos, una IP puede llegar al doble.
                var (grupo, cupo) = ctx.Request.Path.StartsWithSegments("/webhooks")
                    ? ("meta:", configuration.GetValue("Edge:MetaPerIpPerMinute", 60000))
                    : EsApi(ctx.Request.Path)
                        ? ("api:", configuration.GetValue("Edge:ApiPerIpPerMinute", 600))
                        : ("ip:", configuration.GetValue("Edge:GlobalPerIpPerMinute", 6000));
                var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(
                    grupo + ip,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = cupo,
                        Window = TimeSpan.FromMinutes(1),
                    });
            });
        });
}
