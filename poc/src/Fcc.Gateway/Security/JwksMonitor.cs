namespace Fcc.Gateway.Security;

/// <summary>
/// Revisa el JWKS de Jwt:Authority al arrancar y después cada Jwt:JwksCheckSeconds (60 por defecto), para que /readyz
/// y /edge/status sepan si hay llaves (FCC-07, CAMBIOS-GATEWAY-8 3.7). Mientras no haya ninguna, reintenta cada 5 s.
/// Con la llave de desarrollo no hace nada.
/// </summary>
public sealed class JwksMonitor(JwtVerifier verifier, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!verifier.UsaJwks) return;
        var intervalo = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Jwt:JwksCheckSeconds", 60)));
        var sinLlaves = TimeSpan.FromSeconds(Math.Min(5, intervalo.TotalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            var bien = await verifier.RevisarJwksAsync(stoppingToken);
            try { await Task.Delay(bien ? intervalo : sinLlaves, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
