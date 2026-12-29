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
    protected readonly ConcurrentQueue<IHeaderDictionary> _encabezados = new();      // los de cada llamada que llegó a FCC
    protected readonly ConcurrentQueue<byte[]> _cuerpos = new();
    private WebApplication _fcc = null!;
    protected WebApplication _gateway = null!;
    protected HttpClient _http = null!;
    private TrafficLog _log = null!;

    public async Task InitializeAsync()
    {
        var f = WebApplication.CreateBuilder();
        f.Logging.ClearProviders();
        f.WebHost.ConfigureKestrel(k =>
        {
            k.ResponseHeaderEncodingSelector = _ => Encoding.Latin1;
            k.RequestHeaderEncodingSelector = _ => Encoding.Latin1;       // cada byte, un carácter: así se comparan
        });
        _fcc = f.Build();
        _fcc.Urls.Add("http://127.0.0.1:0");
        _fcc.Run(async ctx =>
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            _recibidas.Enqueue(ms.Length);
            _cuerpos.Enqueue(ms.ToArray());
            if (int.TryParse(ctx.Request.Headers["Estado-De-Prueba"], out var estado)) ctx.Response.StatusCode = estado;
            _encabezados.Enqueue(new HeaderDictionary(ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase)));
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
        g.Logging.AddProvider(new RegistroMudo());
        g.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Meta:AppSecret"] = AppSecret, ["Edge:GlobalPerIpPerMinute"] = "3", ["Edge:MetaPerIpPerMinute"] = "1000",
            ["Edge:ApiPerIpPerMinute"] = "5",
        });
        g.Configuration.AddInMemoryCollection(Configuracion);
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
                new RouteConfig
                {
                    RouteId = "fcc-proveedor", ClusterId = "fcc",
                    Match = new RouteMatch { Path = "/webhooks/proveedor/{clave:regex(^prov-[0-9a-f]{{32}}$)}", Methods = ["GET", "POST"] },
                    Metadata = new Dictionary<string, string> { ["auth_mode"] = "none", ["route_family"] = "provider_webhook" },
                },
                new RouteConfig
                {
                    RouteId = "api-v1", ClusterId = "fcc", Match = new RouteMatch { Path = "/v1/{**rest}" },
                    Metadata = new Dictionary<string, string> { ["auth_mode"] = "none", ["route_family"] = "api" },
                },
            ],
            [new ClusterConfig
            {
                ClusterId = "fcc",
                Destinations = new Dictionary<string, DestinationConfig> { ["d1"] = new() { Address = _fcc.Urls.First() } },
            }]);
        g.Services.AddSingleton<IProxyConfigProvider>(rutas);
        g.Services.AddProxyDeEntrada();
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

    /// <summary>
    /// No escribe nada, pero está activo como el de producción. ASP.NET solo crea la traza de cada llamada si hay un registro
    /// activo o alguien escuchando: sin esto, traceparent dependía de que otra prueba tuviera las trazas encendidas a la vez.
    /// </summary>
    private sealed class RegistroMudo : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoria) => this;
        public IDisposable? BeginScope<TState>(TState estado) where TState : notnull => null;
        public bool IsEnabled(LogLevel nivel) => nivel == LogLevel.Critical;
        public void Log<TState>(LogLevel nivel, EventId id, TState estado, Exception? ex, Func<TState, Exception?, string> formato) { }
        public void Dispose() { }
    }

    protected Task ApagarFccAsync() => _fcc.StopAsync();

    /// <summary>Lo que cada clase agrega al gateway, p. ej. una cola.</summary>
    protected virtual void Servicios(IServiceCollection servicios) { }

    /// <summary>Lo que cada clase cambia de la configuración.</summary>
    protected virtual Dictionary<string, string?> Configuracion => [];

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

    [Theory]
    [InlineData(true)]      // corte brusco (RST)
    [InlineData(false)]     // cierre con aviso (FIN)
    public async Task Si_el_cliente_corta_a_mitad_del_cuerpo_queda_como_499_y_no_como_200(bool brusco)
    {
        using (var tcp = new TcpClient())
        {
            var uri = new Uri(_gateway.Urls.First());
            await tcp.ConnectAsync(uri.Host, uri.Port);
            await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                "POST /webhooks/whatsapp HTTP/1.1\r\nHost: x\r\nContent-Length: 1000\r\n\r\n{\"a\":"));
            await Task.Delay(300);
            if (brusco) tcp.Client.LingerState = new LingerOption(true, 0);
            else tcp.Client.Shutdown(SocketShutdown.Both);
            tcp.Client.Close();     // el socket directo: TcpClient.Dispose siempre avisa el cierre antes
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

    // ---------- /v1, la API pública de FCC (CAMBIOS-GATEWAY-15) ----------

    [Theory]
    [InlineData("POST", "/v1/oauth/token", "Basic token-secreto")]
    [InlineData("GET", "/v1/me", "Bearer token-secreto")]
    public async Task En_v1_la_credencial_llega_igual_a_FCC_y_no_se_puede_fingir_el_negocio(string metodo, string ruta, string credencial)
    {
        var req = new HttpRequestMessage(new HttpMethod(metodo), ruta + "?dato=privado");
        req.Headers.TryAddWithoutValidation("Authorization", credencial);
        req.Headers.Add("X-Fcc-Tenant-Id", Bien.ToString());
        if (metodo == "POST") req.Content = new StringContent("grant_type=client_credentials");

        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(req)).StatusCode);
        var llegaron = Assert.Single(_encabezados);
        Assert.Equal(credencial, llegaron.Authorization);
        Assert.False(llegaron.ContainsKey("X-Fcc-Tenant-Id"));
        var registro = await RegistroAsync();
        Assert.Equal((ruta, (Guid?)null, 200), (registro.Path, registro.TenantId, registro.Status));
        Assert.DoesNotContain("token-secreto", registro.ToString());
        Assert.DoesNotContain("privado", registro.ToString());
    }

    [Theory]
    [InlineData("/v1/mensajes", 128 * 1024, false, 200)]
    [InlineData("/v1/mensajes", 128 * 1024, true, 200)]
    [InlineData("/v1/mensajes", 128 * 1024 + 1, false, 413)]
    [InlineData("/v1/mensajes", 128 * 1024 + 1, true, 413)]
    [InlineData("/V1/mensajes", 200 * 1024, true, 413)]          // las rutas no distinguen mayúsculas
    [InlineData("/api/archivos", 200 * 1024, true, 200)]         // la consola no tiene este límite
    public async Task El_cuerpo_de_v1_llega_hasta_128_KiB_y_si_se_pasa_no_llega_nada_a_FCC(string ruta, int largo, bool porPartes, int codigo)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, ruta) { Content = new ByteArrayContent(new byte[largo]) };
        req.Headers.TransferEncodingChunked = porPartes;

        Assert.Equal(codigo, (int)(await _http.SendAsync(req)).StatusCode);
        var registro = await RegistroAsync();
        Assert.Equal((codigo, codigo == 413 ? "body_too_large" : null), (registro.Status, registro.Error));
        if (codigo == 200) Assert.Equal(largo, Assert.Single(_recibidas));
        else Assert.Empty(_recibidas);
    }

    [Fact]
    public async Task El_cupo_por_IP_de_v1_no_gasta_el_de_Meta_ni_el_de_las_demas_rutas()
    {
        // Cupo de /v1: 5 por minuto. 11 llamadas: aunque caigan en un cambio de minuto, alguna se pasa.
        var codigos = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++) codigos.Add((await _http.GetAsync("/v1/me")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, codigos[0]);
        Assert.Contains(HttpStatusCode.TooManyRequests, codigos);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/x")).StatusCode);
    }

    // ---------- proveedores de WhatsApp (CAMBIOS-GATEWAY-16) ----------

    private const string Proveedor = "/webhooks/proveedor/prov-0123456789abcdef0123456789abcdef";

    private async Task<HttpResponseMessage> ProveedorAsync(string metodo, string ruta, byte[]? cuerpo = null, string encabezado = "X-A",
        string valor = "abc", Encoding? codificacion = null, bool porPartes = false)
    {
        using var http = new HttpClient(new SocketsHttpHandler { RequestHeaderEncodingSelector = (_, _) => codificacion ?? Encoding.UTF8 }) { BaseAddress = _http.BaseAddress };
        var req = new HttpRequestMessage(new HttpMethod(metodo), ruta);
        if (cuerpo is not null) req.Content = new ByteArrayContent(cuerpo);
        req.Headers.TryAddWithoutValidation(encabezado, valor);
        req.Headers.TryAddWithoutValidation("X-Fcc-Tenant-Id", Bien.ToString());
        if (porPartes) req.Headers.TransferEncodingChunked = true;
        return await http.SendAsync(req);
    }

    [Theory]
    [InlineData("auth-x-cualquiera", "token-secreto", false)]
    [InlineData("auth_token", "token-secreto", false)]
    [InlineData("token.con.punto", "token-secreto", false)]
    [InlineData("Authorization", "Bearer token-secreto", false)]
    [InlineData("X-Hub-Signature-256", "sha256=no-es-la-de-Meta", false)]
    [InlineData("X-Nombre", "Médico", false)]
    [InlineData("X-Nombre", "Médico", true)]
    public async Task El_aviso_de_un_proveedor_llega_a_FCC_con_los_mismos_bytes(string encabezado, string valor, bool latin1)
    {
        var codificacion = latin1 ? Encoding.Latin1 : Encoding.UTF8;
        var cuerpo = Encoding.UTF8.GetBytes("{ \"a\" :\t\"ñ\"  }\r\n\n \0");

        Assert.Equal(HttpStatusCode.OK, (await ProveedorAsync("POST", Proveedor, cuerpo, encabezado, valor, codificacion)).StatusCode);

        Assert.Equal(cuerpo, Assert.Single(_cuerpos));
        var llegaron = Assert.Single(_encabezados);
        Assert.Equal(Encoding.Latin1.GetString(codificacion.GetBytes(valor)), llegaron[encabezado].ToString());
        Assert.False(llegaron.ContainsKey("X-Fcc-Tenant-Id"));
        var registro = await RegistroAsync();
        Assert.Equal(("/webhooks/proveedor", (Guid?)null, 200), (registro.Path, registro.TenantId, registro.Status));
        Assert.DoesNotContain("prov-", registro.ToString());
        // Nada que parezca hexadecimal: el registro trae el id de la traza, que es al azar, y "abc" salía a veces ahí.
        Assert.DoesNotContain("token-secreto", registro.ToString());
    }

    [Fact]
    public async Task La_comprobacion_de_un_proveedor_llega_a_FCC_y_su_token_no_queda_en_el_registro()
    {
        Assert.Equal(HttpStatusCode.OK, (await ProveedorAsync("GET", Proveedor + "?hub.mode=subscribe&hub.challenge=7&hub.verify_token=secreto")).StatusCode);

        Assert.Single(_encabezados);
        var registro = (await RegistroAsync()).ToString();
        Assert.DoesNotContain("prov-", registro);
        Assert.DoesNotContain("secreto", registro);
    }

    [Theory]
    [InlineData("POST", "/webhooks/proveedor", 404)]
    [InlineData("POST", "/webhooks/proveedor/otra-cosa", 404)]
    [InlineData("POST", "/webhooks/proveedor/prov-0123", 404)]
    [InlineData("POST", "/webhooks/proveedor/prov-0123456789abcdef0123456789abcdeg", 404)]
    [InlineData("POST", Proveedor + "/x", 404)]
    [InlineData("PUT", Proveedor, 405)]
    public async Task Lo_demas_bajo_proveedor_no_llega_a_FCC(string metodo, string ruta, int codigo)
    {
        Assert.Equal(codigo, (int)(await ProveedorAsync(metodo, ruta, [1])).StatusCode);
        Assert.Empty(_recibidas);
    }

    [Theory]
    [InlineData(UnMiB, false, 200)]
    [InlineData(UnMiB, true, 200)]
    [InlineData(UnMiB + 1, false, 413)]
    [InlineData(2 * UnMiB, true, 413)]
    public async Task El_cuerpo_de_un_proveedor_llega_hasta_1_MiB(int largo, bool porPartes, int codigo)
    {
        Assert.Equal(codigo, (int)(await ProveedorAsync("POST", Proveedor, new byte[largo], porPartes: porPartes)).StatusCode);
        if (codigo == 200) Assert.Equal(largo, Assert.Single(_recibidas));
        else Assert.Empty(_recibidas);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(413)]
    public async Task La_respuesta_de_FCC_vuelve_igual_al_proveedor(int codigo)
    {
        var r = await ProveedorAsync("POST", Proveedor, [1], "Estado-De-Prueba", codigo.ToString());
        Assert.Equal((codigo, "ok"), ((int)r.StatusCode, await r.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Con_FCC_caido_el_proveedor_recibe_503_para_que_reintente()
    {
        await ApagarFccAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ProveedorAsync("POST", Proveedor, [1])).StatusCode);
    }

    [Fact]
    public async Task Los_proveedores_usan_el_cupo_holgado_de_los_webhooks()
    {
        // Cupo general: 3 por minuto.
        for (var i = 0; i < 8; i++) Assert.Equal(HttpStatusCode.OK, (await ProveedorAsync("POST", Proveedor, [1])).StatusCode);
    }
}
