namespace Fcc.Gateway.Edge;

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
