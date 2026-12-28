using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Fcc.Gateway.Pipeline;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Fcc.Gateway.Tests;

/// <summary>OpenTelemetry y span link en la entrada (COR-06, CAMBIOS-GATEWAY-8 3.4).</summary>
public class TrazasTests : IAsyncLifetime
{
    private const string Externa = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string TraceparentExterno = "00-" + Externa + "-00f067aa0ba902b7-01";

    private readonly ConcurrentQueue<Activity> _spans = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        b.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [Trazas.VariableEndpoint] = "http://127.0.0.1:9" });
        // Igual que Program.cs con el rol de entrada.
        b.Services.AddSingleton<DistributedContextPropagator, IgnoreInboundTracePropagator>();
        b.Services.AddTrazas(b.Configuration, "ingress", "prueba", t => t.AddProcessor(new Captura(_spans)));
        _app = b.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.UseTrazaExterna();
        _app.MapGet("/actividad", () =>
        {
            var a = Activity.Current!;
            return Results.Ok(new
            {
                traceId = a.TraceId.ToString(),
                parent = a.ParentSpanId.ToString(),
                links = a.Links.Select(l => l.Context.TraceId.ToString()).ToArray(),
            });
        });
        _app.MapGet("/webhooks/meta", () => Results.Text("ok"));
        // Llama con HttpClient a sí mismo, con una consulta, para ver el span de cliente.
        _app.MapGet("/llamar", async (HttpContext ctx) =>
        {
            using var http = new HttpClient();
            await http.GetAsync(_app.Urls.First() + "/webhooks/meta?token=abc");
            return Results.Ok();
        });
        await _app.StartAsync();
        // Como un cliente de afuera: el traceparent que se manda es el de la prueba, no el del HttpClient de la prueba
        // (que está en el mismo proceso y OpenTelemetry también lo instrumenta).
        _http = new HttpClient(new SocketsHttpHandler { ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() })
        {
            BaseAddress = new Uri(_app.Urls.First()),
        };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class Captura(ConcurrentQueue<Activity> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => spans.Enqueue(data);
    }

    /// <summary>
    /// Solo los spans de este servidor: el listener de OpenTelemetry es de todo el proceso y las otras pruebas
    /// corren en paralelo con sus propios servidores.
    /// </summary>
    private async Task<List<Activity>> EsperarSpans(int cuantos)
    {
        var puerto = new Uri(_app.Urls.First()).Port;
        List<Activity> nuestros() => _spans.Where(s => Equals(s.GetTagItem("server.port"), puerto)).ToList();
        var limite = DateTime.UtcNow.AddSeconds(5);
        while (nuestros().Count < cuantos && DateTime.UtcNow < limite) await Task.Delay(50);
        await Task.Delay(100);
        return nuestros();
    }

    private record Actividad(string TraceId, string Parent, string[] Links);

    [Fact]
    public async Task La_traza_de_afuera_queda_como_link_y_no_como_padre()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/actividad");
        req.Headers.Add("traceparent", TraceparentExterno);

        var a = (await (await _http.SendAsync(req)).Content.ReadFromJsonAsync<Actividad>())!;

        Assert.NotEqual(Externa, a.TraceId);
        Assert.Equal(default(ActivitySpanId).ToString(), a.Parent);   // raíz propia
        Assert.Equal([Externa], a.Links);
    }

    [Fact]
    public async Task El_link_llega_al_span_exportado()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/actividad");
        req.Headers.Add("traceparent", TraceparentExterno);
        await _http.SendAsync(req);

        var span = Assert.Single(await EsperarSpans(2), s => s.Kind == ActivityKind.Server);
        Assert.NotEqual(Externa, span.TraceId.ToString());
        Assert.Contains(span.Links, l => l.Context.TraceId.ToString() == Externa);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("basura")]
    [InlineData("00-00000000000000000000000000000000-00f067aa0ba902b7-01")]   // id inválido
    public async Task Sin_traceparent_valido_no_hay_link(string? traceparent)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/actividad");
        if (traceparent is not null) req.Headers.TryAddWithoutValidation("traceparent", traceparent);

        var a = (await (await _http.SendAsync(req)).Content.ReadFromJsonAsync<Actividad>())!;

        Assert.Empty(a.Links);
        Assert.Equal(default(ActivitySpanId).ToString(), a.Parent);
    }

    [Fact]
    public async Task Ningun_atributo_tiene_la_consulta_ni_el_verify_token()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/webhooks/meta?hub.mode=subscribe&hub.verify_token=SECRETO&hub.challenge=1");
        req.Headers.Add("X-Api-Key", "clave-secreta");
        req.Headers.Add("traceparent", TraceparentExterno);
        await _http.SendAsync(req);
        await _http.GetAsync("/llamar");

        var spans = await EsperarSpans(4);   // los de /webhooks/meta, /llamar, sus clientes y el /webhooks/meta que llama
        Assert.Contains(spans, s => s.Kind == ActivityKind.Client);
        foreach (var span in spans)
        {
            Assert.DoesNotContain("?", span.DisplayName);
            foreach (var (clave, valor) in span.TagObjects)
            {
                var texto = valor?.ToString() ?? "";
                Assert.False(texto.Contains('?'), $"{clave} = {texto}");
                Assert.False(texto.Contains("verify_token") || texto.Contains("SECRETO") || texto.Contains("abc")
                    || texto.Contains("clave-secreta"), $"{clave} = {texto}");
                Assert.False(clave == "url.query" || clave.StartsWith("http.request.header."), clave);
            }
        }
    }

    [Fact]
    public void El_filtro_limpia_cualquier_span()
    {
        using var a = new Activity("GET /webhooks/meta?hub.verify_token=x");
        a.SetTag("url.full", "http://erp/api/clientes?documento=0801");
        a.SetTag("url.query", "documento=0801");
        a.SetTag("url.path", "/api/clientes");
        a.SetTag("http.request.header.x-api-key", "k");
        a.SetTag("http.response.header.set-cookie", "s");
        a.SetTag("otro", "algo?con=consulta");
        a.SetTag("mensaje", "hub.verify_token incorrecto");
        a.SetTag("fcc.route_id", "api-v1");
        a.SetTag("http.response.status_code", 200);
        a.DisplayName = "GET /webhooks/meta?hub.verify_token=x";

        new FiltroDeAtributos().OnEnd(a);

        Assert.Equal("http://erp/api/clientes", a.GetTagItem("url.full"));
        Assert.Equal("/api/clientes", a.GetTagItem("url.path"));
        Assert.Equal("api-v1", a.GetTagItem("fcc.route_id"));
        Assert.Equal(200, a.GetTagItem("http.response.status_code"));
        foreach (var clave in new[] { "url.query", "http.request.header.x-api-key", "http.response.header.set-cookie", "otro", "mensaje" })
            Assert.Null(a.GetTagItem(clave));
        Assert.Equal("GET /webhooks/meta", a.DisplayName);
    }

    [Fact]
    public void En_la_salida_el_filtro_deja_solo_la_conexion_y_el_host()
    {
        using var servidor = new Activity("GET /salida/{conexion}/{**ruta}");
        servidor.SetTag("url.path", "/salida/erp/api/clientes/0801199012345");
        servidor.SetTag("http.route", "/salida/{conexion}/{**ruta}");
        using var cliente = new Activity("GET");
        cliente.SetTag("url.full", "https://erp.cliente.hn:8443/api/clientes/0801199012345?x=1");
        cliente.SetTag("server.address", "erp.cliente.hn");

        var filtro = new FiltroDeAtributos(salida: true);
        filtro.OnEnd(servidor);
        filtro.OnEnd(cliente);

        Assert.Equal("/salida/erp", servidor.GetTagItem("url.path"));
        Assert.Equal("/salida/{conexion}/{**ruta}", servidor.GetTagItem("http.route"));
        Assert.Equal("https://erp.cliente.hn:8443", cliente.GetTagItem("url.full"));
        Assert.Equal("erp.cliente.hn", cliente.GetTagItem("server.address"));

        using var salud = new Activity("GET");
        salud.SetTag("url.path", "/readyz");
        filtro.OnEnd(salud);
        Assert.Equal("/readyz", salud.GetTagItem("url.path"));

        // En la entrada la ruta se queda (el registro también la guarda, sin la consulta).
        using var entrada = new Activity("GET");
        entrada.SetTag("url.path", "/v1/contacts");
        new FiltroDeAtributos().OnEnd(entrada);
        Assert.Equal("/v1/contacts", entrada.GetTagItem("url.path"));
    }

    [Fact]
    public void La_clave_de_un_proveedor_no_queda_en_los_spans()
    {
        const string clave = "prov-0123456789abcdef0123456789abcdef";
        using var a = new Activity($"POST /webhooks/proveedor/{clave}");
        a.SetTag("url.path", $"/webhooks/Proveedor/{clave}");
        a.SetTag("url.full", $"http://fcc:8080/webhooks/proveedor/{clave}?hub.verify_token=abc");
        a.SetTag("otro", $"no se encontró {clave.ToUpperInvariant()}");
        a.SetTag("server.address", "fcc");

        new FiltroDeAtributos().OnEnd(a);

        Assert.Equal("POST /webhooks/proveedor", a.DisplayName);
        Assert.Equal("/webhooks/proveedor", a.GetTagItem("url.path"));
        Assert.Equal("http://fcc:8080/webhooks/proveedor", a.GetTagItem("url.full"));
        Assert.Equal("no se encontró prov-***", a.GetTagItem("otro"));
        Assert.Equal("fcc", a.GetTagItem("server.address"));
    }

    [Fact]
    public void Sin_la_variable_no_se_registra_OpenTelemetry()
    {
        var servicios = new ServiceCollection();
        servicios.AddTrazas(new ConfigurationBuilder().Build(), "ingress", "prueba");
        Assert.DoesNotContain(servicios, s => s.ServiceType.FullName?.StartsWith("OpenTelemetry", StringComparison.Ordinal) == true);

        var con = new ServiceCollection();
        con.AddTrazas(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [Trazas.VariableEndpoint] = "http://jaeger:4317" }).Build(), "ingress", "prueba");
        Assert.Contains(con, s => s.ServiceType == typeof(TracerProvider));
    }
}
