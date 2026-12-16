using System.Collections.Concurrent;
using Fcc.Gateway.Edge;
using StackExchange.Redis;

namespace Fcc.Gateway.RateLimiting;

public enum LimitState { Ok, Over }

/// <summary>
/// Límites por (tenant, familia de ruta) compartidos entre réplicas en Redis (ADR-021 D4).
/// Ventana fija con INCR + PEXPIRE atómicos en un script Lua.
/// Si Redis no responde, cae a un contador local por réplica con límite = plan / réplicas, sin cortar el tráfico.
/// </summary>
public sealed class TenantRateLimiter(
    IConnectionMultiplexer redis,
    EdgeState state,
    IConfiguration configuration,
    ILogger<TenantRateLimiter> logger)
{
    private const string Script = """
        local c = redis.call('INCR', KEYS[1])
        if c == 1 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end
        return c
        """;

    private readonly ConcurrentDictionary<string, LocalWindow> _local = new();
    private int Replicas => Math.Max(1, configuration.GetValue("Edge:Replicas", 2));

    public async Task<(LimitState State, PlanLimit? Limit, long Count)> CheckAsync(TenantEdge tenant, string family)
    {
        if (!state.Data.Limits.TryGetValue(EdgeData.LimitKey(tenant.PlanCode, family), out var limit))
            return (LimitState.Ok, null, 0);

        var windowMs = limit.WindowSeconds * 1000L;
        var windowStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / windowMs;
        var key = $"rl:{tenant.TenantId}:{family}:{windowStart}";

        // Camino rápido: si Redis no está conectado o falló hace poco, no se le espera (hallazgo de la prueba:
        // esperar la reconexión en cada llamada sumaba ~1 s de latencia por llamada).
        if (!redis.IsConnected || Environment.TickCount64 < Interlocked.Read(ref _skipRedisUntil))
            return Local(key, limit, "Redis no conectado");

        try
        {
            var count = (long)await redis.GetDatabase()
                .ScriptEvaluateAsync(Script, [new RedisKey(key)], [windowMs])
                .WaitAsync(RedisBudget);
            if (state.RateLimitDegraded)
            {
                state.RateLimitDegraded = false;
                logger.LogInformation("Redis disponible de nuevo: límites distribuidos");
            }
            return (count > limit.Permits ? LimitState.Over : LimitState.Ok, limit, count);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            Interlocked.Exchange(ref _skipRedisUntil, Environment.TickCount64 + (long)SkipAfterFailure.TotalMilliseconds);
            return Local(key, limit, ex.Message);
        }
    }

    private (LimitState, PlanLimit?, long) Local(string key, PlanLimit limit, string reason)
    {
        if (!state.RateLimitDegraded)
        {
            state.RateLimitDegraded = true;
            logger.LogWarning("Límites en modo local degradado ({Reason}): plan / {Replicas} por réplica", reason, Replicas);
        }

        var w = _local.AddOrUpdate(key, _ => new LocalWindow(1), (_, old) => old.Increment());
        var localPermits = Math.Max(1, limit.Permits / Replicas);
        return (w.Count > localPermits ? LimitState.Over : LimitState.Ok, limit, w.Count);
    }

    private static readonly TimeSpan RedisBudget = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SkipAfterFailure = TimeSpan.FromSeconds(5);
    private long _skipRedisUntil;

    private sealed record LocalWindow(long Count)
    {
        public LocalWindow Increment() => this with { Count = Count + 1 };
    }
}
