using System.Collections.Frozen;
using System.Net;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Salida;

namespace Fcc.Gateway.Tests;

/// <summary>409 invalid_connection: la conexión existe pero está mal configurada (AV-23, CAMBIOS-GATEWAY-10).</summary>
public partial class SalidaTests
{
    private static readonly Guid OtroNegocio = Guid.Parse("44444444-4444-4444-4444-444444444444");

    /// <summary>Recarga con "tickets" del negocio A mal configurada, y con otro negocio activo que no la tiene.</summary>
    private static void DejarSinCredencial(EdgeState state)
    {
        var d = state.Data;
        var negocios = d.Tenants.ToDictionary();
        negocios[OtroNegocio] = new(OtroNegocio, "profesional", "active");
        state.Swap(new EdgeData(d.Version + 1, negocios.ToFrozenDictionary(), d.ChannelBindings, d.Connections, d.ApiKeys, d.Limits,
            d.Outbound, d.ServiceKeys, new[] { EdgeData.OutboundKey(A, "tickets") }.ToFrozenSet()),
            [new ExcludedItem("outbound_connection", $"{A}/tickets", "falta el secreto 'fcc/interno'")]);
    }

    [Fact]
    public async Task Una_conexion_activa_sin_credencial_da_409_invalid_connection_sin_decir_el_motivo()
    {
        await using var e = await Escenario.CrearAsync();
        DejarSinCredencial(e.Estado);

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/tickets/api/x");

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("invalid_connection", Header(r, "X-Fcc-Error"));
        Assert.Null(Header(r, "X-Fcc-Upstream-Status"));       // un 409 del ERP sí lo trae
        var cuerpo = await r.Content.ReadAsStringAsync();
        Assert.Contains("\"error\":\"invalid_connection\"", cuerpo);
        Assert.DoesNotContain("secreto", cuerpo);
        Assert.Empty(e.Recibidas);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var registro = await e.Log.Reader.ReadAsync(cts.Token);
        Assert.Equal((409, "invalid_connection"), (registro.Status, registro.Error));
    }

    [Theory]
    [InlineData("no-existe")]
    [InlineData("desactivada")]      // con active = false el cargador ni la lee: es igual que si no existiera
    public async Task Las_que_no_existen_o_estan_desactivadas_siguen_en_404(string conexion)
    {
        await using var e = await Escenario.CrearAsync();
        DejarSinCredencial(e.Estado);

        var r = await e.LlamarAsync(HttpMethod.Get, $"/salida/{conexion}/api/x");

        Assert.Equal((HttpStatusCode.NotFound, "unknown_connection"), (r.StatusCode, Header(r, "X-Fcc-Error")));
    }

    [Fact]
    public async Task La_conexion_mal_configurada_de_otro_negocio_da_404_y_no_se_revela()
    {
        await using var e = await Escenario.CrearAsync();
        DejarSinCredencial(e.Estado);

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/tickets/api/x", tenant: OtroNegocio);

        Assert.Equal((HttpStatusCode.NotFound, "unknown_connection"), (r.StatusCode, Header(r, "X-Fcc-Error")));
    }

    [Fact]
    public async Task Al_guardar_la_credencial_funciona_sin_reiniciar()
    {
        await using var e = await Escenario.CrearAsync();
        DejarSinCredencial(e.Estado);
        Assert.Equal(HttpStatusCode.Conflict, (await e.LlamarAsync(HttpMethod.Get, "/salida/tickets/api/x")).StatusCode);

        var d = e.Estado.Data;
        var salida = d.Outbound.ToDictionary();
        salida[EdgeData.OutboundKey(A, "tickets")] = salida[EdgeData.OutboundKey(A, "erp")] with { Conexion = "tickets" };
        e.Estado.Swap(new EdgeData(d.Version + 1, d.Tenants, d.ChannelBindings, d.Connections, d.ApiKeys, d.Limits,
            salida.ToFrozenDictionary(), d.ServiceKeys), []);

        Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Get, "/salida/tickets/api/x")).StatusCode);
    }

    [Theory]
    [InlineData("bearer", "clave\n")]
    [InlineData("bearer", "cla\rve")]
    [InlineData("bearer", "clavé")]
    [InlineData("api_key", "clave\n")]
    [InlineData("api_key", "clavé")]
    [InlineData("basic", "usuario:clave\n")]
    [InlineData("oauth2_cc", "clave\n")]
    public void Una_credencial_que_no_se_puede_enviar_excluye_la_conexion_sin_mostrarla(string estrategia, string clave)
    {
        var (c, error) = ConClave(estrategia, clave);

        Assert.Null(c);
        Assert.Contains("la credencial tiene", error);
        Assert.DoesNotContain("cla", error!.Replace("la credencial", ""));
    }

    [Theory]
    [InlineData("bearer", "eyJ.a-b_c~+/=")]
    [InlineData("api_key", "clave con espacio")]
    [InlineData("basic", "usuario:contraseña")]      // va en Base64
    [InlineData("oauth2_cc", "contraseña")]          // va codificada
    [InlineData("hmac", "llave\nñ")]                 // no viaja: solo firma
    public void Las_credenciales_que_si_se_pueden_enviar_siguen_valiendo(string estrategia, string clave)
    {
        var (c, error) = ConClave(estrategia, clave);

        Assert.Null(error);
        Assert.Equal(clave, c!.Secret);
    }

    private static (OutboundConnection?, string?) ConClave(string estrategia, string clave) =>
        SalidaExtensions.Build(A, "x", "https://erp", estrategia,
            estrategia == "oauth2_cc" ? """{"token_url":"https://erp/token","client_id":"c"}""" : "{}",
            "s", ["erp"], 5000, "{}", false, new Dictionary<string, string> { ["s"] = clave });
}
