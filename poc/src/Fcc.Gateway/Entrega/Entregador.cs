using System.Net;

namespace Fcc.Gateway.Entrega;

public enum Desenlace { Entregado, Fallido, Soltar }

/// <summary>Qué hacer con el mensaje. Motivo, código e intentos solo van con Fallido.</summary>
public readonly record struct Resultado(Desenlace Desenlace, string? Motivo = null, int Codigo = 0, int Intentos = 0);

/// <summary>
/// Entrega un mensaje a FCC y decide según la respuesta:
/// 2xx, entregado. 4xx, a fallidos: repetir no lo arregla. Sin conexión, 429 o 503, FCC no está disponible: se repite sin
/// límite. Tiempo vencido u otro 5xx: lo decide /health de FCC. Si está mal, es FCC y se repite sin límite; si está bien,
/// es ese mensaje: 5 intentos y a fallidos, para que no frene a los demás de su cola.
/// Nunca registra el cuerpo, la firma ni el remitente.
/// </summary>
public sealed class Entregador(
    HttpClient http, EntregaOptions opciones, Freno freno, ILogger<Entregador> logger,
    Func<DateTimeOffset>? ahora = null, Func<TimeSpan, CancellationToken, Task>? esperar = null)
{
    private static readonly int[] EsperasCaida = [1, 2, 5, 10, 30, 60];
    private static readonly int[] EsperasMensaje = [1, 5, 15, 30];

    private readonly Func<DateTimeOffset> _ahora = ahora ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<TimeSpan, CancellationToken, Task> _esperar = esperar ?? Task.Delay;
    private readonly Uri _destino = new(opciones.Destino);
    private int _caido;

    public bool FccDisponible => Volatile.Read(ref _caido) == 0;

    /// <param name="parar">Corta las esperas.</param>
    /// <param name="corte">Corta también el envío en curso: al detenerse, llega después que <paramref name="parar"/>.</param>
    public async Task<Resultado> EntregarAsync(MensajeCola m, CancellationToken parar, CancellationToken corte)
    {
        var inicio = _ahora();
        DateTimeOffset? caidoDesde = null;
        int intentos = 0, malos = 0, caidas = 0;
        while (true)
        {
            while (!freno.Pasar())
            {
                if (_ahora() - inicio > TimeSpan.FromMinutes(15)) return new(Desenlace.Soltar);
                await _esperar(TimeSpan.FromSeconds(1), parar);
            }

            intentos++;
            var codigo = await EnviarAsync(m, corte);
            int espera;
            if (codigo is >= 200 and < 300)
            {
                FccRespondio();
                if (freno.Aceptado()) logger.LogInformation("FCC volvió a aceptar mensajes: se reanuda la entrega");
                return new(Desenlace.Entregado);
            }

            var esDelMensaje = codigo is >= 300 and < 500 and not 429;
            if (!esDelMensaje && codigo is not (SinConexion or 429 or 503) && await FccSanoAsync(corte))
            {
                FccRespondio();
                caidoDesde = null;
                esDelMensaje = ++malos > EsperasMensaje.Length;
                espera = esDelMensaje ? 0 : EsperasMensaje[malos - 1];
            }
            else if (!esDelMensaje)
            {
                if (Interlocked.Exchange(ref _caido, 1) == 0)
                    logger.LogWarning("FCC no está disponible ({Codigo}). Los mensajes esperan en la cola", Nombre(codigo));
                caidoDesde ??= _ahora();
                if (_ahora() - caidoDesde >= TimeSpan.FromSeconds(opciones.SoltarSegundos))
                {
                    freno.SinVeredicto();
                    return new(Desenlace.Soltar);
                }
                espera = EsperasCaida[Math.Min(caidas++, EsperasCaida.Length - 1)];
            }
            else
            {
                FccRespondio();
                espera = 0;
            }

            if (esDelMensaje)
            {
                if (freno.Fallido())
                    logger.LogError("{Cantidad} mensajes seguidos terminaron en fallidos (último: {Codigo}). Se detiene la entrega y se prueba con uno cada {Segundos} s. Revisa la configuración de FCC",
                        opciones.FrenoFallidos, Nombre(codigo), opciones.FrenoSegundos);
                return new(Desenlace.Fallido, codigo is >= 300 and < 500 ? "rechazado" : "no_procesado", Math.Max(codigo, 0), intentos);
            }
            freno.SinVeredicto();
            await _esperar(TimeSpan.FromSeconds(espera), parar);
        }
    }

    /// <summary>Espera a que /health de FCC responda bien. Mientras tanto nadie tiene mensajes en la mano.</summary>
    public async Task EsperarFccAsync(CancellationToken parar)
    {
        while (!await FccSanoAsync(parar)) await _esperar(TimeSpan.FromSeconds(15), parar);
    }

    private void FccRespondio()
    {
        if (Interlocked.Exchange(ref _caido, 0) == 1) logger.LogInformation("FCC vuelve a responder");
    }

    private const int SinConexion = 0;
    private const int TiempoVencido = -1;
    private const int Interrumpida = -2;       // conectó y se cortó: puede ser el mensaje el que tumba a FCC

    private static string Nombre(int codigo) => codigo switch
    {
        SinConexion => "sin conexión",
        TiempoVencido => "tiempo vencido",
        Interrumpida => "conexión cortada",
        _ => codigo.ToString(),
    };

    private async Task<int> EnviarAsync(MensajeCola m, CancellationToken corte)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(corte);
        limite.CancelAfter(opciones.TiempoMs);
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_destino, m.Ruta)) { Content = new ByteArrayContent(m.Cuerpo) };
        if (m.ContentType is not null) req.Content.Headers.TryAddWithoutValidation("Content-Type", m.ContentType);
        foreach (var (nombre, valor) in m.Encabezados) req.Headers.TryAddWithoutValidation(nombre, valor);
        try
        {
            using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, limite.Token);
            return (int)r.StatusCode;
        }
        catch (OperationCanceledException) when (!corte.IsCancellationRequested)
        {
            return TiempoVencido;
        }
        catch (HttpRequestException ex)
        {
            corte.ThrowIfCancellationRequested();
            return ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError
                ? SinConexion : Interrumpida;
        }
    }

    private async Task<bool> FccSanoAsync(CancellationToken corte)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(corte);
        limite.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var r = await http.GetAsync(new Uri(_destino, opciones.Salud), HttpCompletionOption.ResponseHeadersRead, limite.Token);
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !corte.IsCancellationRequested)
        {
            return false;
        }
    }

    public static HttpClient CrearCliente() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),              // FCC puede cambiar de IP
        ActivityHeadersPropagator = null,                                // va el traceparent con el que llegó el webhook
        RequestHeaderEncodingSelector = (_, _) => System.Text.Encoding.Latin1,
    }) { Timeout = Timeout.InfiniteTimeSpan };
}
