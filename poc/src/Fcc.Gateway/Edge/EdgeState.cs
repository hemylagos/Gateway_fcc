namespace Fcc.Gateway.Edge;

public static class EdgeRole
{
    /// <summary>Edge:Role = ingress (por defecto) o egress, la salida hacia el ERP (ADR-021 D6). Mismo binario.</summary>
    public static string Get(IConfiguration configuration) => (configuration["Edge:Role"] ?? "ingress").Trim().ToLowerInvariant() switch
    {
        "ingress" or "" => "ingress",
        "egress" => "egress",
        var other => throw new InvalidOperationException($"Edge:Role '{other}' no es válido: usa ingress o egress"),
    };

    public static bool IsEgress(this IConfiguration configuration) => Get(configuration) == "egress";
}

/// <summary>Estado vivo de la réplica: datos de clientes, versión cargada y salud de las dependencias.</summary>
public sealed class EdgeState
{
    private volatile EdgeData _data = EdgeData.Empty;
    private volatile IReadOnlyList<ExcludedItem> _excluded = [];

    public EdgeData Data => _data;
    public IReadOnlyList<ExcludedItem> Excluded => _excluded;

    public string Replica { get; init; } = Environment.MachineName;
    public long RouteFingerprintVersion { get; set; }
    public int RouteCount { get; set; }
    public int ClusterCount { get; set; }
    public DateTimeOffset? LastReloadUtc { get; private set; }
    public string? LastReloadError { get; set; }
    public bool ListenConnected { get; set; }
    public bool RateLimitDegraded { get; set; }
    public long LogDropped;

    public void Swap(EdgeData data, IReadOnlyList<ExcludedItem> excluded)
    {
        _data = data;
        _excluded = excluded;
        LastReloadUtc = DateTimeOffset.UtcNow;
        LastReloadError = null;
    }
}
