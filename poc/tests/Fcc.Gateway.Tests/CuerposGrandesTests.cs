using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Fcc.Gateway.Tests;

/// <summary>El tope de los cuerpos grandes que se atienden a la vez (AV-38). Aquí solo cabe uno de 3 MiB.</summary>
public class CuerposGrandesTests : EscenarioEntrada
{
    private const int Chico = 64 * 1024;

    protected override Dictionary<string, string?> Configuracion => new() { ["Edge:LargeBodiesMiB"] = "3" };

    /// <summary>Un envío que anuncia 3 MiB, manda una parte y se queda ahí.</summary>
    private async Task<TcpClient> AMediasAsync(int enviados)
    {
        var uri = new Uri(_gateway.Urls.First());
        var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port);
        await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"POST /webhooks/whatsapp HTTP/1.1\r\nHost: x\r\nContent-Length: {TresMiB}\r\n\r\n"));
        await tcp.GetStream().WriteAsync(new byte[enviados]);
        return tcp;
    }

    private Task<HttpResponseMessage> GrandeHastaAsync(HttpStatusCode codigo) => HastaAsync(codigo, () => WebhookAsync(Mensaje("bien", TresMiB)));

    /// <summary>Repite hasta que da el código esperado: el tope se ocupa y se libera un momento después de lo que ve el cliente.</summary>
    private static async Task<HttpResponseMessage> HastaAsync(HttpStatusCode codigo, Func<Task<HttpResponseMessage>> enviar)
    {
        for (var i = 0; ; i++)
        {
            var r = await enviar();
            if (r.StatusCode == codigo || i == 50) return r;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Con_el_tope_lleno_el_grande_recibe_503_los_normales_pasan_y_al_liberarse_vuelve_a_entrar()
    {
        using (await AMediasAsync(2 * Chico))
        {
            var r = await GrandeHastaAsync(HttpStatusCode.ServiceUnavailable);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.Contains("\"error\":\"large_bodies_busy\"", await r.Content.ReadAsStringAsync());
            Assert.Equal("5", r.Headers.GetValues("Retry-After").Single());

            Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien"))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien", Chico))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await GrandeHastaAsync(HttpStatusCode.OK)).StatusCode);     // el cliente cortó
    }

    [Fact]
    public async Task Anunciar_un_cuerpo_grande_sin_mandarlo_no_ocupa_el_tope()
    {
        using var a = await AMediasAsync(Chico - 1);
        using var b = await AMediasAsync(10);
        await Task.Delay(300);

        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(Mensaje("bien", TresMiB))).StatusCode);
    }

    [Fact]
    public async Task Cada_llamada_devuelve_lo_que_aparto_tambien_si_se_rechaza()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await GrandeHastaAsync(HttpStatusCode.OK)).StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, 
                (await HastaAsync(HttpStatusCode.RequestEntityTooLarge, () => WebhookAsync(Mensaje("bien", TresMiB + 1), porPartes: true))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await HastaAsync(HttpStatusCode.Unauthorized, () =>
            {
                var firmaFalsa = new HttpRequestMessage(HttpMethod.Post, "/webhooks/whatsapp") { Content = new ByteArrayContent(new byte[TresMiB]) };
                firmaFalsa.Headers.Add("X-Hub-Signature-256", "sha256=00");
                return _http.SendAsync(firmaFalsa);
            })).StatusCode);
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(Chico - 1, true)]
    [InlineData(Chico, false)]
    [InlineData(Chico, true)]
    [InlineData(Chico + 1, false)]
    [InlineData(Chico + 1, true)]
    [InlineData(1_000_003, false)]
    [InlineData(1_000_003, true)]
    public async Task Los_bytes_llegan_identicos_alrededor_de_los_64_KiB(int largo, bool porPartes)
    {
        var cuerpo = new byte[largo];
        new Random(38).NextBytes(cuerpo);
        var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/proveedor/prov-" + new string('0', 32)) { Content = new ByteArrayContent(cuerpo) };
        req.Headers.TransferEncodingChunked = porPartes;

        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(req)).StatusCode);
        Assert.Equal(cuerpo, Assert.Single(_cuerpos));
    }
}
