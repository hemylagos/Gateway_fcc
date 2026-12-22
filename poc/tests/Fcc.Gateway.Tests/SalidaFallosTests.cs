using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Salida;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fcc.Gateway.Tests;

/// <summary>Fallos de la salida encontrados el 2026-12-22 (AV-20).</summary>
public partial class SalidaTests
{
    private static async Task<TrafficEntry> RegistroAsync(Escenario e)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await e.Log.Reader.ReadAsync(cts.Token);
    }

    [Theory]
    [InlineData("\"3599\"", 1)]        // como texto: vale lo mismo que el número
    [InlineData("\"30\"", 2)]          // menos que el margen de 60 s: no se guarda
    [InlineData("\"mucho\"", 1)]       // no se entiende: 5 minutos, como si no viniera
    [InlineData("null", 1)]
    [InlineData("3599.5", 1)]
    public async Task OAuth2_expires_in_como_texto_se_entiende(string expira, int pedidos)
    {
        await using var e = await Escenario.CrearAsync();
        e.ResponderToken = (ctx, _) => ctx.Response.WriteAsync($$"""{"access_token":"tok","token_type":"Bearer","expires_in":{{expira}}}""");

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await e.LlamarAsync(HttpMethod.Get, "/salida/con-oauth/api/x")).StatusCode);

        Assert.Equal(pedidos, e.PedidosDeToken.Count);
    }

    [Fact]
    public async Task Un_encabezado_del_ERP_con_tilde_llega_a_FCC_con_los_mismos_bytes()
    {
        // El ERP falso es un socket: así manda el byte E9 (é en Latin-1) sin que nadie lo cambie.
        using var erp = new TcpListener(IPAddress.Loopback, 0);
        erp.Start();
        var servidor = Task.Run(async () =>
        {
            using var c = await erp.AcceptTcpClientAsync();
            var s = c.GetStream();
            await s.ReadAtLeastAsync(new byte[8192], 1);
            await s.WriteAsync(System.Text.Encoding.Latin1.GetBytes(
                "HTTP/1.1 200 OK\r\nX-Nombre: Médico\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
        });
        var url = new Uri($"http://127.0.0.1:{((IPEndPoint)erp.LocalEndpoint).Port}");
        await using var e = await Escenario.CrearAsync(servicios: (s, _) => CambiarErp(s, c => c with { BaseUrl = url }));

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/x");
        await servidor;

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("200", Header(r, "X-Fcc-Upstream-Status"));
        Assert.Equal("Médico", Header(r, "X-Nombre"));
    }

    [Fact]
    public async Task Un_error_interno_da_500_con_X_Fcc_Error_y_queda_en_el_registro_como_500()
    {
        // Una conexión sin tiempos por contrato no puede existir; aquí provoca una excepción que nadie espera.
        await using var e = await Escenario.CrearAsync(servicios: (s, _) => CambiarErp(s, c => c with { ContractTimeouts = null! }));

        var r = await e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/x");

        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.Equal("internal_error", Header(r, "X-Fcc-Error"));
        Assert.Null(Header(r, "X-Fcc-Upstream-Status"));
        var registro = await RegistroAsync(e);
        Assert.Equal((500, "internal_error"), (registro.Status, registro.Error));
        Assert.Equal(registro.TraceId, Header(r, "X-Correlation-Id"));
    }

    [Fact]
    public async Task Si_FCC_corta_antes_de_la_respuesta_queda_como_499_y_no_como_200()
    {
        await using var e = await Escenario.CrearAsync();
        var llego = new TaskCompletionSource();
        e.Responder = async (ctx, _) => { llego.TrySetResult(); await Task.Delay(3000, ctx.RequestAborted); };

        using var cts = new CancellationTokenSource();
        var llamada = e.LlamarAsync(HttpMethod.Get, "/salida/erp/api/x", ct: cts.Token);
        await llego.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => llamada);

        var registro = await RegistroAsync(e);
        Assert.Equal((499, "client_closed"), (registro.Status, registro.Error));
    }

    [Theory]
    [InlineData("apagado", "upstream_unreachable. ConnectionError: ")]
    [InlineData("lento", "upstream_timeout. sin respuesta en 300 ms")]
    [InlineData("por-dns", "destination_blocked. ")]
    [InlineData("oauth-caido", "token_unavailable. no se pudo llegar al servidor de tokens: ConnectionError: ")]
    public async Task La_causa_de_una_falla_queda_en_el_log_una_vez_y_sin_la_ruta(string conexion, string esperado)
    {
        var avisos = new Avisos();
        await using var e = await Escenario.CrearAsync(servicios: (s, _) =>
        {
            s.AddSingleton<ILoggerProvider>(avisos);
            s.AddLogging(l => l.AddFilter((categoria, nivel) => categoria == typeof(SalidaHandler).FullName && nivel >= LogLevel.Warning));
        });
        if (conexion == "lento") e.Responder = (ctx, _) => Task.Delay(1500, ctx.RequestAborted);

        await e.LlamarAsync(HttpMethod.Get, $"/salida/{conexion}/clientes/0801199012345?documento=0801199012345");

        var aviso = Assert.Single(avisos.Lineas);
        Assert.Contains(esperado, aviso);
        Assert.Contains($"{A}/{conexion}", aviso);
        Assert.DoesNotContain("0801199012345", aviso);
    }

    [Fact]
    public void La_causa_dice_el_problema_del_certificado_y_no_repite_lo_que_mando_el_ERP()
    {
        var tls = new HttpRequestException(HttpRequestError.SecureConnectionError, "ver interior",
            new AuthenticationException("el certificado no es válido: UntrustedRoot"));
        Assert.Equal("SecureConnectionError: el certificado no es válido: UntrustedRoot", SalidaHandler.Causa(tls));

        var http = new HttpRequestException(HttpRequestError.InvalidResponse, "línea inválida: documento 0801199012345");
        Assert.Equal("InvalidResponse", SalidaHandler.Causa(http));
    }

    /// <summary>Cambia una conexión del escenario antes de que arranque el gateway.</summary>
    private static void CambiarErp(IServiceCollection s, Func<OutboundConnection, OutboundConnection> cambio)
    {
        var state = (EdgeState)s.First(d => d.ServiceType == typeof(EdgeState)).ImplementationInstance!;
        var d = state.Data;
        var salida = d.Outbound.ToDictionary();
        var llave = EdgeData.OutboundKey(A, "erp");
        salida[llave] = cambio(salida[llave]);
        state.Swap(new EdgeData(d.Version, d.Tenants, d.ChannelBindings, d.Connections, d.ApiKeys, d.Limits,
            System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(salida), d.ServiceKeys), []);
    }

    private sealed class Avisos : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lineas { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lineas.Enqueue(formatter(state, exception));
        public void Dispose() { }
    }
}
