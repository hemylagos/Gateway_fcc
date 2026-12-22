using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Fcc.Gateway.Cola;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fcc.Gateway.Tests;

/// <summary>Con la cola activa, los webhooks de Meta se guardan antes de responder (AV-24, CAMBIOS-GATEWAY-12).</summary>
public class ColaEntradaTests : EscenarioEntrada
{
    private sealed class ColaFalsa : IColaEntrada
    {
        public ConcurrentQueue<MensajeEntrada> Mensajes { get; } = new();
        public bool Acepta { get; set; } = true;
        public bool Conectada => true;
        public long Publicados => Mensajes.Count;
        public long Rechazados => 0;
        public Task<bool> PublicarAsync(MensajeEntrada m)
        {
            if (Acepta) Mensajes.Enqueue(m);
            return Task.FromResult(Acepta);
        }
    }

    private readonly ColaFalsa _cola = new();
    protected override void Servicios(IServiceCollection servicios) => servicios.AddSingleton<IColaEntrada>(_cola);

    [Fact]
    public async Task Un_webhook_valido_se_guarda_identico_y_no_va_directo_a_FCC()
    {
        var cuerpo = Mensaje("bien", 500);
        var r = await WebhookAsync(cuerpo);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var m = Assert.Single(_cola.Mensajes);
        Assert.Equal(cuerpo, m.Cuerpo);
        Assert.Equal("/webhooks/whatsapp", m.Encabezados["x-ruta"]);
        Assert.StartsWith("sha256=", m.Encabezados["X-Hub-Signature-256"]);
        Assert.Equal(Bien.ToString(), m.Encabezados["X-Fcc-Tenant-Id"]);
        Assert.Equal("active", m.Encabezados["X-Fcc-Tenant-Status"]);
        var registro = await RegistroAsync();
        Assert.Contains(registro.TraceId, m.Encabezados["traceparent"]);
        Assert.Equal((200, null, (Guid?)Bien), (registro.Status, registro.Error, registro.TenantId));
        Assert.Empty(_recibidas);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Un_webhook_de_3_MiB_justos_se_guarda_completo(bool porPartes)
    {
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien", TresMiB), porPartes)).StatusCode);
        Assert.Equal(TresMiB, Assert.Single(_cola.Mensajes).Cuerpo.Length);
    }

    [Fact]
    public async Task Si_la_cola_no_confirma_Meta_recibe_503_y_nunca_200()
    {
        _cola.Acepta = false;
        var r = await WebhookAsync(Mensaje("bien"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Contains("\"error\":\"queue_unavailable\"", await r.Content.ReadAsStringAsync());
        var registro = await RegistroAsync();
        Assert.Equal((503, "queue_unavailable"), (registro.Status, registro.Error));
        Assert.Empty(_recibidas);
    }

    [Fact]
    public async Task Una_firma_mala_o_un_canal_huerfano_no_entran_a_la_cola()
    {
        var mala = new HttpRequestMessage(HttpMethod.Post, "/webhooks/whatsapp") { Content = new ByteArrayContent(Mensaje("bien")) };
        mala.Headers.Add("X-Hub-Signature-256", "sha256=" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(mala)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("de-nadie"))).StatusCode);   // huérfano: igual que sin cola
        Assert.Empty(_cola.Mensajes);
    }

    [Fact]
    public async Task Las_demas_rutas_no_pasan_por_la_cola()
    {
        _cola.Acepta = false;
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/x")).StatusCode);
        Assert.Single(_recibidas);
        var hook = await _http.PostAsync("/hooks/x", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.NotFound, hook.StatusCode);       // unknown_connection, como siempre
    }
}

public class RepartoTests
{
    private static string Wa(string valor) => Reparto.Llave(Encoding.UTF8.GetBytes(
        """{"object":"whatsapp_business_account","entry":[{"id":"waba","changes":[{"value":{"metadata":{"phone_number_id":"110"},""" + valor + "}}]}]}"));

    private static string Msn(string de, string para) => Reparto.Llave(Encoding.UTF8.GetBytes(
        $$$"""{"object":"page","entry":[{"id":"pagina","messaging":[{"sender":{"id":"{{{de}}}"},"recipient":{"id":"{{{para}}}"}}]}]}"""));

    [Fact]
    public void El_mensaje_y_los_estados_de_un_cliente_van_juntos()
    {
        Assert.Equal("110|50499", Wa("\"messages\":[{\"from\":\"50499\"}]"));
        Assert.Equal("110|50499", Wa("\"statuses\":[{\"recipient_id\":\"50499\"}]"));
        Assert.Equal("110|50488", Wa("\"messages\":[{\"from\":\"50488\"},{\"from\":\"50499\"}]"));   // varios: el primero
        Assert.Equal("pagina|cliente", Msn("cliente", "pagina"));
        Assert.Equal("pagina|cliente", Msn("pagina", "cliente"));                                    // eco del negocio
    }

    [Theory]
    [InlineData("\"errors\":[]", "110")]
    [InlineData("\"messages\":[5,{\"from\":null},{}]", "110")]
    [InlineData("\"messages\":{}", "110")]
    public void Sin_cliente_se_usa_el_numero_del_negocio(string valor, string esperado) => Assert.Equal(esperado, Wa(valor));

    [Theory]
    [InlineData("{}", "")]
    [InlineData("[]", "")]
    [InlineData("""{"entry":[{"id":"waba","changes":[{"value":{}}]}]}""", "waba")]
    [InlineData("""{"entry":[5]}""", "")]
    public void Una_forma_rara_no_falla(string cuerpo, string esperado) =>
        Assert.Equal(esperado, Reparto.Llave(Encoding.UTF8.GetBytes(cuerpo)));

    [Fact]
    public void El_reparto_es_estable_entre_procesos_y_usa_todas_las_colas()
    {
        // Valores fijos: con string.GetHashCode cambiarían en cada proceso.
        Assert.Equal(new[] { 6, 4, 6 }, new[] { "110|50499", "110|50488", "110" }.Select(k => Reparto.Cola(k, 8)));

        var porCola = Enumerable.Range(0, 8000).GroupBy(i => Reparto.Cola($"110|{50400000000 + i}", 8)).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(8, porCola.Count);
        Assert.All(porCola.Values, n => Assert.InRange(n, 800, 1200));
    }
}

public class ColaRabbitTests
{
    private static IServiceCollection Con(params (string, string)[] valores) => new ServiceCollection().AddColaEntrada(
        new ConfigurationBuilder().AddInMemoryCollection(valores.ToDictionary(v => "Cola:" + v.Item1, v => (string?)v.Item2)).Build());

    [Fact]
    public void Apagada_por_defecto_no_registra_nada()
    {
        Assert.Empty(Con());
        Assert.Empty(Con(("Activa", "false"), ("Clave", "x")));
        Assert.Contains(Con(("Activa", "true"), ("Clave", "x")), s => s.ServiceType == typeof(IColaEntrada));
    }

    [Theory]
    [InlineData("Clave", "")]
    [InlineData("Colas", "0")]
    [InlineData("ConfirmacionMs", "5")]
    [InlineData("Canales", "0")]
    public void Encendida_con_un_valor_malo_no_arranca(string nombre, string valor)
    {
        var valores = new Dictionary<string, string> { ["Activa"] = "true", ["Clave"] = "x", [nombre] = valor };
        Assert.Throws<InvalidOperationException>(() => Con(valores.Select(v => (v.Key, v.Value)).ToArray()));
    }

    [Fact]
    public async Task Sin_RabbitMQ_arranca_y_rechaza_enseguida()
    {
        using var cola = new ColaRabbit(new ColaOptions { Activa = true, Host = "127.0.0.1", Puerto = 1, Clave = "x" }, NullLogger<ColaRabbit>.Instance);
        await cola.StartAsync(default);
        var reloj = System.Diagnostics.Stopwatch.StartNew();

        Assert.False(await cola.PublicarAsync(new MensajeEntrada(Guid.NewGuid(), [1], null, new Dictionary<string, string>(), "x", DateTimeOffset.UtcNow)));

        Assert.True(reloj.Elapsed < TimeSpan.FromSeconds(1), $"tardó {reloj.Elapsed}");
        Assert.Equal((false, 0L, 1L), (cola.Conectada, cola.Publicados, cola.Rechazados));
        await cola.StopAsync(default);
    }
}
