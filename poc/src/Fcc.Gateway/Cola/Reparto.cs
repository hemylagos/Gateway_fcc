using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Fcc.Gateway.Cola;

/// <summary>
/// En qué cola va cada envío: los de un mismo cliente van siempre a la misma, para que lleguen en orden.
/// El remitente solo se usa para esto. No se registra ni se guarda aparte.
/// </summary>
public static class Reparto
{
    /// <summary>Hash estable entre procesos y réplicas (string.GetHashCode cambia en cada proceso).</summary>
    public static int Cola(string llave, int colas)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(llave), hash);
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % (uint)colas);
    }

    /// <summary>
    /// "número o página|cliente" del primer cliente que traiga el envío. Los estados de entrega también traen al cliente:
    /// así no caen todos los de un negocio en una sola cola. Sin cliente, solo el número o la página.
    /// </summary>
    public static string Llave(byte[] cuerpo)
    {
        string? canal = null;
        try
        {
            using var doc = JsonDocument.Parse(cuerpo);
            foreach (var entrada in Lista(doc.RootElement, "entry"))
            {
                var cuenta = Texto(entrada, "id");
                canal ??= cuenta;

                // WhatsApp
                foreach (var cambio in Lista(entrada, "changes"))
                {
                    if (!Objeto(cambio, "value", out var valor)) continue;
                    var numero = Objeto(valor, "metadata", out var meta) ? Texto(meta, "phone_number_id") : null;
                    if (numero is not null && canal == cuenta) canal = numero;
                    foreach (var m in Lista(valor, "messages"))
                        if ((Texto(m, "from") ?? Texto(m, "from_user_id")) is { } de) return $"{numero ?? cuenta}|{de}";
                    foreach (var s in Lista(valor, "statuses"))
                        if ((Texto(s, "recipient_id") ?? Texto(s, "recipient_user_id")) is { } para) return $"{numero ?? cuenta}|{para}";
                }

                // Messenger e Instagram: en un eco del propio negocio, el cliente es quien recibe.
                foreach (var m in Lista(entrada, "messaging"))
                {
                    var de = Objeto(m, "sender", out var s) ? Texto(s, "id") : null;
                    var para = Objeto(m, "recipient", out var r) ? Texto(r, "id") : null;
                    if ((de == cuenta ? para : de) is { } cliente) return $"{cuenta}|{cliente}";
                }
            }
        }
        catch (JsonException)
        {
            // No pasa: la firma y el JSON ya se revisaron. Si pasara, el envío se guarda igual.
        }
        return canal ?? "";
    }

    private static IEnumerable<JsonElement> Lista(JsonElement e, string nombre) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nombre, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray() : [];

    private static bool Objeto(JsonElement e, string nombre, out JsonElement valor)
    {
        valor = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nombre, out valor) && valor.ValueKind == JsonValueKind.Object;
    }

    private static string? Texto(JsonElement e, string nombre) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nombre, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
        && v.ToString() is { Length: > 0 } t ? t : null;
}
