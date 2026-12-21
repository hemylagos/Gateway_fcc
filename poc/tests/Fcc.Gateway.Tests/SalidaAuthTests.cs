using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Salida;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Fcc.Gateway.Tests;

/// <summary>oauth2_cc y hmac hacia el ERP (CAMBIOS-GATEWAY-8, 3.8). Usa el escenario de SalidaTests.</summary>
public partial class SalidaTests
{
    private sealed class RelojDePrueba : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    // ---------------------------------------------------------------- oauth2_cc

    [Fact]
    public async Task OAuth2_el_token_se_pide_una_vez_y_se_reutiliza()
    {
        await using var e = await Escenario.CrearAsync();

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x")).StatusCode);

        var pedido = Assert.Single(e.PedidosDeToken);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("cliente-fcc:" + ClientSecret)), pedido.Authorization);
        Assert.Equal("grant_type=client_credentials&scope=erp.read", pedido.Formulario);
        Assert.All(e.Recibidas, r => Assert.Equal("Bearer tok-1", r.Headers["Authorization"]));
        Assert.Equal(3, e.Recibidas.Count);
        // El ERP nunca ve el client_secret.
        Assert.DoesNotContain(e.Recibidas, r => r.Headers.Values.Any(v => v.Contains(ClientSecret)) || r.Body.Contains(ClientSecret));
    }

    [Fact]
    public async Task OAuth2_con_client_auth_post_el_secreto_va_en_el_formulario()
    {
        await using var e = await Escenario.CrearAsync();

        Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Get, "/salida/oauth-post/api/x")).StatusCode);

        var pedido = Assert.Single(e.PedidosDeToken);
        Assert.Equal("", pedido.Authorization);
        Assert.Equal($"grant_type=client_credentials&scope=erp.read&client_id=cliente-fcc&client_secret={ClientSecret}", pedido.Formulario);
    }

    [Fact]
    public async Task OAuth2_el_token_se_renueva_60_segundos_antes_de_vencer()
    {
        var reloj = new RelojDePrueba();
        await using var e = await Escenario.CrearAsync(servicios: (s, _) => s.AddSingleton<TimeProvider>(reloj));

        await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x");
        reloj.Ahora += TimeSpan.FromSeconds(3600 - 61);
        await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x");
        Assert.Single(e.PedidosDeToken);

        reloj.Ahora += TimeSpan.FromSeconds(2);   // a 59 s de vencer
        await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x");

        Assert.Equal(2, e.PedidosDeToken.Count);
        Assert.Equal(["Bearer tok-1", "Bearer tok-1", "Bearer tok-2"], e.Recibidas.Select(r => r.Headers["Authorization"]));
    }

    [Fact]
    public async Task OAuth2_muchas_llamadas_a_la_vez_piden_un_solo_token()
    {
        await using var e = await Escenario.CrearAsync();
        var original = e.ResponderToken;
        e.ResponderToken = async (ctx, n) =>
        {
            await Task.Delay(200);
            await original(ctx, n);
        };

        var respuestas = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x")));

        Assert.All(respuestas, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(e.PedidosDeToken);
    }

    [Fact]
    public async Task OAuth2_un_401_del_ERP_pide_un_token_nuevo_y_reintenta_una_vez_aunque_sea_POST()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) =>
        {
            ctx.Response.StatusCode = ctx.Request.Headers.Authorization == "Bearer tok-1" ? 401 : 200;
            return ctx.Response.WriteAsync("listo");
        };

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/con-oauth/api/pedidos", body: """{"a":1}""");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(2, e.PedidosDeToken.Count);
        Assert.Equal(["Bearer tok-1", "Bearer tok-2"], e.Recibidas.Select(x => x.Headers["Authorization"]));
        Assert.All(e.Recibidas, x => Assert.Equal("""{"a":1}""", x.Body));

        // El token nuevo queda guardado.
        await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x");
        Assert.Equal(2, e.PedidosDeToken.Count);
        Assert.Equal("Bearer tok-2", e.Recibidas.Last().Headers["Authorization"]);
    }

    [Fact]
    public async Task OAuth2_si_el_ERP_sigue_respondiendo_401_se_reintenta_una_sola_vez()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("no");
        };

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/con-oauth/api/pedidos", body: "{}");

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("401", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Equal(2, e.Recibidas.Count);
        Assert.Equal(2, e.PedidosDeToken.Count);
    }

    [Fact]
    public async Task Con_bearer_fijo_un_401_no_se_reintenta()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) =>
        {
            ctx.Response.StatusCode = 401;
            return Task.CompletedTask;
        };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/con-bearer/api/x");

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Single(e.Recibidas);
        Assert.Empty(e.PedidosDeToken);
    }

    [Theory]
    [InlineData("oauth-interna")]      // token_url https://127.0.0.1 en una conexión normal
    [InlineData("oauth-otro-host")]    // token_url con un host fuera de allowed_hosts
    public async Task OAuth2_una_token_url_no_permitida_da_403_sin_pedir_el_token(string conexion)
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, $"/salida/{conexion}/api/x");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("destination_blocked", Header(r, "X-Fcc-Error"));
        Assert.Empty(e.PedidosDeToken);
        Assert.Equal(0, e.ConexionesAlErp);
    }

    [Fact]
    public async Task OAuth2_la_token_url_pasa_por_la_revision_SSRF_al_conectar()
    {
        // Un nombre que resuelve a loopback, en una conexión normal: la revisión de antes no lo ve; la de SsrfGuard sí.
        var c = new OutboundConnection(A, "x", new Uri("https://erp.ejemplo.com"), "oauth2_cc", "X-Api-Key", ClientSecret,
            ["erp.ejemplo.com", "localhost"], 2000, new Dictionary<string, int>(), false,
            new OAuth2Settings(new Uri("https://localhost:9/oauth/token"), "cliente-fcc", null, false));
        using var clients = new SalidaClients();

        Assert.True(SalidaHandler.DestinoPermitido(c, c.OAuth2!.TokenUrl));
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            new OAuth2Tokens(TimeProvider.System).ObtenerAsync(c, clients.For(c), null, default));
        Assert.IsNotType<TokenUnavailableException>(ex);
        Assert.Contains(Cadena(ex), x => x is DestinationBlockedException);
    }

    private static IEnumerable<Exception> Cadena(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException) yield return ex;
    }

    [Fact]
    public async Task OAuth2_con_el_servidor_de_tokens_caido_da_502_token_unavailable()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/oauth-caido/api/x");

        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("token_unavailable", Header(r, "X-Fcc-Error"));
        Assert.False(r.Headers.Contains("X-Fcc-Upstream-Status"));
        Assert.Equal(0, e.ConexionesAlErp);
        TrafficEntry? entry = null;
        var hasta = DateTime.UtcNow.AddSeconds(5);
        while (!e.Log.Reader.TryRead(out entry) && DateTime.UtcNow < hasta) await Task.Delay(20);
        Assert.Equal("token_unavailable", entry?.Error);
    }

    [Theory]
    [InlineData(500, """{"access_token":"x"}""")]
    [InlineData(400, """{"error":"invalid_client"}""")]
    [InlineData(200, """{"token_type":"Bearer"}""")]
    [InlineData(200, """{"access_token":"x","token_type":"mac"}""")]
    [InlineData(200, """{"access_token":"con espacio"}""")]
    [InlineData(200, "no es json")]
    public async Task OAuth2_una_respuesta_mala_del_servidor_de_tokens_da_502_token_unavailable(int status, string cuerpo)
    {
        await using var e = await Escenario.CrearAsync();
        e.ResponderToken = (ctx, _) =>
        {
            ctx.Response.StatusCode = status;
            return ctx.Response.WriteAsync(cuerpo);
        };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x");

        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("token_unavailable", Header(r, "X-Fcc-Error"));
        Assert.Equal(0, e.ConexionesAlErp);
    }

    // ---------------------------------------------------------------- hmac

    [Fact]
    public async Task HMAC_el_ERP_recibe_la_firma_con_su_timestamp_y_coincide()
    {
        await using var e = await Escenario.CrearAsync();
        const string cuerpo = """{"pedido":"P-1","total":10.5}""";
        var antes = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // FCC no puede poner su propia firma ni su timestamp.
        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/con-hmac/api/pedidos", body: cuerpo, headers: h =>
        {
            h.Add("X-Signature", "sha256=falsa");
            h.Add("X-Timestamp", "1");
        });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var recibida = Assert.Single(e.Recibidas);
        var ts = long.Parse(recibida.Headers["X-Timestamp"], CultureInfo.InvariantCulture);
        Assert.InRange(ts, antes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var esperada = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ErpSecret),
            Encoding.UTF8.GetBytes(recibida.Headers["X-Timestamp"] + "." + cuerpo)));
        Assert.Equal(esperada, recibida.Headers["X-Signature"]);
        Assert.Equal(cuerpo, recibida.Body);
        Assert.False(recibida.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public void HMAC_la_firma_de_la_salida_la_acepta_la_entrada()
    {
        // Mismo formato que /hooks con timestampHeader: un ERP puede usar el mismo código para firmar y verificar.
        var cuerpo = Encoding.UTF8.GetBytes("""{"evento":"pago"}""");
        var ahora = DateTimeOffset.UtcNow;
        var (firma, ts) = SalidaHandler.FirmaHmac(ErpSecret, cuerpo, ahora);
        var conexion = new InboundConnection("conn_x", A, "hmac",
            new InboundSettings { Header = "X-Signature", Prefix = "sha256=", TimestampHeader = "X-Timestamp" },
            [ErpSecret], [], true);
        var data = new EdgeData(1, FrozenDictionary<Guid, TenantEdge>.Empty, FrozenDictionary<string, Guid>.Empty,
            new Dictionary<string, InboundConnection> { ["conn_x"] = conexion }.ToFrozenDictionary(),
            FrozenDictionary<string, ApiCredential>.Empty, FrozenDictionary<string, PlanLimit>.Empty);
        var headers = new HeaderDictionary { ["X-Signature"] = "sha256=" + firma, ["X-Timestamp"] = ts };

        Assert.Equal(0, InboundVerifiers.Connection("conn_x", cuerpo, headers, data, ahora).StatusCode);
    }

    // ---------------------------------------------------------------- validación al cargar

    private static readonly Dictionary<string, string> Secretos = new() { ["s"] = "secreto" };

    [Fact]
    public void Build_arma_oauth2_cc_y_hmac_desde_auth_settings()
    {
        var (o, eo) = SalidaExtensions.Build(A, "x", "https://erp.ejemplo.com", "oauth2_cc",
            """{"token_url":"https://login.ejemplo.com/oauth2/token","client_id":"fcc","scope":"api","client_auth":"post"}""",
            "s", ["erp.ejemplo.com", "login.ejemplo.com"], 5000, "{}", false, Secretos);
        Assert.Null(eo);
        Assert.Equal(new OAuth2Settings(new Uri("https://login.ejemplo.com/oauth2/token"), "fcc", "api", true), o!.OAuth2);
        Assert.Equal("secreto", o.Secret);

        var (h, eh) = SalidaExtensions.Build(A, "x", "https://erp.ejemplo.com", "hmac", "{}", "s", ["erp.ejemplo.com"], 5000, "{}", false, Secretos);
        Assert.Null(eh);
        Assert.Equal(new HmacSettings("X-Signature", "X-Timestamp", ""), h!.Hmac);
        Assert.Equal("X-Signature", h.AuthHeader);
    }

    [Theory]
    [InlineData("oauth2_cc", """{"client_id":"fcc"}""", "token_url")]
    [InlineData("oauth2_cc", """{"token_url":"ftp://login/token","client_id":"fcc"}""", "token_url")]
    [InlineData("oauth2_cc", """{"token_url":"https://login/token?x=1","client_id":"fcc"}""", "token_url")]
    [InlineData("oauth2_cc", """{"token_url":"https://u:p@login/token","client_id":"fcc"}""", "token_url")]
    [InlineData("oauth2_cc", """{"token_url":"https://login/token"}""", "client_id")]
    [InlineData("oauth2_cc", """{"token_url":"https://login/token","client_id":"fcc","client_auth":"jwt"}""", "client_auth")]
    [InlineData("hmac", """{"header":"X-Fcc-Firma"}""", "header")]
    [InlineData("hmac", """{"header":"Host"}""", "header")]
    [InlineData("hmac", """{"timestamp_header":"X-Signature"}""", "timestamp_header")]
    [InlineData("hmac", """{"prefix":"sha256= "}""", "prefix")]
    [InlineData("api_key", """{"header":"traceparent"}""", "header")]
    [InlineData("magia", "{}", "auth_strategy")]
    public void Build_excluye_una_configuracion_mala(string estrategia, string settings, string error)
    {
        var (c, e) = SalidaExtensions.Build(A, "x", "https://erp.ejemplo.com", estrategia, settings, "s", ["erp.ejemplo.com"], 5000, "{}", false, Secretos);
        Assert.Null(c);
        Assert.Contains(error, e);
    }

    [Fact]
    public void Build_oauth2_cc_sin_secreto_se_excluye()
    {
        var (c, e) = SalidaExtensions.Build(A, "x", "https://erp.ejemplo.com", "oauth2_cc",
            """{"token_url":"https://login/token","client_id":"fcc"}""", "no-existe", ["erp.ejemplo.com"], 5000, "{}", false, Secretos);
        Assert.Null(c);
        Assert.Contains("falta el secreto", e);
    }
}
