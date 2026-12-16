using System.Text.Json;
using System.Threading.Channels;
using Fcc.Gateway.Edge;

namespace Fcc.Gateway.Logging;

public sealed record TrafficEntry(
    DateTimeOffset Ts,
    string Replica,
    Guid? TenantId,
    string? TenantMarker,
    string? RouteId,
    string? CredentialId,
    string Method,
    string Path,
    int Status,
    double LatencyMs,
    long? ReqBytes,
    string? LimitState,
    string TraceId,
    string? Error);

/// <summary>
/// Registro de tráfico sin bloquear (ADR-021 D7). Canal acotado: si se llena se descarta el REGISTRO, nunca la llamada.
/// En la prueba de concepto el consumidor escribe JSON a la consola; en producción envía lotes a SQS.
/// </summary>
public sealed class TrafficLog(EdgeState state)
{
    // Con DropWrite, TryWrite devuelve true aunque descarte, y el contador nunca subiría.
    // Con Wait, TryWrite no espera: devuelve false si el canal está lleno. La llamada sigue sin frenarse.
    private readonly Channel<TrafficEntry> _channel = Channel.CreateBounded<TrafficEntry>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public void Write(TrafficEntry entry)
    {
        if (!_channel.Writer.TryWrite(entry))
            Interlocked.Increment(ref state.LogDropped);
    }

    public ChannelReader<TrafficEntry> Reader => _channel.Reader;
}

public sealed class TrafficLogWriter(TrafficLog log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var entry in log.Reader.ReadAllAsync(stoppingToken))
            Console.WriteLine("TRAFFIC " + JsonSerializer.Serialize(entry, Json));
    }
}
