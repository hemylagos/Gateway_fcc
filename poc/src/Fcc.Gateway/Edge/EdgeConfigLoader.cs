using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Npgsql;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace Fcc.Gateway.Edge;

/// <summary>
/// Carga la configuración del esquema edge y la mantiene al día en cada réplica (ADR-021 D5, SPEC-008 RF-01 y RF-09).
/// - LISTEN edge_config_changed: aplica cambios en menos de un segundo.
/// - Consulta periódica de edge.config_version: respaldo si se perdió la conexión LISTEN.
/// - Si la base no responde, se queda con la última configuración buena.
/// - Las rutas de YARP solo se republican si cambiaron; un cliente nuevo solo cambia EdgeData.
/// </summary>
public sealed class EdgeConfigLoader(
    EdgeProxyConfigProvider provider,
    EdgeState state,
    IConfigValidator validator,
    IConfiguration configuration,
    ILogger<EdgeConfigLoader> logger) : BackgroundService
{
    private const string NotifyChannel = "edge_config_changed";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Channel<string> _signals = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private string? _routeFingerprint;

    private string ConnectionString => configuration.GetConnectionString("Edge")
        ?? throw new InvalidOperationException("Falta ConnectionStrings:Edge");

    private TimeSpan PollInterval => TimeSpan.FromSeconds(configuration.GetValue("Edge:PollSeconds", 30));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _signals.Writer.TryWrite("startup");
        var listen = ListenLoopAsync(stoppingToken);
        var poll = PollLoopAsync(stoppingToken);

        await foreach (var reason in _signals.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ReloadAsync(reason, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                state.LastReloadError = ex.Message;
                logger.LogError(ex, "Recarga fallida ({Reason}); se mantiene la última configuración buena v{Version}",
                    reason, state.Data.Version);
                // Reintento pronto si todavía no hay nada cargado.
                if (state.Data.Version == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    _signals.Writer.TryWrite("retry");
                }
            }
        }

        await Task.WhenAll(listen, poll);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conn = new NpgsqlConnection(ConnectionString);
                await conn.OpenAsync(ct);
                conn.Notification += (_, e) => _signals.Writer.TryWrite($"notify v{e.Payload}");
                await using (var cmd = new NpgsqlCommand($"LISTEN {NotifyChannel}", conn))
                    await cmd.ExecuteNonQueryAsync(ct);

                state.ListenConnected = true;
                // Al (re)conectar se recarga todo: pudimos perder avisos mientras estábamos caídos.
                _signals.Writer.TryWrite("listen connected");
                logger.LogInformation("LISTEN {Channel} activo", NotifyChannel);

                while (!ct.IsCancellationRequested)
                    await conn.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                state.ListenConnected = false;
                logger.LogWarning("LISTEN perdido: {Message}. Reintento en 3 s", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ContinueWith(_ => { });
            }
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PollInterval);
        while (!ct.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { break; }

            try
            {
                await using var conn = new NpgsqlConnection(ConnectionString);
                await conn.OpenAsync(ct);
                await using var cmd = new NpgsqlCommand("select version from edge.config_version", conn);
                var dbVersion = (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
                if (dbVersion != state.Data.Version)
                    _signals.Writer.TryWrite($"poll v{dbVersion}");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Consulta periódica fallida: {Message}", ex.Message);
            }
        }
    }

    private async Task ReloadAsync(string reason, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync(ct);
        // Una sola foto consistente de todas las tablas.
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);

        var version = (long)(await Scalar(conn, tx, "select version from edge.config_version", ct) ?? 0L);

        // ---------- rutas y clusters (YARP) ----------
        var clusterRows = new List<(string Id, string Destinations, int ActivityTimeoutMs)>();
        await using (var r = await Reader(conn, tx,
            "select cluster_id, destinations::text, activity_timeout_ms from edge.cluster order by cluster_id", ct))
            while (await r.ReadAsync(ct)) clusterRows.Add((r.GetString(0), r.GetString(1), r.GetInt32(2)));

        var routeRows = new List<(string Id, string Cluster, string Path, string[]? Methods, string Auth, string Family, int Order)>();
        await using (var r = await Reader(conn, tx,
            "select route_id, cluster_id, match_path, match_methods, auth_mode, route_family, order_num from edge.route where enabled order by route_id", ct))
            while (await r.ReadAsync(ct))
                routeRows.Add((r.GetString(0), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetFieldValue<string[]>(3), r.GetString(4), r.GetString(5), r.GetInt32(6)));

        // ---------- datos de clientes ----------
        var tenants = new Dictionary<Guid, TenantEdge>();
        await using (var r = await Reader(conn, tx, "select tenant_id, plan_code, status from edge.tenant_edge", ct))
            while (await r.ReadAsync(ct)) tenants[r.GetGuid(0)] = new TenantEdge(r.GetGuid(0), r.GetString(1), r.GetString(2));

        var bindings = new Dictionary<string, Guid>();
        await using (var r = await Reader(conn, tx, "select channel, id_type, external_id, tenant_id from edge.channel_binding where active", ct))
            while (await r.ReadAsync(ct)) bindings[EdgeData.BindingKey(r.GetString(0), r.GetString(1), r.GetString(2))] = r.GetGuid(3);

        var secrets = new Dictionary<string, string>();
        await using (var r = await Reader(conn, tx, "select secret_ref, value from edge.dev_secret", ct))
            while (await r.ReadAsync(ct)) secrets[r.GetString(0)] = r.GetString(1);

        var connections = new Dictionary<string, InboundConnection>();
        await using (var r = await Reader(conn, tx,
            "select connection_id, tenant_id, strategy, settings::text, secret_refs, key_hashes, active from edge.inbound_connection", ct))
            while (await r.ReadAsync(ct))
            {
                var settings = JsonSerializer.Deserialize<InboundSettings>(r.GetString(3), JsonOptions) ?? new InboundSettings();
                var refs = r.GetFieldValue<string[]>(4);
                connections[r.GetString(0)] = new InboundConnection(
                    r.GetString(0), r.GetGuid(1), r.GetString(2), settings,
                    refs.Where(secrets.ContainsKey).Select(x => secrets[x]).ToArray(),
                    r.GetFieldValue<string[]>(5).Select(h => h.ToLowerInvariant()).ToArray(),
                    r.GetBoolean(6));
            }

        var apiKeys = new Dictionary<string, ApiCredential>();
        await using (var r = await Reader(conn, tx, "select key_hash, tenant_id, credential_id from edge.api_key where active", ct))
            while (await r.ReadAsync(ct))
                apiKeys[r.GetString(0).ToLowerInvariant()] = new ApiCredential(r.GetString(0), r.GetGuid(1), r.GetString(2));

        var limits = new Dictionary<string, PlanLimit>();
        await using (var r = await Reader(conn, tx, "select plan_code, route_family, permits, window_seconds, capture_body from edge.plan_limit", ct))
            while (await r.ReadAsync(ct))
                limits[EdgeData.LimitKey(r.GetString(0), r.GetString(1))] = new PlanLimit(r.GetInt32(2), r.GetInt32(3), r.GetBoolean(4));

        // ---------- salida hacia el ERP (solo el rol egress: la entrada no guarda credenciales de ERP) ----------
        var outboundRows = new List<(Guid Tenant, string Conexion, string BaseUrl, string Strategy, string Settings, string? SecretRef,
            string[] Hosts, int TimeoutMs, string ContractTimeouts, bool Prueba)>();
        var serviceKeys = new Dictionary<string, ServiceCredential>();
        if (configuration.IsEgress())
        {
            await using (var r = await Reader(conn, tx, """
                select tenant_id, conexion, base_url, auth_strategy, auth_settings::text, secret_ref, allowed_hosts,
                       timeout_ms, timeouts_contrato::text, es_sistema_prueba
                from edge.outbound_connection where active
                """, ct))
                while (await r.ReadAsync(ct))
                    outboundRows.Add((r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetString(5), r.GetFieldValue<string[]>(6), r.GetInt32(7), r.GetString(8), r.GetBoolean(9)));

            await using (var r = await Reader(conn, tx,
                "select credential_id, key_hash, scope from edge.service_credential where active and scope = 'salida'", ct))
                while (await r.ReadAsync(ct))
                    serviceKeys[r.GetString(1).ToLowerInvariant()] = new ServiceCredential(r.GetString(0), r.GetString(1), r.GetString(2));
        }

        await tx.CommitAsync(ct);

        // ---------- validación por elemento ----------
        var excluded = new List<ExcludedItem>();
        var clusters = new List<ClusterConfig>();
        foreach (var (id, destinationsJson, activityTimeoutMs) in clusterRows)
        {
            ClusterConfig cluster;
            try
            {
                if (activityTimeoutMs <= 0) throw new InvalidOperationException("activity_timeout_ms debe ser mayor que 0");
                var destinations = JsonSerializer.Deserialize<Dictionary<string, string>>(destinationsJson) ?? [];
                cluster = new ClusterConfig
                {
                    ClusterId = id,
                    Destinations = destinations.ToDictionary(d => d.Key, d => new DestinationConfig { Address = d.Value }),
                    // Tiempo máximo sin actividad. 5 s para webhooks y API; más largo para conexiones
                    // persistentes como SignalR (/hubs), que envía una señal cada 15 s.
                    HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMilliseconds(activityTimeoutMs) },
                };
            }
            catch (Exception ex)
            {
                excluded.Add(new ExcludedItem("cluster", id, ex.Message));
                continue;
            }

            var errors = await validator.ValidateClusterAsync(cluster);
            if (errors.Count > 0) excluded.Add(new ExcludedItem("cluster", id, string.Join("; ", errors.Select(e => e.Message))));
            else clusters.Add(cluster);
        }

        var validClusterIds = clusters.Select(c => c.ClusterId).ToHashSet();
        var routes = new List<RouteConfig>();
        foreach (var row in routeRows)
        {
            if (!validClusterIds.Contains(row.Cluster))
            {
                excluded.Add(new ExcludedItem("route", row.Id, $"El cluster '{row.Cluster}' no existe o fue excluido"));
                continue;
            }

            var route = new RouteConfig
            {
                RouteId = row.Id,
                ClusterId = row.Cluster,
                Order = row.Order,
                Match = new RouteMatch { Path = row.Path, Methods = row.Methods },
                Metadata = new Dictionary<string, string> { ["auth_mode"] = row.Auth, ["route_family"] = row.Family },
            };
            var errors = await validator.ValidateRouteAsync(route);
            if (errors.Count > 0) excluded.Add(new ExcludedItem("route", row.Id, string.Join("; ", errors.Select(e => e.Message))));
            else routes.Add(route);
        }

        var outbound = new Dictionary<string, OutboundConnection>();
        foreach (var o in outboundRows)
        {
            var (connection, error) = Salida.SalidaExtensions.Build(o.Tenant, o.Conexion, o.BaseUrl, o.Strategy, o.Settings,
                o.SecretRef, o.Hosts, o.TimeoutMs, o.ContractTimeouts, o.Prueba, secrets);
            if (connection is null) excluded.Add(new ExcludedItem("outbound_connection", $"{o.Tenant}/{o.Conexion}", error!));
            else outbound[EdgeData.OutboundKey(o.Tenant, o.Conexion)] = connection;
        }

        foreach (var item in excluded)
            logger.LogWarning("Excluido {Kind} '{Id}': {Error}", item.Kind, item.Id, item.Error);

        // ---------- publicar ----------
        var fingerprint = Fingerprint(routes, clusters);
        var routesChanged = fingerprint != _routeFingerprint;
        if (routesChanged)
        {
            provider.Publish(routes, clusters);
            _routeFingerprint = fingerprint;
            state.RouteFingerprintVersion = version;
            state.RouteCount = routes.Count;
            state.ClusterCount = clusters.Count;
        }

        state.Swap(new EdgeData(
            version,
            tenants.ToFrozenDictionary(),
            bindings.ToFrozenDictionary(),
            connections.ToFrozenDictionary(),
            apiKeys.ToFrozenDictionary(),
            limits.ToFrozenDictionary(),
            outbound.ToFrozenDictionary(),
            serviceKeys.ToFrozenDictionary()), excluded);

        logger.LogInformation(
            "Configuración v{Version} aplicada ({Reason}): {Tenants} tenants, {Routes} rutas, {Excluded} excluidos, rutas {RouteState}",
            version, reason, tenants.Count, routes.Count, excluded.Count, routesChanged ? "republicadas" : "sin cambios");
    }

    private static string Fingerprint(IEnumerable<RouteConfig> routes, IEnumerable<ClusterConfig> clusters)
    {
        var sb = new StringBuilder();
        foreach (var r in routes)
            sb.Append(r.RouteId).Append('|').Append(r.ClusterId).Append('|').Append(r.Order).Append('|').Append(r.Match.Path)
              .Append('|').Append(string.Join(',', r.Match.Methods ?? [])).Append('|')
              .Append(string.Join(',', r.Metadata!.Select(m => $"{m.Key}={m.Value}"))).Append('\n');
        foreach (var c in clusters)
            sb.Append(c.ClusterId).Append('|').Append(string.Join(',', c.Destinations!.Select(d => $"{d.Key}={d.Value.Address}")))
              .Append('|').Append(c.HttpRequest?.ActivityTimeout?.TotalMilliseconds).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static async Task<object?> Scalar(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task<NpgsqlDataReader> Reader(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        return await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.Default, ct);
    }
}
