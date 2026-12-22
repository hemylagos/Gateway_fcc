using System.Threading.RateLimiting;

namespace Fcc.Gateway.RateLimiting;

/// <summary>Límite global de protección por IP, independiente del tenant (SPEC-008 RF-05).</summary>
public static class LimitePorIp
{
    public static IServiceCollection AddLimitePorIp(this IServiceCollection services, IConfiguration configuration) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                // Meta tiene su propio contador: el ruido en otras rutas no le quita cupo.
                // Todo /webhooks: /webhooks/meta y /webhooks/whatsapp, la que usa FCC en fcc-local.sql.
                var meta = ctx.Request.Path.StartsWithSegments("/webhooks");
                var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(
                    (meta ? "meta:" : "ip:") + ip,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = meta
                            ? configuration.GetValue("Edge:MetaPerIpPerMinute", 60000)
                            : configuration.GetValue("Edge:GlobalPerIpPerMinute", 6000),
                        Window = TimeSpan.FromMinutes(1),
                    });
            });
        });
}
