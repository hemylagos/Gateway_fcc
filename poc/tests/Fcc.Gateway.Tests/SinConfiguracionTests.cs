using System.Collections.Frozen;
using System.Net;
using System.Text.Json;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Fcc.Gateway.Tests;

/// <summary>CA-12: una réplica que arrancó sin PostgreSQL falla de forma ordenada (CAMBIOS-GATEWAY-8, 3.2).</summary>
public class SinConfiguracionTests : IAsyncLifetime
{
    private readonly EdgeState _state = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private int _reenviadas;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        b.Services.AddSingleton(_state);
        _app = b.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.UseSinConfiguracion();
        _app.MapSalud();
        _app.MapGet("/edge/status", () => Results.Ok(new { ok = true }));
        // Lo que haría YARP o la salida: contar lo que se reenvía.
        _app.Map("/{**resto}", () => { Interlocked.Increment(ref _reenviadas); return Results.Ok("reenviado"); });
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private static EdgeData Datos(long version) => new(version,
        FrozenDictionary<Guid, TenantEdge>.Empty, FrozenDictionary<string, Guid>.Empty,
        FrozenDictionary<string, InboundConnection>.Empty, FrozenDictionary<string, ApiCredential>.Empty,
        FrozenDictionary<string, PlanLimit>.Empty);

    [Fact]
    public async Task Sin_configuracion_healthz_responde_200()
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task Sin_configuracion_readyz_responde_503_no_config()
    {
        var r = await _http.GetAsync("/readyz");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("no_config", JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("GET", "/v1/contacts")]
    [InlineData("POST", "/webhooks/meta")]
    [InlineData("POST", "/hooks/conn_1")]
    [InlineData("GET", "/salida/erp/api/clientes")]
    [InlineData("GET", "/healthz/otra")]
    public async Task Sin_configuracion_cualquier_otra_llamada_da_503_sin_reenviar(string metodo, string ruta)
    {
        var r = await _http.SendAsync(new HttpRequestMessage(new HttpMethod(metodo), ruta) { Content = new StringContent("{}") });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("no_config", r.Headers.GetValues("X-Fcc-Error").Single());
        Assert.True(r.Headers.Contains("X-Correlation-Id"));
        Assert.NotNull(r.Headers.RetryAfter);
        var cuerpo = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("no_config", cuerpo.GetProperty("error").GetString());
        Assert.Equal(0, _reenviadas);
    }

    [Fact]
    public async Task Sin_configuracion_el_estado_sigue_disponible()
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/edge/status")).StatusCode);
    }

    [Fact]
    public async Task Al_cargar_la_configuracion_atiende_sin_reiniciar()
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _http.GetAsync("/v1/x")).StatusCode);

        _state.Swap(Datos(7), []);

        var ready = await _http.GetAsync("/readyz");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(7, JsonDocument.Parse(await ready.Content.ReadAsStringAsync()).RootElement.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/v1/x")).StatusCode);
        Assert.Equal(1, _reenviadas);
    }

    [Fact]
    public async Task Una_replica_con_configuracion_sigue_atendiendo_si_una_recarga_falla()
    {
        _state.Swap(Datos(7), []);
        _state.LastReloadError = "PostgreSQL no responde";
        _state.RecordReload(ok: false, durationMs: 5000);

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/readyz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/v1/x")).StatusCode);
    }

    [Fact]
    public async Task Una_configuracion_con_version_0_tambien_cuenta_como_cargada()
    {
        _state.Swap(Datos(0), []);   // base recién creada, sin cambios todavía
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/readyz")).StatusCode);
    }

    [Theory]
    [InlineData("Host=pg;Database=fcc;Username=u;Password=p", 5)]
    [InlineData("Host=pg;Database=fcc;Username=u;Password=p;Command Timeout=60", 5)]
    [InlineData("Host=pg;Database=fcc;Username=u;Password=p;Timeout=30", 30)]
    [InlineData("Host=pg;Database=fcc;Username=u;Password=p;timeout=2", 2)]
    public void La_conexion_espera_5_s_salvo_que_la_cadena_diga_otra_cosa(string cadena, int esperado)
    {
        var resultado = new NpgsqlConnectionStringBuilder(EdgeConfigLoader.ConTiempoDeConexion(cadena));
        Assert.Equal(esperado, resultado.Timeout);
        Assert.Equal("p", resultado.Password);
    }
}
