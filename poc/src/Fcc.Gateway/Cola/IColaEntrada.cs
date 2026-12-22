namespace Fcc.Gateway.Cola;

/// <summary>Un envío de Meta tal como llegó, más lo que el gateway ya calculó. El cuerpo no se toca: FCC revisa la firma otra vez.</summary>
public sealed record MensajeEntrada(
    Guid Id,
    byte[] Cuerpo,
    string? ContentType,
    IReadOnlyDictionary<string, string> Encabezados,
    string LlaveReparto,
    DateTimeOffset Llegada);

/// <summary>
/// Guardado durable de los webhooks de Meta antes de responder (CAMBIOS-GATEWAY-12). Es el único punto que cambia si en
/// AWS se usa otra cola.
/// </summary>
public interface IColaEntrada
{
    bool Conectada { get; }
    long Publicados { get; }
    long Rechazados { get; }

    /// <summary>true solo si la cola confirmó que lo guardó. No lanza: ante cualquier duda es false, y Meta reintenta.</summary>
    Task<bool> PublicarAsync(MensajeEntrada mensaje);
}
