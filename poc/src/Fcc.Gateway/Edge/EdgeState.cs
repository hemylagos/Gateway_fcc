namespace Fcc.Gateway.Edge;

public static class EdgeRole
{
    /// <summary>Edge:Role, mismo binario (ADR-021 D6): ingress (por defecto); egress, la salida hacia el ERP; delivery, la entrega a FCC desde la cola; reenvio, los fallidos.</summary>
    public static string Get(IConfiguration configuration) => (configuration["Edge:Role"] ?? "ingress").Trim().ToLowerInvariant() switch
    {
        "ingress" or "" => "ingress",
        "egress" => "egress",
        "delivery" => "delivery",
        "reenvio" => "reenvio",
        var other => throw new InvalidOperationException($"Edge:Role '{other}' no es válido: usa ingress, egress o delivery"),
    };

    public static bool IsEgress(this IConfiguration configuration) => Get(configuration) == "egress";
}

/// <summary>
/// Resultado de la última recarga (CA-18). Ok es false si falló entera: la réplica sigue con la configuración anterior,
/// y Version es la que sigue activa.
/// </summary>
public sealed record ReloadInfo(long Version, DateTimeOffset At, long DurationMs, bool Ok, int ExcludedCount);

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
    public ReloadInfo? LastReload { get; private set; }

    /// <summary>true desde la primera recarga buena. Antes, la réplica responde 503 no_config (CA-12).</summary>
    public bool Cargada { get; private set; }
    public bool ListenConnected { get; set; }
    public bool RateLimitDegraded { get; set; }
    public long LogDropped;

    /// <summary>
    /// Cambia los datos y los excluidos de una vez. marcarCargada: false si las rutas todavía no se publicaron
    /// (el cargador llama a MarcarCargada después), así nunca se atiende sin rutas (CA-12).
    /// </summary>
    public void Swap(EdgeData data, IReadOnlyList<ExcludedItem> excluded, bool marcarCargada = true)
    {
        _data = data;
        _excluded = excluded;
        LastReloadUtc = DateTimeOffset.UtcNow;
        LastReloadError = null;
        if (marcarCargada) Cargada = true;
    }

    /// <summary>La configuración está completa (datos y rutas): SinConfiguracion deja pasar el tráfico.</summary>
    public void MarcarCargada() => Cargada = true;

    /// <summary>Anota el resultado de una recarga. Si falló, los datos y los excluidos son los de antes.</summary>
    public void RecordReload(bool ok, long durationMs) =>
        LastReload = new ReloadInfo(Data.Version, DateTimeOffset.UtcNow, durationMs, ok, Excluded.Count);
}
