using System.Collections.Concurrent;

namespace Fcc.Gateway.Salida;

/// <summary>Resultado de una llamada completa al ERP, ya con sus reintentos.</summary>
public enum CallOutcome
{
    /// <summary>El ERP respondió (también 4xx): el circuito se cierra.</summary>
    Success,
    /// <summary>Tiempo agotado, error de conexión, 502, 503 o 504.</summary>
    Failure,
    /// <summary>No cuenta: FCC canceló, o el destino estaba bloqueado.</summary>
    Neutral,
}

/// <summary>
/// Circuit breaker por (negocio, host). Cuenta llamadas completas, no intentos: un GET con 2 reintentos
/// fallidos es UNA falla. Con N fallas seguidas se abre; pasado el tiempo deja pasar una sola prueba.
/// El estado es de cada réplica, en memoria.
/// </summary>
public sealed class CircuitBreakers(int failuresToOpen, TimeSpan breakDuration, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Circuit> _circuits = new();

    private sealed class Circuit
    {
        public int Failures;
        public DateTimeOffset OpenUntil;
        public bool ProbeInFlight;
    }

    public static string Key(Guid tenantId, string host) => $"{tenantId}:{host}";

    /// <summary>false si el circuito está abierto: no se llama al ERP.</summary>
    public bool TryEnter(string key)
    {
        var c = _circuits.GetOrAdd(key, _ => new Circuit());
        lock (c)
        {
            if (c.Failures < failuresToOpen) return true;
            if (_time.GetUtcNow() < c.OpenUntil || c.ProbeInFlight) return false;
            c.ProbeInFlight = true;          // medio abierto: pasa una sola llamada de prueba
            return true;
        }
    }

    public void Report(string key, CallOutcome outcome)
    {
        if (!_circuits.TryGetValue(key, out var c)) return;
        lock (c)
        {
            var wasProbe = c.ProbeInFlight;
            c.ProbeInFlight = false;
            switch (outcome)
            {
                case CallOutcome.Success:
                    c.Failures = 0;
                    break;
                case CallOutcome.Failure:
                    c.Failures++;
                    if (c.Failures >= failuresToOpen || wasProbe)
                    {
                        c.Failures = Math.Max(c.Failures, failuresToOpen);
                        c.OpenUntil = _time.GetUtcNow() + breakDuration;
                    }
                    break;
            }
        }
    }

    public int OpenCount => _circuits.Values.Count(c => { lock (c) return c.Failures >= failuresToOpen; });
}

/// <summary>
/// Límite de llamadas a la vez por negocio (bulkhead): un ERP lento ocupa solo los lugares de su negocio.
/// No hay cola: si no hay lugar, se responde 429 de inmediato.
/// </summary>
public sealed class Bulkheads(int maxConcurrentPerTenant)
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _slots = new();

    public bool TryEnter(Guid tenantId) =>
        _slots.GetOrAdd(tenantId, _ => new SemaphoreSlim(maxConcurrentPerTenant, maxConcurrentPerTenant)).Wait(0);

    public void Exit(Guid tenantId) => _slots[tenantId].Release();
}
