using System.Text;
using RabbitMQ.Client;

namespace Fcc.Gateway.Entrega;

/// <summary>Lectura y copia de los mensajes de RabbitMQ que usan el worker y el reenvío.</summary>
public static class Mensajes
{
    public const string Fallidos = "fcc.entrada.fallidos";

    public static string Cola(int i) => $"fcc.entrada.{i}";

    public static string? Texto(IReadOnlyBasicProperties p, string nombre) =>
        p.Headers is { } h && h.TryGetValue(nombre, out var v) ? v is byte[] b ? Encoding.UTF8.GetString(b) : v?.ToString() : null;

    public static long? Numero(IReadOnlyBasicProperties p, string nombre) => long.TryParse(Texto(p, nombre), out var n) ? n : null;

    /// <summary>A FCC solo van los encabezados que escribió el gateway, la firma de Meta y la traza.</summary>
    private static bool VaAFcc(string nombre) =>
        nombre.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)
        || nombre.Equals("X-Hub-Signature-256", StringComparison.OrdinalIgnoreCase)
        || nombre.Equals("traceparent", StringComparison.OrdinalIgnoreCase);

    /// <summary>null si no trae una ruta de webhook: ese mensaje no lo escribió el gateway.</summary>
    public static MensajeCola? Leer(IReadOnlyBasicProperties p, byte[] cuerpo) =>
        Texto(p, "x-ruta") is { } ruta && ruta.StartsWith("/webhooks/", StringComparison.OrdinalIgnoreCase)
            ? new(p.MessageId ?? "", ruta, p.ContentType,
                (p.Headers ?? new Dictionary<string, object?>()).Keys.Where(VaAFcc).ToDictionary(k => k, k => Texto(p, k) ?? ""), cuerpo)
            : null;

    /// <summary>El mismo mensaje sin lo que agregó RabbitMQ ni los datos de un fallo anterior.</summary>
    public static BasicProperties Copiar(IReadOnlyBasicProperties p) => new()
    {
        MessageId = p.MessageId,
        DeliveryMode = DeliveryModes.Persistent,
        ContentType = p.ContentType,
        Timestamp = p.Timestamp,
        Headers = (p.Headers ?? new Dictionary<string, object?>())
            .Where(h => VaAFcc(h.Key) || h.Key is "x-ruta" or "x-llegada-ms")
            .ToDictionary(h => h.Key, h => h.Value),
    };
}
