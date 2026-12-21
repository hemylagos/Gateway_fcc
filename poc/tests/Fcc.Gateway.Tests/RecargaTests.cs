using System.Collections.Frozen;
using Fcc.Gateway.Edge;
using Microsoft.Extensions.Logging;

namespace Fcc.Gateway.Tests;

/// <summary>CA-18: estado de la última recarga y un solo aviso por elemento excluido (CAMBIOS-GATEWAY-8, 3.1).</summary>
public class RecargaTests
{
    private static readonly ExcludedItem RutaRota = new("route", "api-v2", "El cluster 'no-existe' no existe o fue excluido");

    /// <summary>Lo mismo que hace EdgeConfigLoader.ReloadAsync al final: avisar contra los excluidos anteriores y cambiar el estado.</summary>
    private static void Recargar(EdgeState state, ILogger logger, long version, params ExcludedItem[] excluidos)
    {
        EdgeConfigLoader.AvisarExcluidos(logger, state.Excluded, excluidos);
        state.Swap(Datos(version), excluidos);
    }

    private static EdgeData Datos(long version) => new(version,
        FrozenDictionary<Guid, TenantEdge>.Empty, FrozenDictionary<string, Guid>.Empty,
        FrozenDictionary<string, InboundConnection>.Empty, FrozenDictionary<string, ApiCredential>.Empty,
        FrozenDictionary<string, PlanLimit>.Empty);

    [Fact]
    public void Una_ruta_invalida_avisa_una_sola_vez_aunque_haya_dos_recargas()
    {
        var state = new EdgeState();
        var log = new LoggerDePrueba();

        Recargar(state, log, 1, RutaRota);
        Recargar(state, log, 2, RutaRota);

        var avisos = log.Entradas.Where(e => e.Nivel == LogLevel.Warning).ToList();
        Assert.Single(avisos);
        Assert.Equal("Excluido route/api-v2: El cluster 'no-existe' no existe o fue excluido", avisos[0].Mensaje);
        Assert.Single(state.Excluded);
    }

    [Fact]
    public void Al_corregir_la_ruta_sale_de_excluded_y_se_avisa()
    {
        var state = new EdgeState();
        var log = new LoggerDePrueba();

        Recargar(state, log, 1, RutaRota);
        Recargar(state, log, 2);

        Assert.Empty(state.Excluded);
        Assert.Single(log.Entradas, e => e.Nivel == LogLevel.Warning);
        Assert.Single(log.Entradas, e => e.Nivel == LogLevel.Information && e.Mensaje == "Ya no está excluido route/api-v2");
    }

    [Fact]
    public void Si_se_rompe_otra_vez_vuelve_a_avisar()
    {
        var state = new EdgeState();
        var log = new LoggerDePrueba();

        Recargar(state, log, 1, RutaRota);
        Recargar(state, log, 2);
        Recargar(state, log, 3, RutaRota);

        Assert.Equal(2, log.Entradas.Count(e => e.Nivel == LogLevel.Warning));
    }

    [Fact]
    public void El_mismo_elemento_excluido_por_otro_motivo_avisa_otra_vez()
    {
        var state = new EdgeState();
        var log = new LoggerDePrueba();

        Recargar(state, log, 1, RutaRota);
        Recargar(state, log, 2, RutaRota with { Error = "La ruta '/rota/{**todo}/{x}' no es válida" });

        Assert.Equal(2, log.Entradas.Count(e => e.Nivel == LogLevel.Warning));
        Assert.DoesNotContain(log.Entradas, e => e.Nivel == LogLevel.Information);
    }

    [Fact]
    public void Cada_elemento_excluido_nuevo_tiene_su_aviso()
    {
        var state = new EdgeState();
        var log = new LoggerDePrueba();
        var cluster = new ExcludedItem("cluster", "lento", "activity_timeout_ms debe ser mayor que 0");

        Recargar(state, log, 1, RutaRota);
        Recargar(state, log, 2, RutaRota, cluster);

        Assert.Equal(2, log.Entradas.Count(e => e.Nivel == LogLevel.Warning));
        Assert.Contains(log.Entradas, e => e.Mensaje == "Excluido cluster/lento: activity_timeout_ms debe ser mayor que 0");
    }

    [Fact]
    public void LastReload_guarda_version_duracion_y_excluidos()
    {
        var state = new EdgeState();
        Assert.Null(state.LastReload);

        state.Swap(Datos(81), [RutaRota]);
        state.RecordReload(ok: true, durationMs: 42);

        var r = state.LastReload!;
        Assert.Equal(81, r.Version);
        Assert.Equal(42, r.DurationMs);
        Assert.True(r.Ok);
        Assert.Equal(1, r.ExcludedCount);
        Assert.True(DateTimeOffset.UtcNow - r.At < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Una_recarga_fallida_queda_con_ok_false_y_la_version_anterior()
    {
        var state = new EdgeState();
        state.Swap(Datos(81), [RutaRota]);
        state.RecordReload(ok: true, durationMs: 42);

        // La recarga falla antes del Swap: los datos y los excluidos siguen siendo los de la versión 81.
        state.RecordReload(ok: false, durationMs: 7);

        var r = state.LastReload!;
        Assert.False(r.Ok);
        Assert.Equal(81, r.Version);
        Assert.Equal(7, r.DurationMs);
        Assert.Equal(1, r.ExcludedCount);
        Assert.Equal(81, state.Data.Version);
    }

    private sealed class LoggerDePrueba : ILogger
    {
        public List<(LogLevel Nivel, string Mensaje)> Entradas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entradas.Add((logLevel, formatter(state, exception)));
    }
}
