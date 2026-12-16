using System.Diagnostics;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// Ignora el traceparent que llega de afuera: cada llamada inicia su propia traza (ADR-021 D8).
/// Hacia los servicios de atrás sí se propaga, con la traza del gateway.
/// Pendiente: guardar la traza externa como span link, que va con OpenTelemetry (SPEC-008 RF-06).
/// </summary>
public sealed class IgnoreInboundTracePropagator : DistributedContextPropagator
{
    private static readonly DistributedContextPropagator Default = CreateDefaultPropagator();

    public override IReadOnlyCollection<string> Fields => Default.Fields;

    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter) =>
        Default.Inject(activity, carrier, setter);

    public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter,
        out string? traceId, out string? traceState)
    {
        traceId = null;
        traceState = null;
    }

    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
}
