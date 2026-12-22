using System.Collections.Concurrent;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Fcc.Gateway.Cola;

public sealed record ColaOptions
{
    public bool Activa { get; init; }
    public string Host { get; init; } = "rabbitmq";
    public int Puerto { get; init; } = 5672;
    public string Usuario { get; init; } = "fcc_gateway_pub";
    public string Clave { get; init; } = "";
    /// <summary>Tiene que ser el mismo número que COLA_COLAS en RabbitMQ.</summary>
    public int Colas { get; init; } = 8;
    public int ConfirmacionMs { get; init; } = 2000;
    /// <summary>Publicaciones a la vez. Cada una espera su confirmación en un canal propio.</summary>
    public int Canales { get; init; } = 16;
}

/// <summary>
/// Publica en RabbitMQ con confirmación. Una conexión por réplica, que se rehace sola: el gateway arranca y sigue
/// atendiendo lo demás aunque RabbitMQ esté caído.
/// </summary>
public sealed class ColaRabbit(ColaOptions opciones, ILogger<ColaRabbit> logger) : BackgroundService, IColaEntrada
{
    public const string Exchange = "fcc.entrada";

    private static readonly CreateChannelOptions ConConfirmacion =
        new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

    private readonly SemaphoreSlim _turnos = new(opciones.Canales, opciones.Canales);
    private readonly ConcurrentBag<(IConnection Conexion, IChannel Canal)> _libres = [];
    private volatile IConnection? _conexion;
    private long _publicados;
    private long _rechazados;
    private int _fallando;

    public bool Conectada => _conexion is { IsOpen: true };
    public long Publicados => Interlocked.Read(ref _publicados);
    public long Rechazados => Interlocked.Read(ref _rechazados);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var fabrica = new ConnectionFactory
        {
            HostName = opciones.Host,
            Port = opciones.Puerto,
            UserName = opciones.Usuario,
            Password = opciones.Clave,
            ClientProvidedName = "fcc-gateway-entrada",
            AutomaticRecoveryEnabled = false,      // la rehace este ciclo, también cuando falla el primer intento
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(10),
        };
        var avisado = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conexion = await fabrica.CreateConnectionAsync(ct);
                var caida = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                conexion.ConnectionShutdownAsync += (_, _) => { caida.TrySetResult(); return Task.CompletedTask; };
                _conexion = conexion;
                avisado = false;
                logger.LogInformation("Cola de entrada conectada a {Host}", opciones.Host);
                if (conexion.IsOpen) await caida.Task.WaitAsync(ct);
                _conexion = null;
                logger.LogWarning("Se perdió la conexión con la cola de entrada. Los webhooks de Meta dan 503 hasta que vuelva");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!avisado) logger.LogWarning("La cola de entrada no responde en {Host}: {Causa}. Se reintenta cada segundo", opciones.Host, ex.GetType().Name);
                avisado = true;
            }
            finally
            {
                _conexion = null;
                _libres.Clear();
            }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    public async Task<bool> PublicarAsync(MensajeEntrada mensaje)
    {
        var limite = TimeSpan.FromMilliseconds(opciones.ConfirmacionMs);
        using var cts = new CancellationTokenSource(limite);
        // No depende de la llamada de Meta: si corta, el mensaje igual puede quedar guardado.
        var envio = EnviarAsync(mensaje, cts.Token);
        try
        {
            await envio.WaitAsync(limite);
            Interlocked.Increment(ref _publicados);
            if (Interlocked.Exchange(ref _fallando, 0) == 1) logger.LogInformation("La cola de entrada vuelve a aceptar mensajes");
            return true;
        }
        catch (Exception ex)
        {
            _ = envio.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // si termina después, no molesta
            Interlocked.Increment(ref _rechazados);
            // Un aviso por episodio; cada llamada queda en traffic_log. Solo la causa: el mensaje nunca va al registro.
            if (Interlocked.Exchange(ref _fallando, 1) == 0) logger.LogError("La cola de entrada no aceptó un mensaje: {Causa}", Causa(ex));
            return false;
        }
    }

    private static string Causa(Exception ex) => ex switch
    {
        PublishException { IsReturn: true } => "ninguna cola lo recibe (¿Cola:Colas es distinto de COLA_COLAS?)",
        PublishException => "RabbitMQ lo rechazó (¿cola llena?)",
        TimeoutException or OperationCanceledException => "no confirmó a tiempo",
        ColaDesconectadaException => "sin conexión",
        _ => ex.GetType().Name,
    };

    private sealed class ColaDesconectadaException : Exception;

    private async Task EnviarAsync(MensajeEntrada m, CancellationToken ct)
    {
        if (!Conectada) throw new ColaDesconectadaException();       // sin conexión no se espera
        await _turnos.WaitAsync(ct);
        try
        {
            var conexion = _conexion ?? throw new ColaDesconectadaException();
            var canal = await TomarCanalAsync(conexion, ct);
            var sirve = false;
            try
            {
                var props = new BasicProperties
                {
                    MessageId = m.Id.ToString(),
                    DeliveryMode = DeliveryModes.Persistent,
                    ContentType = m.ContentType,
                    Timestamp = new AmqpTimestamp(m.Llegada.ToUnixTimeSeconds()),
                    Headers = m.Encabezados.ToDictionary(h => h.Key, h => (object?)h.Value),
                };
                props.Headers["x-llegada-ms"] = m.Llegada.ToUnixTimeMilliseconds();
                var cola = Reparto.Cola(m.LlaveReparto, opciones.Colas);
                // Con el seguimiento activo, vuelve cuando RabbitMQ confirma; si lo rechaza o lo devuelve, lanza PublishException.
                await canal.BasicPublishAsync(Exchange, cola.ToString(), mandatory: true, props, m.Cuerpo, ct);
                sirve = true;
            }
            catch (PublishException)
            {
                sirve = true;       // el canal quedó bien; el rechazo es la respuesta
                throw;
            }
            finally
            {
                // Tras un tiempo vencido no se sabe qué quedó pendiente en el canal: se descarta.
                if (sirve && canal.IsOpen && ReferenceEquals(conexion, _conexion)) _libres.Add((conexion, canal));
                else _ = CerrarAsync(canal);
            }
        }
        finally
        {
            _turnos.Release();
        }
    }

    private async Task<IChannel> TomarCanalAsync(IConnection conexion, CancellationToken ct)
    {
        while (_libres.TryTake(out var libre))
        {
            if (libre.Canal.IsOpen && ReferenceEquals(libre.Conexion, conexion)) return libre.Canal;
            _ = CerrarAsync(libre.Canal);
        }
        return await conexion.CreateChannelAsync(ConConfirmacion, ct);
    }

    private static async Task CerrarAsync(IChannel canal)
    {
        try { await canal.DisposeAsync(); }
        catch (Exception) { /* ya estaba cerrado */ }
    }
}
