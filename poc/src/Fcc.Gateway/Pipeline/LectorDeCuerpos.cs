using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// Lee el cuerpo una sola vez, en memoria, y deja ese mismo arreglo para el reenvío (AV-38). Los cuerpos grandes comparten
/// un tope por réplica: sin él, muchos envíos de 3 MiB a la vez dejan al pod sin memoria, y se leen antes de comprobar la firma.
/// Los de hasta <see cref="Chico"/> no cuentan para el tope: así los grandes nunca les quitan el paso a los avisos normales.
/// </summary>
public sealed class LectorDeCuerpos(long tope)
{
    public const int Chico = 64 * 1024;

    private long _enUso;

    public long EnUso => Interlocked.Read(ref _enUso);

    /// <summary>
    /// Hay que desechar el resultado cuando termina la llamada, no antes: el cuerpo sigue en memoria mientras FCC contesta.
    /// </summary>
    public async Task<CuerpoLeido> LeerAsync(HttpContext ctx, int maximo)
    {
        var largo = ctx.Request.ContentLength;
        if (largo > maximo) return new(this, 413, "body_too_large");

        // Lo reservado se aparta cuando ya llegaron los primeros 64 KiB, no con solo anunciar un cuerpo grande.
        var bytes = new byte[Math.Min(largo ?? Chico, Chico)];
        var n = await LlenarAsync(ctx, bytes, 0);
        var reservado = 0;
        try
        {
            if (n == bytes.Length && (largo ?? maximo) > n)
            {
                var total = (int)(largo ?? maximo);
                if (Interlocked.Add(ref _enUso, total) > tope)
                {
                    Interlocked.Add(ref _enUso, -total);
                    return new(this, 503, "large_bodies_busy");
                }
                reservado = total;
                Array.Resize(ref bytes, total);
                n = await LlenarAsync(ctx, bytes, n);
            }
            // Sin Content-Length, el exceso se ve pidiendo un byte más.
            if (largo is null && n == maximo && await ctx.Request.Body.ReadAsync(new byte[1], ctx.RequestAborted) > 0)
                return new(this, 413, "body_too_large");
            if (n < bytes.Length) Array.Resize(ref bytes, n);

            ctx.Request.Body = new MemoryStream(bytes, writable: false);     // YARP reenvía estos mismos bytes
            var leido = new CuerpoLeido(this, 0, null, reservado, ctx) { Bytes = bytes };
            reservado = 0;
            return leido;
        }
        finally
        {
            Devolver(reservado);                 // el cliente cortó a mitad del envío
        }
    }

    internal void Devolver(int reservado) => Interlocked.Add(ref _enUso, -reservado);

    private static async Task<int> LlenarAsync(HttpContext ctx, byte[] bytes, int desde)
    {
        int n;
        while (desde < bytes.Length && (n = await ctx.Request.Body.ReadAsync(bytes.AsMemory(desde), ctx.RequestAborted)) > 0)
            desde += n;
        return desde;
    }
}

/// <summary>El cuerpo, o el código y el error con que se rechaza.</summary>
public sealed class CuerpoLeido(LectorDeCuerpos lector, int codigo, string? error, int reservado = 0, HttpContext? ctx = null) : IDisposable
{
    private int _reservado = reservado;

    public byte[] Bytes { get; init; } = [];
    public int Codigo => codigo;
    public string? Error => error;

    public void Dispose()
    {
        // La conexión queda abierta y conserva la última llamada: sin esto, también su cuerpo, que ya no cuenta en el tope.
        if (ctx is not null) ctx.Request.Body = Stream.Null;
        lector.Devolver(Interlocked.Exchange(ref _reservado, 0));
    }
}

public static class EsperaPorConexion
{
    private const int Maximo = 128 * 1024;

    /// <summary>
    /// Lo que cada conexión puede tener recibido y sin leer. Por defecto Linux guarda hasta 6 MiB por conexión y Kestrel
    /// 1 MiB más, y todo cuenta en la memoria del pod: con 200 envíos grandes eran 385 MiB fuera del tope (AV-38). Con esto,
    /// lo demás espera en quien envía. Se fija antes de escuchar, y cada conexión lo hereda.
    /// </summary>
    public static IServiceCollection AddEsperaPorConexion(this IServiceCollection services) => services
        .Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBufferSize = Maximo)
        .Configure<SocketTransportOptions>(o => o.CreateBoundListenSocket = destino =>
        {
            var socket = SocketTransportOptions.CreateDefaultBoundListenSocket(destino);
            socket.ReceiveBufferSize = Maximo;
            return socket;
        });
}
