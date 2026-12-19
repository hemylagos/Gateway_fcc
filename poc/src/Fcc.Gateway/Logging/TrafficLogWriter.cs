using System.Text.Json;
using Fcc.Gateway.Edge;
using Npgsql;
using NpgsqlTypes;

namespace Fcc.Gateway.Logging;

/// <summary>
/// Guarda el tráfico por lotes en edge.traffic_log. Si la base falla, se descarta el lote y sube
/// LogDropped: nunca frena ni hace fallar una llamada (SPEC-008 RF-07).
/// Sin ConnectionStrings:TrafficLog, escribe en la consola como antes.
/// </summary>
public sealed class TrafficLogWriter(
    TrafficLog log, EdgeState state, IConfiguration configuration, ILogger<TrafficLogWriter> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private DateTimeOffset _nextMaintenance = DateTimeOffset.MinValue;
    private bool _failing;
    // La columna contrato llega con la migración 003. Sin ella, la entrada sigue guardando sin ese dato.
    private bool _hasContrato;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration.GetConnectionString("TrafficLog");
        await using var db = string.IsNullOrWhiteSpace(connectionString) ? null : NpgsqlDataSource.Create(connectionString);
        var batch = new List<TrafficEntry>(BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await log.Reader.WaitToReadAsync(stoppingToken)) break;
                // Junta lo que llegue durante un segundo, o hasta llenar el lote.
                var deadline = DateTimeOffset.UtcNow + MaxWait;
                while (batch.Count < BatchSize && DateTimeOffset.UtcNow < deadline)
                {
                    if (log.Reader.TryRead(out var entry)) batch.Add(entry);
                    else await Task.Delay(50, stoppingToken);
                }
            }
            catch (OperationCanceledException) { break; }
            await FlushAsync(db, batch);
        }

        // Cierre ordenado: se guarda lo que quedó en el canal.
        while (true)
        {
            while (batch.Count < BatchSize && log.Reader.TryRead(out var entry)) batch.Add(entry);
            if (batch.Count == 0) break;
            await FlushAsync(db, batch);
        }
    }

    private async Task FlushAsync(NpgsqlDataSource? db, List<TrafficEntry> batch)
    {
        if (batch.Count == 0) return;
        try
        {
            if (db is null)
            {
                foreach (var e in batch) Console.WriteLine("TRAFFIC " + JsonSerializer.Serialize(e, Json));
                return;
            }

            try { await SaveAsync(db, batch); }
            catch (Exception)
            {
                // Tras un reinicio de la base quedan conexiones muertas en el pool: se limpia y se reintenta una vez.
                db.Clear();
                await SaveAsync(db, batch);
            }

            if (_failing) logger.LogInformation("El registro de tráfico volvió a guardar en la base");
            _failing = false;
        }
        catch (Exception ex)
        {
            Interlocked.Add(ref state.LogDropped, batch.Count);
            if (!_failing) logger.LogWarning("No se pudo guardar el tráfico: {Message}. Se descartan los registros hasta que vuelva", ex.Message);
            _failing = true;
        }
        finally
        {
            batch.Clear();
        }
    }

    private async Task SaveAsync(NpgsqlDataSource db, List<TrafficEntry> batch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var conn = await db.OpenConnectionAsync(timeout.Token);
        if (DateTimeOffset.UtcNow >= _nextMaintenance)
        {
            await using var cmd = new NpgsqlCommand("select edge.traffic_log_mantener($1)", conn)
                { Parameters = { new() { Value = configuration.GetValue("TrafficLog:RetentionDays", 7) } } };
            await cmd.ExecuteNonQueryAsync(timeout.Token);
            await using var col = new NpgsqlCommand("""
                select exists (select from information_schema.columns
                               where table_schema = 'edge' and table_name = 'traffic_log' and column_name = 'contrato')
                """, conn);
            _hasContrato = (bool)(await col.ExecuteScalarAsync(timeout.Token) ?? false);
            _nextMaintenance = DateTimeOffset.UtcNow.AddHours(1);
        }

        var copy = $"""
            copy edge.traffic_log (id, ts, replica, tenant_id, tenant_marker, direction, route_id, credential_id, method, path,
              status_code, latency_ms, req_bytes, limit_state, trace_id, error_code{(_hasContrato ? ", contrato" : "")}) from stdin (format binary)
            """;
        await using (var w = await conn.BeginBinaryImportAsync(copy, timeout.Token))
        {
            foreach (var e in batch)
            {
                await w.StartRowAsync(timeout.Token);
                await w.WriteAsync(Guid.CreateVersion7(), NpgsqlDbType.Uuid, timeout.Token);
                await w.WriteAsync(e.Ts, NpgsqlDbType.TimestampTz, timeout.Token);
                await Text(w, e.Replica, timeout.Token);
                if (e.TenantId is { } t) await w.WriteAsync(t, NpgsqlDbType.Uuid, timeout.Token);
                else await w.WriteNullAsync(timeout.Token);
                await Text(w, e.TenantMarker, timeout.Token);
                await Text(w, e.Direction, timeout.Token);
                await Text(w, e.RouteId, timeout.Token);
                await Text(w, e.CredentialId, timeout.Token);
                await Text(w, e.Method, timeout.Token);
                await Text(w, e.Path, timeout.Token);
                await w.WriteAsync(e.Status, NpgsqlDbType.Integer, timeout.Token);
                await w.WriteAsync((int)Math.Min(e.LatencyMs, int.MaxValue), NpgsqlDbType.Integer, timeout.Token);
                if (e.ReqBytes is { } b) await w.WriteAsync(b, NpgsqlDbType.Bigint, timeout.Token);
                else await w.WriteNullAsync(timeout.Token);
                await Text(w, e.LimitState, timeout.Token);
                await Text(w, e.TraceId, timeout.Token);
                await Text(w, e.Error, timeout.Token);
                if (_hasContrato) await Text(w, e.Contrato, timeout.Token);
            }
            await w.CompleteAsync(timeout.Token);
        }
    }

    // PostgreSQL no acepta el carácter nulo en text, y una ruta puede traerlo (%00).
    private static Task Text(NpgsqlBinaryImporter w, string? value, CancellationToken ct) =>
        value is null ? w.WriteNullAsync(ct) : w.WriteAsync(value.Replace("\0", ""), NpgsqlDbType.Text, ct);
}
