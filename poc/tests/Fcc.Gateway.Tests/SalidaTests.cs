using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Net;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Pipeline;
using Fcc.Gateway.Salida;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace Fcc.Gateway.Tests;

/// <summary>Salida hacia el ERP (CAMBIOS-GATEWAY-6): FCC → gateway-out → ERP falso en memoria.</summary>
public partial class SalidaTests
{
    private const string ServiceKey = "clave-de-servicio-de-prueba";
    private const string ErpSecret = "secreto-del-erp-de-prueba";
    private const string ClientSecret = "secreto-del-cliente-oauth";
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Suspendido = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---------------------------------------------------------------- contrato y encabezados

    [Fact]
    public async Task GET_correcto_llega_con_la_credencial_y_sin_encabezados_de_FCC()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => ctx.Response.WriteAsync("""{"cliente":"Ana"}""");
        var fccTrace = "0af7651916cd43dd8448eb211c80319c";

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/farmacia/clientes?documento=0801199012345", h =>
        {
            h.Add("Authorization", "Bearer token-de-fcc");
            h.Add("Cookie", "sesion=1");
            h.Add("X-Fcc-Otro", "interno");
            h.Add("traceparent", $"00-{fccTrace}-b7ad6b7169203331-01");
        });

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("""{"cliente":"Ana"}""", await r.Content.ReadAsStringAsync());
        Assert.Equal("200", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Null(Header(r, "X-Fcc-Error"));

        var erp = Assert.Single(e.Recibidas);
        Assert.Equal("/api/farmacia/clientes", erp.Path);
        Assert.Equal("?documento=0801199012345", erp.Query);
        Assert.Equal(ErpSecret, erp.Headers.GetValueOrDefault("X-Api-Key"));
        Assert.DoesNotContain(erp.Headers.Keys, k => k.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase));
        Assert.False(erp.Headers.ContainsKey("Authorization"));
        Assert.False(erp.Headers.ContainsKey("Cookie"));
        // Traza propia hacia el ERP: no recibe la de FCC.
        Assert.StartsWith("00-", erp.Headers["traceparent"]);
        Assert.DoesNotContain(fccTrace, erp.Headers["traceparent"]);
    }

    [Fact]
    public async Task Un_404_del_ERP_llega_con_X_Fcc_Upstream_Status_y_sin_X_Fcc_Error()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = 404; return ctx.Response.WriteAsync("""{"error":"no existe"}"""); };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/farmacia/clientes?documento=1");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("404", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Null(Header(r, "X-Fcc-Error"));
        Assert.Equal("""{"error":"no existe"}""", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Una_conexion_que_no_existe_da_404_con_X_Fcc_Error_y_sin_X_Fcc_Upstream_Status()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/no-existe/api/clientes");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("unknown_connection", Header(r, "X-Fcc-Error"));
        Assert.Null(Header(r, "X-Fcc-Upstream-Status"));
        Assert.Contains("\"error\":\"unknown_connection\"", await r.Content.ReadAsStringAsync());
        Assert.Empty(e.Recibidas);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("llave-api-del-negocio")]      // la API key de un negocio no es una clave de servicio
    [InlineData("clave-inventada")]
    public async Task Sin_clave_de_servicio_valida_da_401(string? clave)
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes", serviceKey: clave);

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("invalid_service_key", Header(r, "X-Fcc-Error"));
        Assert.Empty(e.Recibidas);
    }

    [Fact]
    public async Task Un_negocio_desconocido_da_404_unknown_tenant()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes", tenant: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("unknown_tenant", Header(r, "X-Fcc-Error"));
    }

    [Fact]
    public async Task A_un_negocio_suspendido_no_se_le_llama_al_ERP()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes", tenant: Suspendido);

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("tenant_suspended", Header(r, "X-Fcc-Error"));
        Assert.Empty(e.Recibidas);
    }

    [Fact]
    public async Task La_ruta_llega_al_ERP_con_su_codificacion()
    {
        await using var e = await Escenario.CrearAsync();

        await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/a%2Fb/con%20espacio?q=a%26b");

        var erp = Assert.Single(e.Recibidas);
        Assert.Equal("/api/a%2Fb/con%20espacio?q=a%26b", erp.RawTarget);
    }

    // ---------------------------------------------------------------- ruta

    private static HttpRequest Pedido(string rawTarget)
    {
        var ctx = new DefaultHttpContext();
        ctx.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
        ctx.Request.RouteValues["conexion"] = "erp";
        return ctx.Request;
    }

    [Theory]
    [InlineData("/salida/erp/api/clientes?documento=1", "/api/clientes")]
    [InlineData("/salida/erp/api/a%2Fb/con%20espacio", "/api/a%2Fb/con%20espacio")]   // un / dentro de un valor sigue codificado
    [InlineData("/salida/erp/api/%252e%252e%252fadmin", "/api/%252e%252e%252fadmin")]   // se decodifica una sola vez
    [InlineData("/salida/erp/api/50%25", "/api/50%25")]
    [InlineData("/SALIDA/erp/api/x", "/api/x")]                                        // el ruteo no distingue mayúsculas
    [InlineData("/salida/erp", "/")]                                                    // sin ruta: la raíz de base_url
    [InlineData("/salida/erp/", "/")]
    [InlineData("/salida/erp/odata/Clientes('0801')", "/odata/Clientes('0801')")]      // ( ) ' no se codifican
    [InlineData("/salida/erp/api/v1;x=1/a:b@c+d,e", "/api/v1;x=1/a:b@c+d,e")]          // ; = : @ + , tampoco
    [InlineData("/salida/erp/api/%C3%B1and%C3%BA", "/api/%C3%B1and%C3%BA")]            // UTF-8 sigue codificado
    [InlineData("/salida/erp/api/a?b", "/api/a")]
    public void La_ruta_se_decodifica_una_sola_vez(string raw, string esperado) =>
        Assert.Equal(esperado, SalidaHandler.RutaSegura(Pedido(raw)));

    [Theory]
    [InlineData("/salida/erp/api/..%2Fadmin")]
    [InlineData("/salida/erp/api/%2E%2E%2Fadmin")]
    [InlineData("/salida/erp/api/x/..%2F..%2Fadmin")]
    [InlineData("/salida/erp/api/..%5Cadmin")]       // en IIS, \ es /
    [InlineData("/salida/erp/api/..%5cadmin")]
    [InlineData("/salida/erp/api/..\\admin")]
    [InlineData("/salida/erp/api/%2e/admin")]
    [InlineData("/salida/erp/api/..;/admin")]
    [InlineData("/salida/erp/api/..%3B/admin")]
    [InlineData("/salida/erp/api/.;x=1/admin")]
    [InlineData("/salida/erp/api/a%00b")]
    [InlineData("/salida/otra/api/x")]               // RawTarget no coincide con la conexión ruteada
    [InlineData("http://erp/salida/erp/api/x")]      // forma absoluta
    public void Una_ruta_que_sube_de_carpeta_se_rechaza(string raw) =>
        Assert.Null(SalidaHandler.RutaSegura(Pedido(raw)));

    [Fact]
    public void La_ruta_no_puede_salirse_de_la_ruta_base()
    {
        var c = new OutboundConnection(A, "erp", new Uri("http://erp/api/farmacia"), "none", "X-Api-Key", null,
            ["erp"], 5000, new Dictionary<string, int>(), true);
        Assert.Equal("http://erp/api/farmacia/clientes", SalidaHandler.BuildTarget(c, Pedido("/salida/erp/clientes"))?.AbsoluteUri);
        Assert.Null(SalidaHandler.BuildTarget(c, Pedido("/salida/erp/..%2Fadmin")));
    }

    // ---------------------------------------------------------------- SSRF

    [Theory]
    [InlineData("interna")]        // https://127.0.0.1 en una conexión normal
    [InlineData("privada")]        // 10.0.0.1
    [InlineData("metadatos")]      // 169.254.169.254, bloqueado aun en un sistema de prueba
    [InlineData("otro-host")]      // host fuera de allowed_hosts
    [InlineData("sin-https")]      // HTTP en una conexión que no es de prueba
    [InlineData("por-dns")]        // localhost: el nombre resuelve a loopback
    public async Task Un_destino_no_permitido_da_403_y_no_abre_ninguna_conexion(string conexion)
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Get, $"/salida/{conexion}/latest/meta-data");

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("destination_blocked", Header(r, "X-Fcc-Error"));
        Assert.Equal(0, e.ConexionesAlErp);
    }

    [Fact]
    public async Task Una_redireccion_del_ERP_no_se_sigue_y_llega_tal_cual_a_FCC()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.Redirect("http://169.254.169.254/latest/meta-data"); return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("302", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Equal("http://169.254.169.254/latest/meta-data", r.Headers.Location?.OriginalString);
        Assert.Single(e.Recibidas);
    }

    [Fact]
    public async Task El_ERP_no_puede_mandarle_a_FCC_encabezados_X_Fcc_ni_cookies()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) =>
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.Headers["X-Fcc-Error"] = "unknown_connection";
            ctx.Response.Headers["Set-Cookie"] = "erp=1";
            return Task.CompletedTask;
        };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal("404", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Null(Header(r, "X-Fcc-Error"));
        Assert.Null(Header(r, "Set-Cookie"));
    }

    [Theory]
    [InlineData("127.0.0.1", false, true)]
    [InlineData("127.0.0.1", true, false)]
    [InlineData("10.1.2.3", false, true)]
    [InlineData("172.20.0.5", true, false)]       // red de Docker, en un sistema de prueba
    [InlineData("192.168.65.254", true, false)]   // host.docker.internal en Docker Desktop
    [InlineData("169.254.169.254", true, true)]   // metadatos de AWS: nunca
    [InlineData("169.254.1.1", true, true)]
    [InlineData("0.0.0.0", true, true)]
    [InlineData("100.64.0.1", false, true)]
    [InlineData("::1", false, true)]
    [InlineData("::ffff:127.0.0.1", false, true)]
    [InlineData("fd00:ec2::254", true, true)]     // metadatos de AWS por IPv6: nunca
    [InlineData("fc00::1", false, true)]
    [InlineData("fe80::1", true, true)]
    [InlineData("64:ff9b::a00:1", false, true)]   // NAT64 de 10.0.0.1
    [InlineData("8.8.8.8", false, false)]
    [InlineData("2001:4860:4860::8888", false, false)]
    public void Reglas_de_direcciones(string ip, bool sistemaPrueba, bool bloqueada) =>
        Assert.Equal(bloqueada, SsrfGuard.IsBlocked(IPAddress.Parse(ip), sistemaPrueba));

    // ---------------------------------------------------------------- tiempos y reintentos

    [Fact]
    public async Task Si_el_ERP_tarda_mas_que_timeout_ms_da_504()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = async (ctx, _) => await Task.Delay(3000, ctx.RequestAborted);

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/lento/api/clientes");

        Assert.Equal(HttpStatusCode.GatewayTimeout, r.StatusCode);
        Assert.Equal("upstream_timeout", Header(r, "X-Fcc-Error"));
    }

    [Fact]
    public async Task El_tiempo_del_contrato_manda_sobre_el_de_la_conexion()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = async (ctx, _) => await Task.Delay(3000, ctx.RequestAborted);

        // La conexión erp tiene 5 s; su contrato productos, 300 ms.
        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/productos", contrato: "productos");

        Assert.Equal(HttpStatusCode.GatewayTimeout, r.StatusCode);
    }

    [Fact]
    public async Task GET_con_dos_503_y_luego_200_se_reintenta_y_da_200()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, n) => { ctx.Response.StatusCode = n < 2 ? 503 : 200; return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(3, e.Recibidas.Count);
    }

    [Fact]
    public async Task GET_hace_como_maximo_dos_reintentos()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = 503; return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("503", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Equal(3, e.Recibidas.Count);
    }

    [Fact]
    public async Task POST_sin_Idempotency_Key_no_se_reintenta_nunca()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, n) => { ctx.Response.StatusCode = n == 0 ? 503 : 200; return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos", body: """{"total":10}""");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("503", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Single(e.Recibidas);
    }

    [Fact]
    public async Task POST_con_Idempotency_Key_se_reintenta_con_la_misma_clave_y_el_mismo_cuerpo()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, n) => { ctx.Response.StatusCode = n == 0 ? 503 : 200; return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/idem/api/pedidos", body: """{"total":10}""",
            headers: h => h.Add("Idempotency-Key", "pedido-123"));

        // La conexión "idem" tiene reconoce_idempotencia.
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(2, e.Recibidas.Count);
        Assert.All(e.Recibidas, x => Assert.Equal("pedido-123", x.Headers["Idempotency-Key"]));
        Assert.All(e.Recibidas, x => Assert.Equal("""{"total":10}""", x.Body));
    }

    // ---------------------------------------------------------------- no repetir un pedido (CAMBIOS-GATEWAY-13)

    [Theory]
    [InlineData("lento", "POST", true, 1)]
    [InlineData("lento", "PUT", true, 1)]
    [InlineData("lento", "PATCH", true, 1)]
    [InlineData("lento", "DELETE", true, 1)]
    [InlineData("lento-idem", "POST", true, 3)]
    [InlineData("lento-idem", "DELETE", true, 3)]
    [InlineData("lento-idem", "POST", false, 1)]     // sin la clave, el sistema no puede reconocer el repetido
    [InlineData("lento", "GET", false, 3)]
    public async Task Si_el_sistema_tarda_solo_se_repite_lo_que_reconoce(string conexion, string metodo, bool conClave, int llegan)
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = async (ctx, _) => await Task.Delay(3000, ctx.RequestAborted);

        var r = await e.LlamarAsync(new HttpMethod(metodo), $"/salida/{conexion}/api/pedidos",
            h => { if (conClave) h.Add("Idempotency-Key", "pedido-123"); });

        Assert.Equal("upstream_timeout", Header(r, "X-Fcc-Error"));
        Assert.Equal(llegan, e.Recibidas.Count);
        if (conClave) Assert.All(e.Recibidas, x => Assert.Equal("pedido-123", x.Headers["Idempotency-Key"]));
    }

    [Theory]
    [InlineData("erp", "POST", "{}", 1)]
    [InlineData("erp", "POST", null, 1)]
    [InlineData("erp", "DELETE", null, 1)]            // sin cuerpo, .NET lo mandaba 4 veces por su cuenta
    [InlineData("idem", "DELETE", null, 3)]
    public async Task Si_el_sistema_corta_sin_responder_solo_se_repite_lo_que_reconoce(string conexion, string metodo, string? cuerpo, int llegan)
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Abort(); return Task.CompletedTask; };

        var r = await e.LlamarAsync(new HttpMethod(metodo), $"/salida/{conexion}/api/pedidos/1",
            h => h.Add("Idempotency-Key", "pedido-123"), body: cuerpo);

        Assert.Equal("upstream_unreachable", Header(r, "X-Fcc-Error"));
        Assert.Equal(llegan, e.Recibidas.Count);
    }

    [Theory]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task Un_50x_con_clave_no_se_repite_si_el_sistema_no_la_reconoce(int codigo)
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = codigo; return Task.CompletedTask; };

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos", h => h.Add("Idempotency-Key", "pedido-123"), body: "{}");

        Assert.Equal(codigo, (int)r.StatusCode);
        Assert.Equal("pedido-123", Assert.Single(e.Recibidas).Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task Un_POST_que_no_pudo_abrir_la_conexion_se_reintenta()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/sin-tls/api/pedidos", body: "{}");

        Assert.Equal("upstream_unreachable", Header(r, "X-Fcc-Error"));
        Assert.Equal(3, e.ConexionesAlErp);
        Assert.Empty(e.Recibidas);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, true)]
    [InlineData(HttpRequestError.ConnectionError, true)]
    [InlineData(HttpRequestError.SecureConnectionError, true)]
    [InlineData(HttpRequestError.ResponseEnded, false)]
    [InlineData(HttpRequestError.InvalidResponse, false)]
    [InlineData(HttpRequestError.Unknown, false)]
    public void Solo_un_fallo_al_conectar_asegura_que_no_llego_nada(HttpRequestError error, bool esperado) =>
        Assert.Equal(esperado, SalidaHandler.SinConexion(new HttpRequestException(error)));

    [Fact]
    public async Task Un_puerto_cerrado_cuenta_como_fallo_al_conectar()
    {
        using var cliente = SsrfGuard.CreateClient(sistemaPrueba: true);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => cliente.PostAsync("http://127.0.0.1:9/", new StringContent("{}")));
        Assert.True(SalidaHandler.SinConexion(ex));
    }

    [Fact]
    public async Task Sin_ERP_escuchando_da_502_upstream_unreachable()
    {
        await using var e = await Escenario.CrearAsync();

        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/apagado/api/clientes");

        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("upstream_unreachable", Header(r, "X-Fcc-Error"));
    }

    // ---------------------------------------------------------------- circuit breaker y límite por negocio

    [Fact]
    public async Task Con_5_fallas_seguidas_la_sexta_llamada_da_503_circuit_open_sin_llamar_al_ERP()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = 503; return Task.CompletedTask; };

        for (var i = 0; i < 5; i++)
            Assert.Equal("503", Header(await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos"), "X-Fcc-Upstream-Status"));
        var r = await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("circuit_open", Header(r, "X-Fcc-Error"));
        Assert.Equal(5, e.Recibidas.Count);
    }

    [Fact]
    public async Task Un_GET_con_sus_reintentos_cuenta_como_una_sola_falla()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = 503; return Task.CompletedTask; };

        for (var i = 0; i < 4; i++) await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");
        var quinta = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal("503", Header(quinta, "X-Fcc-Upstream-Status"));   // la quinta todavía llega al ERP
        Assert.Equal(15, e.Recibidas.Count);
    }

    [Fact]
    public async Task Las_respuestas_4xx_del_ERP_no_abren_el_circuito()
    {
        await using var e = await Escenario.CrearAsync();
        e.Responder = (ctx, _) => { ctx.Response.StatusCode = 404; return Task.CompletedTask; };

        for (var i = 0; i < 6; i++) await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");

        Assert.Equal(6, e.Recibidas.Count);
    }

    [Fact]
    public async Task Pasado_el_tiempo_el_circuito_deja_pasar_una_prueba_y_si_sale_bien_se_cierra()
    {
        await using var e = await Escenario.CrearAsync(c => c["Salida:CircuitBreakSeconds"] = "1");
        e.Responder = (ctx, n) => { ctx.Response.StatusCode = n < 5 ? 503 : 200; return Task.CompletedTask; };

        for (var i = 0; i < 5; i++) await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos");
        Assert.Equal("circuit_open", Header(await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos"), "X-Fcc-Error"));

        await Task.Delay(1200);
        Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Post, "/salida/erp/api/pedidos")).StatusCode);
    }

    [Fact]
    public async Task Con_el_limite_por_negocio_lleno_da_429_too_many_outbound()
    {
        await using var e = await Escenario.CrearAsync(c => c["Salida:MaxConcurrentPerTenant"] = "1");
        var soltar = new TaskCompletionSource();
        e.Responder = async (_, _) => await soltar.Task;

        var primera = e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");
        var hasta = DateTime.UtcNow.AddSeconds(5);
        while (e.Recibidas.IsEmpty && DateTime.UtcNow < hasta) await Task.Delay(20);
        var segunda = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes");
        soltar.SetResult();

        Assert.Equal((HttpStatusCode)429, segunda.StatusCode);
        Assert.Equal("too_many_outbound", Header(segunda, "X-Fcc-Error"));
        Assert.Equal(HttpStatusCode.OK, (await primera).StatusCode);
    }

    // ---------------------------------------------------------------- cuerpo, credenciales y registro

    [Theory]
    [InlineData(true)]
    [InlineData(false)]                 // sin Content-Length: se corta al pasar el límite
    public async Task Una_respuesta_de_mas_de_1_MB_da_502_upstream_too_large(bool conLargo)
    {
        await using var e = await Escenario.CrearAsync();
        var grande = new byte[1024 * 1024 + 1];
        e.Responder = async (ctx, _) =>
        {
            if (conLargo) ctx.Response.ContentLength = grande.Length;
            await ctx.Response.Body.WriteAsync(grande);
        };

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/catalogo");

        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("upstream_too_large", Header(r, "X-Fcc-Error"));
        Assert.Null(Header(r, "X-Fcc-Upstream-Status"));
    }

    [Theory]
    [InlineData("con-bearer", "Bearer token-del-erp")]
    [InlineData("con-basic", "Basic dXN1YXJpbzpjbGF2ZQ==")]   // usuario:clave
    public async Task Bearer_y_basic_ponen_Authorization(string conexion, string esperado)
    {
        await using var e = await Escenario.CrearAsync();

        await e.LlamarAsync(HttpMethod.Get, $"/salida/{conexion}/api/clientes");

        Assert.Equal(esperado, Assert.Single(e.Recibidas).Headers["Authorization"]);
    }

    [Fact]
    public async Task El_registro_guarda_direction_out_y_la_ruta_sin_la_consulta()
    {
        await using var e = await Escenario.CrearAsync();

        await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/farmacia/clientes?documento=0801199012345");

        TrafficEntry? entry = null;
        var hasta = DateTime.UtcNow.AddSeconds(5);
        while (!e.Log.Reader.TryRead(out entry) && DateTime.UtcNow < hasta) await Task.Delay(20);
        Assert.NotNull(entry);
        Assert.Equal("out", entry.Direction);
        Assert.Equal("/salida/erp", entry.Path);   // ni la ruta ni la consulta: ahí puede ir el documento
        Assert.Equal("clientes", entry.Contrato);
        Assert.Equal(A, entry.TenantId);
        Assert.Equal("fcc-prueba", entry.CredentialId);
        Assert.Equal("erp", entry.RouteId);
        Assert.Equal(200, entry.Status);
    }

    [Theory]
    [InlineData("basic", "sin-dos-puntos", "http://erp", "usuario:clave")]
    [InlineData("api_key", null, "http://erp", "falta el secreto")]
    [InlineData("none", null, "http://erp?x=1", "consulta")]
    [InlineData("none", null, "ftp://erp", "http(s)")]
    public void Una_conexion_mal_configurada_se_excluye(string estrategia, string? secretRef, string url, string error)
    {
        var secrets = new Dictionary<string, string> { ["sin-dos-puntos"] = "solo-usuario" };
        var (c, e) = SalidaExtensions.Build(A, "x", url, estrategia, "{}", secretRef, ["erp"], 5000, "{}", true, secrets);
        Assert.Null(c);
        Assert.Contains(error, e);
    }

    // ---------------------------------------------------------------- escenario

    private static string? Header(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) || r.Content.Headers.TryGetValues(name, out v) ? string.Join(",", v) : null;

    [Fact]
    public async Task Con_OpenTelemetry_la_traza_de_salida_lleva_los_atributos_fcc_y_nunca_la_consulta()
    {
        var spans = new ConcurrentQueue<Activity>();
        await using var e = await Escenario.CrearAsync(
            c => c[Trazas.VariableEndpoint] = "http://127.0.0.1:9",   // nadie escucha: la exportación falla en silencio
            (s, cfg) => s.AddTrazas(cfg, "egress", "prueba", t => t.AddProcessor(new CapturaDeSpans(spans))));
        const string fcc = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/clientes/0801199012345?documento=0801199012345&token=abc",
            h => h.Add("traceparent", fcc));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        // El span del servidor se cierra después de responder.
        // Solo los de esta traza: el listener es de todo el proceso y otras pruebas corren en paralelo.
        var limite = DateTime.UtcNow.AddSeconds(5);
        List<Activity> nuestros() => spans.Where(s => s.TraceId.ToString() == "0123456789abcdef0123456789abcdef").ToList();
        while (!nuestros().Any(s => s.Kind == ActivityKind.Server) && DateTime.UtcNow < limite) await Task.Delay(50);
        var propios = nuestros();
        var servidor = Assert.Single(propios, s => s.Kind == ActivityKind.Server);
        Assert.Equal("0123456789abcdef0123456789abcdef", servidor.TraceId.ToString());   // la salida continúa la traza de FCC
        Assert.Equal(A.ToString(), servidor.GetTagItem("fcc.tenant_id"));
        Assert.Equal("erp", servidor.GetTagItem("fcc.route_id"));
        Assert.Equal("out", servidor.GetTagItem("fcc.direction"));

        var cliente = Assert.Single(propios, s => s.Kind == ActivityKind.Client);
        Assert.Equal(servidor.TraceId, cliente.TraceId);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+$", (string?)cliente.GetTagItem("url.full"));   // solo el host del ERP
        Assert.Equal("/salida/erp", servidor.GetTagItem("url.path"));

        foreach (var span in propios)
        {
            Assert.DoesNotContain("?", span.DisplayName);
            foreach (var (clave, valor) in span.TagObjects)
            {
                var texto = valor?.ToString() ?? "";
                // Tampoco la ruta: el documento va en /api/clientes/0801199012345 (como en el registro, AV-09).
                Assert.False(texto.Contains('?') || texto.Contains("documento") || texto.Contains("abc")
                    || texto.Contains("0801199012345") || texto.Contains("/api/clientes"), $"{clave} = {texto}");
                Assert.False(clave.StartsWith("http.request.header.") || clave == "url.query", clave);
            }
        }

        // El ERP recibe una traza nueva, aunque OpenTelemetry esté activo.
        var erp = Assert.Single(e.Recibidas);
        Assert.DoesNotContain("0123456789abcdef0123456789abcdef", erp.Headers.GetValueOrDefault("traceparent") ?? "");
    }

    private sealed class CapturaDeSpans(ConcurrentQueue<Activity> spans) : OpenTelemetry.BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => spans.Enqueue(data);
    }

    private sealed record Recibida(string Method, string Path, string Query, string RawTarget,
        Dictionary<string, string> Headers, string Body);

    private sealed class Escenario : IAsyncDisposable
    {
        private WebApplication _erp = null!;
        private WebApplication _servidorTokens = null!;
        private WebApplication _gateway = null!;
        private int _pedidosDeToken;

        /// <summary>Lo que recibió el servidor de tokens: Authorization y el formulario.</summary>
        public ConcurrentQueue<(string Authorization, string Formulario)> PedidosDeToken { get; } = new();
        /// <summary>Por defecto: access_token tok-1, tok-2... con expires_in 3600.</summary>
        public Func<HttpContext, int, Task> ResponderToken { get; set; } = (ctx, n) =>
            ctx.Response.WriteAsJsonAsync(new { access_token = $"tok-{n + 1}", token_type = "Bearer", expires_in = 3600 });
        private HttpClient _fcc = null!;
        private int _llamadas;
        private int _conexiones;

        public ConcurrentQueue<Recibida> Recibidas { get; } = new();
        public int ConexionesAlErp => Volatile.Read(ref _conexiones);
        public Func<HttpContext, int, Task> Responder { get; set; } = (ctx, _) => ctx.Response.WriteAsync("ok");
        public TrafficLog Log { get; private set; } = null!;
        public EdgeState Estado { get; private set; } = null!;

        public static async Task<Escenario> CrearAsync(Action<Dictionary<string, string?>>? config = null,
            Action<IServiceCollection, IConfiguration>? servicios = null)
        {
            var e = new Escenario();

            // ERP falso: guarda lo que recibe y cuenta las conexiones TCP, no solo las llamadas.
            var erp = WebApplication.CreateBuilder();
            erp.Logging.ClearProviders();
            erp.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.Use(next => ctx =>
            {
                Interlocked.Increment(ref e._conexiones);
                return next(ctx);
            })));
            e._erp = erp.Build();
            e._erp.Run(async ctx =>
            {
                using var reader = new StreamReader(ctx.Request.Body);
                e.Recibidas.Enqueue(new Recibida(ctx.Request.Method, ctx.Request.Path.Value ?? "", ctx.Request.QueryString.Value ?? "",
                    ctx.Features.Get<IHttpRequestFeature>()!.RawTarget,
                    ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                    await reader.ReadToEndAsync()));
                await e.Responder(ctx, Interlocked.Increment(ref e._llamadas) - 1);
            });
            await e._erp.StartAsync();
            var erpPort = new Uri(e._erp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;

            // Servidor de tokens OAuth2 falso (oauth2_cc).
            var st = WebApplication.CreateBuilder();
            st.Logging.ClearProviders();
            e._servidorTokens = st.Build();
            e._servidorTokens.Urls.Add("http://127.0.0.1:0");
            e._servidorTokens.MapPost("/oauth/token", async ctx =>
            {
                using var reader = new StreamReader(ctx.Request.Body);
                e.PedidosDeToken.Enqueue((ctx.Request.Headers.Authorization.ToString(), await reader.ReadToEndAsync()));
                await e.ResponderToken(ctx, Interlocked.Increment(ref e._pedidosDeToken) - 1);
            });
            await e._servidorTokens.StartAsync();
            var tokenPort = new Uri(e._servidorTokens.Urls.First()).Port;

            // Gateway con el rol de salida.
            var settings = new Dictionary<string, string?>
            {
                ["Salida:RetryBaseMs"] = "5",
                ["Salida:CircuitFailures"] = "5",
                ["Salida:CircuitBreakSeconds"] = "30",
                ["Salida:MaxConcurrentPerTenant"] = "10",
            };
            config?.Invoke(settings);
            var gw = WebApplication.CreateBuilder();
            gw.Logging.ClearProviders();
            gw.Configuration.AddInMemoryCollection(settings);
            var state = new EdgeState { Replica = "prueba" };
            state.Swap(Datos(erpPort, tokenPort), []);
            e.Estado = state;
            gw.Services.AddSingleton(state);
            gw.Services.AddSingleton<TrafficLog>();
            gw.Services.AddSalida(gw.Configuration);
            servicios?.Invoke(gw.Services, gw.Configuration);
            e._gateway = gw.Build();
            e._gateway.Urls.Add("http://127.0.0.1:0");
            e._gateway.MapSalida();
            await e._gateway.StartAsync();
            e.Log = e._gateway.Services.GetRequiredService<TrafficLog>();
            // FCC tampoco sigue redirecciones: así la prueba ve lo que devolvió el gateway.
            // Sin propagar su propia traza: el traceparent de FCC es el que pone cada prueba.
            e._fcc = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ResponseHeaderEncodingSelector = (_, _) => Encoding.Latin1, ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() }) { BaseAddress = new Uri(e._gateway.Urls.First()), Timeout = TimeSpan.FromSeconds(20) };
            return e;
        }

        public Task<HttpResponseMessage> LlamarAsync(HttpMethod method, string url, Action<HttpRequestHeaders>? headers = null,
            string? serviceKey = ServiceKey, Guid? tenant = null, string contrato = "clientes", string? body = null,
            CancellationToken ct = default)
        {
            var req = new HttpRequestMessage(method, url);
            if (serviceKey is not null) req.Headers.Add("X-Fcc-Service-Key", serviceKey);
            req.Headers.Add("X-Fcc-Tenant-Id", (tenant ?? A).ToString());
            req.Headers.Add("X-Fcc-Contrato", contrato);
            if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            headers?.Invoke(new HttpRequestHeaders(req));
            return _fcc.SendAsync(req, ct);
        }

        private static EdgeData Datos(int erpPort, int tokenPort)
        {
            var erp = $"http://127.0.0.1:{erpPort}";
            var tokenUrl = $"http://127.0.0.1:{tokenPort}/oauth/token";
            OutboundConnection C(string nombre, string url, string[] hosts, bool prueba, string estrategia = "api_key",
                string? secreto = ErpSecret, int timeout = 5000, Dictionary<string, int>? contratos = null) =>
                new(A, nombre, new Uri(url), estrategia, "X-Api-Key", secreto, hosts, timeout, contratos ?? [], prueba);
            OutboundConnection O(string nombre, string url, string token, string[] hosts, bool prueba, bool enFormulario = false) =>
                C(nombre, url, hosts, prueba, "oauth2_cc", ClientSecret) with
                {
                    OAuth2 = new OAuth2Settings(new Uri(token), "cliente-fcc", "erp.read", enFormulario),
                };

            var conexiones = new[]
            {
                C("erp", erp, ["127.0.0.1"], true, contratos: new() { ["productos"] = 300 }),
                C("lento", erp, ["127.0.0.1"], true, timeout: 300),
                C("con-bearer", erp, ["127.0.0.1"], true, "bearer", "token-del-erp"),
                C("con-basic", erp, ["127.0.0.1"], true, "basic", "usuario:clave"),
                C("interna", $"https://127.0.0.1:{erpPort}", ["127.0.0.1"], false),
                C("privada", "https://10.0.0.1", ["10.0.0.1"], false),
                C("metadatos", "http://169.254.169.254", ["169.254.169.254"], true),
                C("otro-host", "https://erp.ejemplo.com", ["otro.ejemplo.com"], false),
                C("sin-https", "http://erp.ejemplo.com", ["erp.ejemplo.com"], false),
                C("por-dns", $"https://localhost:{erpPort}", ["localhost"], false),
                C("idem", erp, ["127.0.0.1"], true) with { ReconoceIdempotencia = true },
                C("lento-idem", erp, ["127.0.0.1"], true, timeout: 300) with { ReconoceIdempotencia = true },
                C("sin-tls", $"https://127.0.0.1:{erpPort}", ["127.0.0.1"], true),   // el ERP falso solo habla http
                C("apagado", "http://127.0.0.1:9", ["127.0.0.1"], true),
                O("con-oauth", erp, tokenUrl, ["127.0.0.1"], true),
                O("oauth-post", erp, tokenUrl, ["127.0.0.1"], true, enFormulario: true),
                O("oauth-interna", "https://erp.ejemplo.com", $"https://127.0.0.1:{tokenPort}/oauth/token",
                    ["erp.ejemplo.com", "127.0.0.1"], false),
                O("oauth-otro-host", erp, "http://tokens.ejemplo.com/oauth/token", ["127.0.0.1"], true),
                O("oauth-caido", erp, "http://127.0.0.1:9/oauth/token", ["127.0.0.1"], true),
                C("con-hmac", erp, ["127.0.0.1"], true, "hmac") with
                {
                    AuthHeader = "X-Signature", Hmac = new HmacSettings("X-Signature", "X-Timestamp", "sha256="),
                },
            };

            return new EdgeData(1,
                new Dictionary<Guid, TenantEdge>
                {
                    [A] = new(A, "profesional", "active"),
                    [Suspendido] = new(Suspendido, "profesional", "suspended"),
                }.ToFrozenDictionary(),
                FrozenDictionary<string, Guid>.Empty,
                FrozenDictionary<string, InboundConnection>.Empty,
                new Dictionary<string, ApiCredential>
                {
                    [SalidaHandler.Sha256Hex("llave-api-del-negocio")] = new(SalidaHandler.Sha256Hex("llave-api-del-negocio"), A, "cred-a"),
                }.ToFrozenDictionary(),
                FrozenDictionary<string, PlanLimit>.Empty,
                conexiones.ToDictionary(c => EdgeData.OutboundKey(c.TenantId, c.Conexion)).ToFrozenDictionary(),
                new Dictionary<string, ServiceCredential>
                {
                    [SalidaHandler.Sha256Hex(ServiceKey)] = new("fcc-prueba", SalidaHandler.Sha256Hex(ServiceKey), "salida"),
                }.ToFrozenDictionary());
        }

        public async ValueTask DisposeAsync()
        {
            _fcc.Dispose();
            await _gateway.DisposeAsync();
            await _erp.DisposeAsync();
            await _servidorTokens.DisposeAsync();
        }
    }

    /// <summary>Encabezados de la petición de FCC, sin validar su formato.</summary>
    private sealed class HttpRequestHeaders(HttpRequestMessage req)
    {
        public void Add(string name, string value) => req.Headers.TryAddWithoutValidation(name, value);
    }
}
