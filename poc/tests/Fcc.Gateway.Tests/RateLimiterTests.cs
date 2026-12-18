using System.Collections.Frozen;
using System.Diagnostics;
using Fcc.Gateway.Edge;
using Fcc.Gateway.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Fcc.Gateway.Tests;

/// <summary>Límite del plan cuando Redis no responde (SPEC-008 CA-09).</summary>
public class RateLimiterTests
{
    [Fact]
    public async Task Sin_Redis_cada_replica_permite_la_mitad_del_plan_sin_esperar()
    {
        // Un puerto donde no hay nada. ConnectTimeout corto: si no, crear la conexión tarda 5 s.
        using var redis = await ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
        {
            EndPoints = { "127.0.0.1:1" }, AbortOnConnectFail = false, ConnectTimeout = 200, ConnectRetry = 0,
        });

        var tenant = new TenantEdge(Guid.NewGuid(), "basico", "active");
        var state = new EdgeState();
        // Ventana de una hora: así la prueba no cae en un cambio de ventana, que pondría el contador en cero.
        state.Swap(new EdgeData(1,
            new Dictionary<Guid, TenantEdge> { [tenant.TenantId] = tenant }.ToFrozenDictionary(),
            FrozenDictionary<string, Guid>.Empty,
            FrozenDictionary<string, InboundConnection>.Empty,
            FrozenDictionary<string, ApiCredential>.Empty,
            new Dictionary<string, PlanLimit> { [EdgeData.LimitKey("basico", "api")] = new(10, 3600, false) }.ToFrozenDictionary()),
            []);

        var limiter = new TenantRateLimiter(redis, state,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Edge:Replicas"] = "2" }).Build(),
            NullLogger<TenantRateLimiter>.Instance);

        // La primera llamada no se mide: incluye la compilación del código.
        var results = new List<LimitState> { (await limiter.CheckAsync(tenant, "api")).State };
        Assert.True(state.RateLimitDegraded);

        for (var i = 2; i <= 6; i++)
        {
            var watch = Stopwatch.StartNew();
            results.Add((await limiter.CheckAsync(tenant, "api")).State);
            Assert.True(watch.ElapsedMilliseconds < 50, $"la llamada {i} tardó {watch.ElapsedMilliseconds} ms: esperó a Redis");
        }

        Assert.Equal([LimitState.Ok, LimitState.Ok, LimitState.Ok, LimitState.Ok, LimitState.Ok, LimitState.Over], results);
    }
}
