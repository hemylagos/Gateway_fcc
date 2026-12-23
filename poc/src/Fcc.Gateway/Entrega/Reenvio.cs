using Fcc.Gateway.Cola;
using RabbitMQ.Client;

namespace Fcc.Gateway.Entrega;

/// <summary>
/// Rol reenvio: lo corre reenviar-fallidos.ps1 y termina. Muestra los mensajes fallidos por negocio y motivo, sin el
/// contenido, y con Reenvio:Confirmar=true los devuelve a su cola. Usa el usuario fcc_cola_admin.
/// </summary>
public static class Reenvio
{
    public static async Task<int> EjecutarAsync(ColaOptions cola, bool confirmar)
    {
        var fabrica = new ConnectionFactory
        {
            HostName = cola.Host, Port = cola.Puerto, UserName = cola.Usuario, Password = cola.Clave,
            ClientProvidedName = "fcc-gateway-reenvio", RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
        };
        try
        {
            await using var conexion = await fabrica.CreateConnectionAsync();
            await using var canal = await conexion.CreateChannelAsync(new CreateChannelOptions(true, true));
            var total = (await canal.QueueDeclarePassiveAsync(Mensajes.Fallidos)).MessageCount;
            if (total == 0)
            {
                Console.WriteLine("No hay mensajes fallidos.");
                return 0;
            }
            return confirmar ? await ReenviarAsync(canal, total) : await MostrarAsync(canal, total);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No se pudo completar: {ex.GetType().Name}. Los mensajes que no se reenviaron siguen en fallidos.");
            return 1;
        }
    }

    private static async Task<int> MostrarAsync(IChannel canal, uint total)
    {
        var grupos = new SortedDictionary<string, (int Cantidad, long Primero, long Ultimo)>(StringComparer.Ordinal);
        ulong ultimo = 0;
        for (var i = 0u; i < total && await canal.BasicGetAsync(Mensajes.Fallidos, autoAck: false) is { } m; i++)
        {
            ultimo = m.DeliveryTag;
            var p = m.BasicProperties;
            var motivo = Mensajes.Texto(p, "x-motivo") ?? Mensajes.Texto(p, "x-first-death-reason") ?? "desconocido";
            var codigo = Mensajes.Numero(p, "x-codigo") is > 0 and var c ? $" ({c})" : "";
            var clave = $"{Mensajes.Texto(p, "X-Fcc-Tenant-Id") ?? "sin negocio",-38} {motivo + codigo,-24}";
            var ms = Mensajes.Numero(p, "x-fallo-ms") ?? p.Timestamp.UnixTime * 1000;
            var g = grupos.GetValueOrDefault(clave, (0, long.MaxValue, 0));
            grupos[clave] = (g.Item1 + 1, Math.Min(g.Item2, ms), Math.Max(g.Item3, ms));
        }
        if (ultimo > 0) await canal.BasicNackAsync(ultimo, multiple: true, requeue: true);     // todos vuelven

        Console.WriteLine($"Mensajes fallidos: {total}");
        Console.WriteLine();
        Console.WriteLine($"{"Negocio",-38} {"Motivo (código)",-24} {"Cantidad",8}  Primero y último (UTC)");
        foreach (var (clave, g) in grupos)
            Console.WriteLine($"{clave} {g.Cantidad,8}  {Fecha(g.Primero)} a {Fecha(g.Ultimo)}");
        return 0;
    }

    private static async Task<int> ReenviarAsync(IChannel canal, uint total)
    {
        var enviados = 0;
        // Solo los que había al empezar: si uno vuelve a fallar, no se repite sin fin.
        for (var i = 0u; i < total && await canal.BasicGetAsync(Mensajes.Fallidos, autoAck: false) is { } m; i++)
        {
            var props = Mensajes.Copiar(m.BasicProperties);
            props.Headers!["x-reenviado-ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await canal.BasicPublishAsync(ColaRabbit.Exchange, m.RoutingKey, mandatory: true, props, m.Body, limite.Token);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Reenviados: {enviados} de {total}. RabbitMQ no aceptó el siguiente ({ex.GetType().Name}); los demás siguen en fallidos.");
                return 1;
            }
            await canal.BasicAckAsync(m.DeliveryTag, multiple: false);     // después de confirmar que quedó en su cola
            enviados++;
        }
        Console.WriteLine($"Reenviados: {enviados} de {total}.");
        return 0;
    }

    private static string Fecha(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd HH:mm");
}
