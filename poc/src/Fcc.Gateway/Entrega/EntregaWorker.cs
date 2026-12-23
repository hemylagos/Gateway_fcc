using System.Threading.Channels;
using Fcc.Gateway.Cola;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Fcc.Gateway.Entrega;

/// <summary>
/// Un consumidor por cola, con un mensaje a la vez: mantiene el orden de cada cliente y FCC recibe como máximo uno por
/// cola. Confirma a RabbitMQ solo después del 2xx de FCC, o de guardar el mensaje en fallidos. Ante cualquier corte, el
/// mensaje vuelve a su cola: puede llegar repetido, nunca perderse.
/// </summary>
public sealed class EntregaWorker(ColaOptions cola, EntregaOptions opciones, Entregador entregador, ILogger<EntregaWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CierreMaximo = TimeSpan.FromSeconds(20);

    private readonly long[] _llegada = new long[cola.Colas];     // ms del mensaje en la mano de cada cola; 0, ninguno
    private volatile IConnection? _conexion;
    private long _entregados, _aFallidos, _ultimaEntrega, _pendientes = -1, _fallidos = -1;

    public bool Conectado => _conexion is { IsOpen: true };
    public long Entregados => Interlocked.Read(ref _entregados);
    public long AFallidos => Interlocked.Read(ref _aFallidos);
    /// <summary>En las colas, sin contar los que este worker tiene en la mano. null: todavía no se sabe.</summary>
    public long? Pendientes => Interlocked.Read(ref _pendientes) is >= 0 and var n ? n : null;
    public long? Fallidos => Interlocked.Read(ref _fallidos) is >= 0 and var n ? n : null;
    public int EnMano => _llegada.Count(l => l > 0);
    public DateTimeOffset? UltimaEntrega => Interlocked.Read(ref _ultimaEntrega) is > 0 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    /// <summary>El más antiguo de cada cola es siempre el que está en la mano.</summary>
    public double? MasAntiguoSegundos => _llegada.Where(l => l > 0).DefaultIfEmpty().Min() is > 0 and var ms
        ? Math.Max(0, Math.Round((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ms) / 1000.0, 1)) : null;

    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        // Al detenerse, el envío en curso tiene hasta 20 s para terminar; las esperas se cortan enseguida.
        using var corte = new CancellationTokenSource();
        using var _ = parar.Register(() => corte.CancelAfter(CierreMaximo));

        var fabrica = new ConnectionFactory
        {
            HostName = cola.Host,
            Port = cola.Puerto,
            UserName = cola.Usuario,
            Password = cola.Clave,
            ClientProvidedName = "fcc-gateway-entrega",
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(10),
        };
        var avisado = false;
        while (!parar.IsCancellationRequested)
        {
            try
            {
                await using var conexion = await fabrica.CreateConnectionAsync(parar);
                using var sesion = CancellationTokenSource.CreateLinkedTokenSource(parar);
                conexion.ConnectionShutdownAsync += (_, _) => { try { sesion.Cancel(); } catch (ObjectDisposedException) { } return Task.CompletedTask; };
                if (!conexion.IsOpen) continue;
                _conexion = conexion;
                avisado = false;
                logger.LogInformation("Entrega conectada a {Host}: {Colas} colas hacia {Destino}", cola.Host, cola.Colas, opciones.Destino);
                await Task.WhenAll(Enumerable.Range(0, cola.Colas).Select(i => AtenderAsync(conexion, i, sesion.Token, corte.Token))
                    .Append(VigilarAsync(conexion, sesion.Token)));
                if (!parar.IsCancellationRequested) logger.LogWarning("Se perdió la conexión con la cola. Lo que no se confirmó vuelve a entregarse");
            }
            catch (OperationCanceledException) when (parar.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!avisado) logger.LogWarning("La cola no responde en {Host}: {Causa}. Se reintenta cada segundo", cola.Host, ex.GetType().Name);
                avisado = true;
            }
            finally
            {
                _conexion = null;
                Array.Clear(_llegada);
            }
            try { await Task.Delay(1000, parar); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task AtenderAsync(IConnection conexion, int i, CancellationToken sesion, CancellationToken corte)
    {
        var avisado = false;
        while (!sesion.IsCancellationRequested)
        {
            try
            {
                await using var canal = await conexion.CreateChannelAsync(new CreateChannelOptions(true, true), sesion);
                await canal.BasicQosAsync(0, 1, false, sesion);
                var buzon = Channel.CreateUnbounded<BasicDeliverEventArgs>();
                var consumidor = new AsyncEventingBasicConsumer(canal);
                // El cuerpo solo es válido dentro del evento: se copia.
                consumidor.ReceivedAsync += (_, d) =>
                {
                    buzon.Writer.TryWrite(new BasicDeliverEventArgs(d.ConsumerTag, d.DeliveryTag, d.Redelivered, d.Exchange, d.RoutingKey, new BasicProperties(d.BasicProperties), d.Body.ToArray()));
                    return Task.CompletedTask;
                };
                consumidor.UnregisteredAsync += (_, _) => { buzon.Writer.TryComplete(); return Task.CompletedTask; };
                consumidor.ShutdownAsync += (_, _) => { buzon.Writer.TryComplete(); return Task.CompletedTask; };
                var etiqueta = await canal.BasicConsumeAsync(Mensajes.Cola(i), autoAck: false, consumidor, sesion);

                await foreach (var d in buzon.Reader.ReadAllAsync(sesion))
                {
                    avisado = false;
                    var p = d.BasicProperties;
                    _llegada[i] = Mensajes.Numero(p, "x-reenviado-ms") ?? Mensajes.Numero(p, "x-llegada-ms") ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var r = Mensajes.Leer(p, d.Body.ToArray()) is { } m
                        ? await entregador.EntregarAsync(m, sesion, corte)
                        : new Resultado(Desenlace.Fallido, "mensaje_invalido");

                    if (r.Desenlace == Desenlace.Soltar)
                    {
                        // El cuerpo vuelve a su lugar en la cola y no se toma nada hasta que FCC responda.
                        await canal.BasicCancelAsync(etiqueta, cancellationToken: sesion);
                        await canal.BasicNackAsync(d.DeliveryTag, multiple: false, requeue: true, sesion);
                        await canal.CloseAsync(sesion);
                        await entregador.EsperarFccAsync(sesion);
                        break;
                    }
                    if (r.Desenlace == Desenlace.Fallido)
                    {
                        await GuardarFallidoAsync(canal, d, r, corte);      // primero fallidos, después el ack: nunca un hueco
                        Interlocked.Increment(ref _aFallidos);
                        logger.LogWarning("Mensaje {Id} a fallidos: {Motivo}, código {Codigo}, {Intentos} intento(s), cola {Cola}, negocio {Tenant}",
                            p.MessageId, r.Motivo, r.Codigo, r.Intentos, i, Mensajes.Texto(p, "X-Fcc-Tenant-Id"));
                    }
                    await canal.BasicAckAsync(d.DeliveryTag, multiple: false, corte);
                    _llegada[i] = 0;
                    if (r.Desenlace == Desenlace.Entregado)
                    {
                        Interlocked.Increment(ref _entregados);
                        Interlocked.Exchange(ref _ultimaEntrega, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    }
                    sesion.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (sesion.IsCancellationRequested || corte.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (sesion.IsCancellationRequested) return;
                if (!avisado) logger.LogWarning("La cola {Cola} se interrumpió: {Causa}. Se vuelve a tomar", i, ex.GetType().Name);
                avisado = true;
            }
            _llegada[i] = 0;
            try { await Task.Delay(1000, sesion); } catch (OperationCanceledException) { return; }
        }
    }

    private static async Task GuardarFallidoAsync(IChannel canal, BasicDeliverEventArgs d, Resultado r, CancellationToken corte)
    {
        var props = Mensajes.Copiar(d.BasicProperties);
        props.Headers!["x-motivo"] = r.Motivo;
        props.Headers["x-codigo"] = r.Codigo;
        props.Headers["x-intentos"] = r.Intentos;
        props.Headers["x-fallo-ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(corte);
        limite.CancelAfter(TimeSpan.FromSeconds(10));
        // La clave de ruteo es el número de su cola: con ella se reenvía después.
        await canal.BasicPublishAsync(Mensajes.Fallidos, d.RoutingKey, mandatory: true, props, d.Body, limite.Token);
    }

    /// <summary>Cuenta lo pendiente y avisa (Error) una vez por episodio si hay fallidos nuevos o mensajes esperando.</summary>
    private async Task VigilarAsync(IConnection conexion, CancellationToken sesion)
    {
        long fallidosAntes = 0;
        var fallidosAvisados = false;
        var ultimoAumento = DateTimeOffset.MinValue;
        var esperaAvisada = false;
        var errorAvisado = false;
        while (!sesion.IsCancellationRequested)
        {
            try
            {
                await using var canal = await conexion.CreateChannelAsync(cancellationToken: sesion);
                long total = 0;
                for (var i = 0; i < cola.Colas; i++) total += (await canal.QueueDeclarePassiveAsync(Mensajes.Cola(i), sesion)).MessageCount;
                long fallidos = (await canal.QueueDeclarePassiveAsync(Mensajes.Fallidos, sesion)).MessageCount;
                Interlocked.Exchange(ref _pendientes, total);
                Interlocked.Exchange(ref _fallidos, fallidos);
                errorAvisado = false;

                if (fallidos > fallidosAntes)
                {
                    if (!fallidosAvisados) logger.LogError("Hay {Cantidad} mensajes fallidos. Para verlos y reenviarlos: reenviar-fallidos.ps1", fallidos);
                    (fallidosAvisados, ultimoAumento) = (true, DateTimeOffset.UtcNow);
                }
                else if (DateTimeOffset.UtcNow - ultimoAumento > TimeSpan.FromMinutes(5)) fallidosAvisados = false;
                fallidosAntes = fallidos;
            }
            catch (OperationCanceledException) when (sesion.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (sesion.IsCancellationRequested) return;
                if (!errorAvisado) logger.LogWarning("No se pudo contar lo pendiente: {Causa}", ex.GetType().Name);
                errorAvisado = true;
            }

            if (MasAntiguoSegundos is > 60 and var edad)
            {
                if (!esperaAvisada) logger.LogError("El mensaje más antiguo lleva {Segundos} s esperando. Pendientes: {Pendientes}", edad, Pendientes);
                esperaAvisada = true;
            }
            else esperaAvisada = false;

            try { await Task.Delay(5000, sesion); } catch (OperationCanceledException) { return; }
        }
    }
}
