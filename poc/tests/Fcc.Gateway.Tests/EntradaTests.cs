using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Pipeline;
using Fcc.Gateway.RateLimiting;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Yarp.ReverseProxy.Configuration;

namespace Fcc.Gateway.Tests;

/// <summary>La entrada completa (límite por IP, YARP y EdgeMiddleware) hacia un FCC falso (AV-20).</summary>
public abstract class EscenarioEntrada : IAsyncLifetime
{
    protected const string AppSecret = "app-secret-de-prueba";
    protected const int UnMiB = 1024 * 1024;
    protected const int TresMiB = 3 * UnMiB;      // límite de los webhooks de Meta (AV-21)
    protected static readonly Guid Bien = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ConError = Guid.Parse("22222222-2222-2222-2222-222222222222");

    protected readonly ConcurrentQueue<long> _recibidas = new();      // bytes de cada cuerpo que llegó a FCC
    private WebApplication _fcc = null!;
    protected WebApplication _gateway = null!;
    protected HttpClient _http = null!;
    private TrafficLog _log = null!;

    public async Task InitializeAsync()
    {
        var f = WebApplication.CreateBuilder();
        f.Logging.ClearProviders();
        f.WebHost.ConfigureKestrel(k => k.ResponseHeaderEncodingSelector = _ => Encoding.Latin1);
        _fcc = f.Build();
        _fcc.Urls.Add("http://127.0.0.1:0");
        _fcc.Run(async ctx =>
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            _recibidas.Enqueue(ms.Length);
            ctx.Response.Headers["X-Nombre"] = "Médico";
            await ctx.Response.WriteAsync("ok");
        });
        await _fcc.StartAsync();

        var state = new EdgeState { Replica = "prueba" };
        state.Swap(new EdgeData(1,
            new Dictionary<Guid, TenantEdge>
            {
                [Bien] = new(Bien, "profesional", "active"),
                [ConError] = new(ConError, "roto", "active"),
            }.ToFrozenDictionary(),
            new Dictionary<string, Guid>
            {
                [EdgeData.BindingKey("whatsapp", EdgeData.PhoneNumber, "bien")] = Bien,
                [EdgeData.BindingKey("whatsapp", EdgeData.PhoneNumber, "con-error")] = ConError,
            }.ToFrozenDictionary(),
            FrozenDictionary<string, InboundConnection>.Empty,
            FrozenDictionary<string, ApiCredential>.Empty,
            // Ventana de 0: el cargador ya no la deja pasar (ConexionesEntrada); aquí provoca un error interno.
            new Dictionary<string, PlanLimit> { [EdgeData.LimitKey("roto", "meta_webhook")] = new(1, 0, false) }.ToFrozenDictionary()), []);

        var g = WebApplication.CreateBuilder();
        g.Logging.ClearProviders();
        g.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Meta:AppSecret"] = AppSecret, ["Edge:GlobalPerIpPerMinute"] = "3", ["Edge:MetaPerIpPerMinute"] = "1000",
        });
        g.Services.AddSingleton(state);
        g.Services.AddSingleton<TrafficLog>();
        g.Services.AddSingleton<JwtVerifier>();
        g.Services.AddSingleton<TenantRateLimiter>();
        g.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(new ConfigurationOptions
        {
            EndPoints = { "127.0.0.1:1" }, AbortOnConnectFail = false, ConnectTimeout = 200, ConnectRetry = 0,
        }));
        g.Services.AddEncabezadosLatin1();
        Servicios(g.Services);
        g.Services.AddLimitePorIp(g.Configuration);
        var rutas = new EdgeProxyConfigProvider();
        rutas.Publish(
            [
                new RouteConfig
                {
                    RouteId = "webhook", ClusterId = "fcc", Match = new RouteMatch { Path = "/webhooks/whatsapp", Methods = ["POST"] },
                    Metadata = new Dictionary<string, string> { ["auth_mode"] = "meta_signature", ["route_family"] = "meta_webhook" },
                },
                new RouteConfig
                {
                    RouteId = "hooks", ClusterId = "fcc", Match = new RouteMatch { Path = "/hooks/{connectionId}", Methods = ["POST"] },
                    Metadata = new Dictionary<string, string> { ["auth_mode"] = "connection", ["route_family"] = "webhook" },
                },
                new RouteConfig
                {
                    RouteId = "api", ClusterId = "fcc", Match = new RouteMatch { Path = "/api/{**rest}" },
                    Metadata = new Dictionary<string, string> { ["auth_mode"] = "none", ["route_family"] = "api" },
                },
            ],
            [new ClusterConfig
            {
                ClusterId = "fcc",
                Destinations = new Dictionary<string, DestinationConfig> { ["d1"] = new() { Address = _fcc.Urls.First() } },
            }]);
        g.Services.AddSingleton<IProxyConfigProvider>(rutas);
        g.Services.AddReverseProxy();
        _gateway = g.Build();
        _gateway.Urls.Add("http://127.0.0.1:0");
        _gateway.UseRateLimiter();
        _gateway.MapReverseProxy(p => p.UseMiddleware<EdgeMiddleware>());
        await _gateway.StartAsync();
        _log = _gateway.Services.GetRequiredService<TrafficLog>();
        _http = new HttpClient(new SocketsHttpHandler { ResponseHeaderEncodingSelector = (_, _) => Encoding.Latin1 })
        {
            BaseAddress = new Uri(_gateway.Urls.First()),
        };
    }

    /// <summary>Lo que cada clase agrega al gateway, p. ej. una cola.</summary>
    protected virtual void Servicios(IServiceCollection servicios) { }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _gateway.DisposeAsync();
        await _fcc.DisposeAsync();
    }

    protected static byte[] Mensaje(string numero, int largo = 0)
    {
        var json = $$$$"""{"object":"whatsapp_business_account","entry":[{"id":"w","changes":[{"value":{"metadata":{"phone_number_id":"{{{{numero}}}}"}}}]}]}""";
        return Encoding.UTF8.GetBytes(json.PadRight(largo));        // los espacios al final siguen siendo JSON válido
    }

    protected Task<HttpResponseMessage> WebhookAsync(byte[] cuerpo, bool porPartes = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/whatsapp") { Content = new ByteArrayContent(cuerpo) };
        req.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(AppSecret), cuerpo)));
        req.Headers.TransferEncodingChunked = porPartes;
        return _http.SendAsync(req);
    }

    protected async Task<TrafficEntry> RegistroAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await _log.Reader.ReadAsync(cts.Token);
    }
}

public class EntradaTests : EscenarioEntrada
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Un_webhook_de_Meta_de_mas_de_3_MiB_da_413_tambien_si_llega_por_partes(bool porPartes)
    {
        var r = await WebhookAsync(Mensaje("bien", TresMiB + 1), porPartes);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, r.StatusCode);
        var registro = await RegistroAsync();
        Assert.Equal((413, "body_too_large"), (registro.Status, registro.Error));
        Assert.Empty(_recibidas);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Un_webhook_de_Meta_de_3_MiB_justos_llega_completo_a_FCC(bool porPartes)
    {
        var r = await WebhookAsync(Mensaje("bien", TresMiB), porPartes);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(TresMiB, Assert.Single(_recibidas));
    }

    [Theory]
    [InlineData(UnMiB, false, 404, "unknown_connection")]        // cabe: pasa a buscar la conexión, que aquí no existe
    [InlineData(UnMiB + 1, false, 413, "body_too_large")]
    [InlineData(UnMiB + 1, true, 413, "body_too_large")]
    public async Task Los_demas_webhooks_siguen_con_el_limite_de_1_MiB(int largo, bool porPartes, int codigo, string error)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/hooks/x") { Content = new ByteArrayContent(new byte[largo]) };
        req.Headers.TransferEncodingChunked = porPartes;

        Assert.Equal(codigo, (int)(await _http.SendAsync(req)).StatusCode);
        var registro = await RegistroAsync();
        Assert.Equal((codigo, error), (registro.Status, registro.Error));
        Assert.Empty(_recibidas);
    }

    [Fact]
    public async Task Un_error_interno_da_500_con_su_traza_y_queda_en_el_registro_como_500()
    {
        var r = await WebhookAsync(Mensaje("con-error"));

        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        var registro = await RegistroAsync();
        Assert.Equal((500, "internal_error"), (registro.Status, registro.Error));
        Assert.Equal(registro.TraceId, r.Headers.GetValues("X-Correlation-Id").Single());
        Assert.Contains("\"error\":\"internal_error\"", await r.Content.ReadAsStringAsync());
        Assert.Empty(_recibidas);
    }

    [Fact]
    public async Task Si_el_cliente_corta_a_mitad_del_cuerpo_queda_como_499_y_no_como_200()
    {
        using (var tcp = new TcpClient())
        {
            var uri = new Uri(_gateway.Urls.First());
            await tcp.ConnectAsync(uri.Host, uri.Port);
            await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                "POST /webhooks/whatsapp HTTP/1.1\r\nHost: x\r\nContent-Length: 1000\r\n\r\n{\"a\":"));
            await Task.Delay(300);
            tcp.Client.LingerState = new LingerOption(true, 0);     // corte brusco (RST)
        }

        var registro = await RegistroAsync();
        Assert.Equal((499, "client_closed"), (registro.Status, registro.Error));
    }

    [Fact]
    public async Task Un_encabezado_de_FCC_con_tilde_llega_igual()
    {
        var r = await _http.GetAsync("/api/x");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("Médico", r.Headers.GetValues("X-Nombre").Single());
    }

    [Fact]
    public async Task El_webhook_de_WhatsApp_usa_el_cupo_de_Meta_y_las_demas_rutas_el_general()
    {
        // Cupo general: 3 por minuto. Cupo de Meta: 1000.
        for (var i = 0; i < 6; i++) Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien"))).StatusCode);

        // 7 llamadas: aunque caigan en un cambio de minuto, alguna pasa del cupo de 3.
        var codigos = new List<HttpStatusCode>();
        for (var i = 0; i < 7; i++) codigos.Add((await _http.GetAsync("/api/x")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, codigos[0]);             // los webhooks no gastaron este cupo
        Assert.Contains(HttpStatusCode.TooManyRequests, codigos);
    }
}
