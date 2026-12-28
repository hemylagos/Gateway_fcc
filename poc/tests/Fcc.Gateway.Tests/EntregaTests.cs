using System.Net;
using System.Net.Sockets;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Entrega;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Fcc.Gateway.Tests;

/// <summary>Qué hace el worker según lo que responde FCC (AV-25). El reloj es simulado: las esperas no tardan.</summary>
public class EntregaTests
{
    private sealed class FccFalso(Func<HttpRequestMessage, int, Task<HttpStatusCode>> webhook) : HttpMessageHandler
    {
        public HttpStatusCode Salud = HttpStatusCode.OK;
        public int Envios;
        public List<(string Url, byte[] Cuerpo, Dictionary<string, string> Encabezados)> Recibidos { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (r.Method == HttpMethod.Get) return new(Salud);
            var n = ++Envios;
            Recibidos.Add((r.RequestUri!.ToString(), await r.Content!.ReadAsByteArrayAsync(ct),
                r.Headers.Concat(r.Content.Headers).ToDictionary(h => h.Key, h => string.Join(",", h.Value))));
            return new(await webhook(r, n).WaitAsync(ct));
        }
    }

    private sealed class Registro : ILogger<Entregador>
    {
        public List<(LogLevel Nivel, string Texto)> Lineas { get; } = [];
        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel l) => true;
        public void Log<T>(LogLevel l, EventId id, T s, Exception? ex, Func<T, Exception?, string> f) => Lineas.Add((l, f(s, ex) + ex));
    }

    private DateTimeOffset _ahora = DateTimeOffset.UnixEpoch.AddYears(56);
    private readonly List<int> _esperas = [];
    private readonly Registro _registro = new();
    private Freno _freno = null!;

    private static readonly MensajeCola Msj = new("id-1", "/webhooks/whatsapp", "application/json; charset=utf-8",
        new Dictionary<string, string> { ["X-Hub-Signature-256"] = "sha256=firma-secreta", ["X-Fcc-Tenant-Id"] = "t1", ["traceparent"] = "00-a-b-01" },
        Encoding.UTF8.GetBytes("{\"texto\":\"hola ñ 50499\"}"));

    private Entregador Crear(FccFalso fcc, int freno = 5, int tiempoMs = 200)
    {
        _freno = new Freno(freno, TimeSpan.FromSeconds(60), () => _ahora);
        return new(new HttpClient(fcc) { Timeout = Timeout.InfiniteTimeSpan }, new EntregaOptions { Destino = "http://fcc", TiempoMs = tiempoMs }, _freno, _registro,
            () => _ahora, (t, ct) => { ct.ThrowIfCancellationRequested(); _esperas.Add((int)t.TotalSeconds); _ahora += t; return Task.CompletedTask; });
    }

    private static Task<Resultado> Entregar(Entregador e) => e.EntregarAsync(Msj, default, default);
    private static Func<HttpRequestMessage, int, Task<HttpStatusCode>> Siempre(int codigo) => (_, _) => Task.FromResult((HttpStatusCode)codigo);

    [Fact]
    public async Task FCC_recibe_la_misma_ruta_cuerpo_y_encabezados()
    {
        var fcc = new FccFalso(Siempre(202));
        Assert.Equal(Desenlace.Entregado, (await Entregar(Crear(fcc))).Desenlace);

        var (url, cuerpo, enc) = Assert.Single(fcc.Recibidos);
        Assert.Equal("http://fcc/webhooks/whatsapp", url);
        Assert.Equal(Msj.Cuerpo, cuerpo);
        Assert.Equal(("application/json; charset=utf-8", "sha256=firma-secreta", "t1", "00-a-b-01"),
            (enc["Content-Type"], enc["X-Hub-Signature-256"], enc["X-Fcc-Tenant-Id"], enc["traceparent"]));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(413)]
    [InlineData(302)]
    public async Task Un_rechazo_va_a_fallidos_sin_repetir(int codigo)
    {
        var fcc = new FccFalso(Siempre(codigo));
        Assert.Equal(new Resultado(Desenlace.Fallido, "rechazado", codigo, 1), await Entregar(Crear(fcc)));
        Assert.Equal(1, fcc.Envios);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(504)]
    public async Task Un_5xx_con_FCC_sano_va_a_fallidos_tras_5_intentos(int codigo)
    {
        var fcc = new FccFalso(Siempre(codigo));
        Assert.Equal(new Resultado(Desenlace.Fallido, "no_procesado", codigo, 5), await Entregar(Crear(fcc)));
        Assert.Equal(5, fcc.Envios);
        Assert.Equal([1, 5, 15, 30], _esperas);
    }

    [Fact]
    public async Task Un_mensaje_que_siempre_tarda_con_FCC_sano_va_a_fallidos()
    {
        var fcc = new FccFalso((_, _) => new TaskCompletionSource<HttpStatusCode>().Task);
        Assert.Equal(new Resultado(Desenlace.Fallido, "no_procesado", 0, 5), await Entregar(Crear(fcc)));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(0)]
    public async Task Con_FCC_caido_repite_sin_limite_y_suelta_a_los_5_minutos(int codigo)
    {
        var fcc = new FccFalso((_, _) => codigo == 0
            ? throw new HttpRequestException(HttpRequestError.ConnectionError, "x", new SocketException()) : Task.FromResult((HttpStatusCode)codigo))
        { Salud = HttpStatusCode.ServiceUnavailable };
        var e = Crear(fcc);

        Assert.Equal(Desenlace.Soltar, (await Entregar(e)).Desenlace);
        Assert.Equal([1, 2, 5, 10, 30, 60, 60, 60, 60, 60], _esperas);
        Assert.False(e.FccDisponible);
        Assert.False(_freno.Detenida);
        Assert.Single(_registro.Lineas, l => l.Nivel == LogLevel.Warning);       // un aviso, no uno por intento
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Un_429_o_503_nunca_va_a_fallidos_aunque_health_este_bien(int codigo) =>
        Assert.Equal(Desenlace.Soltar, (await Entregar(Crear(new FccFalso(Siempre(codigo))))).Desenlace);

    [Fact]
    public async Task Si_FCC_vuelve_el_mensaje_se_entrega()
    {
        var fcc = new FccFalso((_, n) => Task.FromResult(n < 8 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        var e = Crear(fcc);
        Assert.Equal(Desenlace.Entregado, (await Entregar(e)).Desenlace);
        Assert.True(e.FccDisponible);
    }

    [Fact]
    public async Task Los_intentos_con_FCC_caido_no_cuentan_contra_el_mensaje()
    {
        FccFalso fcc = null!;
        fcc = new FccFalso((_, n) => { fcc.Salud = n <= 6 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK; return Task.FromResult(HttpStatusCode.InternalServerError); });
        Assert.Equal(new Resultado(Desenlace.Fallido, "no_procesado", 500, 11), await Entregar(Crear(fcc)));
    }

    [Fact]
    public async Task Cinco_fallidos_seguidos_detienen_la_entrega_y_se_prueba_uno_por_minuto()
    {
        var fcc = new FccFalso(Siempre(401));
        var e = Crear(fcc);
        for (var i = 0; i < 5; i++) await Entregar(e);
        Assert.True(_freno.Detenida);
        Assert.Single(_registro.Lineas, l => l.Nivel == LogLevel.Error);
        Assert.Empty(_esperas);

        await Entregar(e);                          // espera su turno
        Assert.Equal(60, _esperas.Sum());
        Assert.Equal(6, fcc.Envios);
        Assert.Single(_registro.Lineas, l => l.Nivel == LogLevel.Error);
    }

    [Fact]
    public async Task Un_mensaje_bueno_reanuda_la_entrega()
    {
        var fcc = new FccFalso((_, n) => Task.FromResult(n <= 5 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        var e = Crear(fcc);
        for (var i = 0; i < 6; i++) await Entregar(e);
        Assert.False(_freno.Detenida);
        _esperas.Clear();
        await Entregar(e);
        Assert.Empty(_esperas);
    }

    [Fact]
    public void Un_mensaje_bueno_en_medio_reinicia_la_cuenta_y_detenida_pasa_uno_a_la_vez()
    {
        var f = new Freno(3, TimeSpan.FromSeconds(60), () => _ahora);
        f.Fallido(); f.Fallido(); f.Aceptado(); f.Fallido();
        Assert.False(f.Fallido());
        Assert.True(f.Fallido());

        Assert.False(f.Pasar());
        _ahora += TimeSpan.FromSeconds(60);
        Assert.True(f.Pasar());
        Assert.False(f.Pasar());                    // otra cola, mientras se prueba
        f.SinVeredicto();                           // no dijo nada: otro turno al minuto
        Assert.False(f.Pasar());
        _ahora += TimeSpan.FromSeconds(60);
        Assert.True(f.Pasar());
    }

    [Fact]
    public async Task Al_detenerse_corta_la_espera_pero_deja_terminar_el_envio()
    {
        using var parar = new CancellationTokenSource();
        var lento = new FccFalso(async (_, _) => { parar.Cancel(); await Task.Delay(50); return HttpStatusCode.OK; });
        // Plazo amplio: en una máquina lenta, 200 ms no alcanzaban para los 50 del envío.
        Assert.Equal(Desenlace.Entregado, (await Crear(lento, tiempoMs: 10_000).EntregarAsync(Msj, parar.Token, default)).Desenlace);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Crear(new FccFalso(Siempre(503))).EntregarAsync(Msj, parar.Token, default));

        using var corte = new CancellationTokenSource(50);
        var nunca = new FccFalso((_, _) => new TaskCompletionSource<HttpStatusCode>().Task);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Crear(nunca).EntregarAsync(Msj, parar.Token, corte.Token));
    }

    [Fact]
    public async Task El_registro_no_lleva_cuerpo_ni_firma()
    {
        var e = Crear(new FccFalso((_, n) => n % 2 == 0 ? throw new HttpRequestException("hola ñ 50499 firma-secreta") : Task.FromResult(HttpStatusCode.Unauthorized)), freno: 1);
        for (var i = 0; i < 4; i++) await Entregar(e);
        Assert.NotEmpty(_registro.Lineas);
        Assert.DoesNotContain(_registro.Lineas, l => l.Texto.Contains("50499") || l.Texto.Contains("firma-secreta"));
    }

    [Fact]
    public void Solo_van_a_FCC_los_encabezados_del_gateway()
    {
        var p = new BasicProperties
        {
            MessageId = "m", ContentType = "application/json",
            Headers = new Dictionary<string, object?>
            {
                ["x-ruta"] = "/webhooks/meta"u8.ToArray(), ["X-Fcc-Tenant-Id"] = "t"u8.ToArray(), ["traceparent"] = "00"u8.ToArray(),
                ["x-llegada-ms"] = 5L, ["x-delivery-count"] = 3L, ["x-motivo"] = "rechazado"u8.ToArray(), ["Cookie"] = "c"u8.ToArray(),
            },
        };
        var m = Mensajes.Leer(p, [1])!;
        Assert.Equal(["X-Fcc-Tenant-Id", "traceparent"], m.Encabezados.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["X-Fcc-Tenant-Id", "traceparent", "x-llegada-ms", "x-ruta"], Mensajes.Copiar(p).Headers!.Keys.Order(StringComparer.Ordinal));

        p.Headers["x-ruta"] = "http://otro/x"u8.ToArray();
        Assert.Null(Mensajes.Leer(p, [1]));
        p.Headers.Remove("x-ruta");
        Assert.Null(Mensajes.Leer(p, [1]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("echo:8080")]
    [InlineData("ftp://echo")]
    [InlineData("http://echo/webhooks")]
    [InlineData("http://u:c@echo")]
    public void Un_destino_malo_no_arranca(string destino) =>
        Assert.Throws<InvalidOperationException>(() => new EntregaOptions { Destino = destino }.Validar());

    [Theory]
    [InlineData("delivery", "delivery")]
    [InlineData(" Reenvio", "reenvio")]
    [InlineData("", "ingress")]
    public void Roles(string valor, string esperado) => Assert.Equal(esperado,
        EdgeRole.Get(new ConfigurationBuilder().AddInMemoryCollection([new("Edge:Role", valor)]).Build()));
}
