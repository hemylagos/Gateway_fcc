using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fcc.Gateway.Edge;

/// <summary>
/// Valida por separado cada fila de edge.inbound_connection y edge.plan_limit (ADR-021 D5): una fila mala se excluye
/// sola. Antes, un settings mal escrito de un negocio hacía fallar la recarga de todos (AV-20).
/// </summary>
public static partial class ConexionesEntrada
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,64}$")]
    private static partial Regex NombreDeEncabezado();

    /// <summary>La conexión, o el motivo por el que se excluye.</summary>
    public static (InboundConnection? Connection, string? Error) Build(string id, Guid tenantId, string strategy, string settingsJson,
        string[] secretRefs, string[] keyHashes, bool active, IReadOnlyDictionary<string, string> secrets)
    {
        InboundSettings s;
        try
        {
            s = JsonSerializer.Deserialize<InboundSettings>(settingsJson, Json) ?? new InboundSettings();
        }
        catch (JsonException ex)
        {
            return (null, "settings inválido: " + ex.Message);
        }

        // Los valores pueden venir null en el JSON aunque el tipo no lo admita.
        if (s.Header is null || !NombreDeEncabezado().IsMatch(s.Header))
            return (null, $"settings.header '{s.Header}' no es un nombre de encabezado válido");

        var secretos = secretRefs.Where(secrets.ContainsKey).Select(r => secrets[r]).Where(v => v.Length > 0).ToArray();
        if (strategy == "hmac")
        {
            if (!Es(s.Algorithm, "sha256", "sha1")) return (null, $"settings.algorithm '{s.Algorithm}' va como sha256 o sha1");
            if (!Es(s.Encoding, "hex", "base64")) return (null, $"settings.encoding '{s.Encoding}' va como hex o base64");
            if (s.Prefix is null) return (null, "settings.prefix no puede ser null");
            if (s.TimestampHeader is not null && !NombreDeEncabezado().IsMatch(s.TimestampHeader))
                return (null, $"settings.timestampHeader '{s.TimestampHeader}' no es un nombre de encabezado válido");
            if (s.ToleranceSeconds <= 0) return (null, "settings.toleranceSeconds debe ser mayor que 0");
            if (secretos.Length == 0) return (null, $"falta el secreto '{string.Join(", ", secretRefs)}'");
        }

        return (new InboundConnection(id, tenantId, strategy, s, secretos,
            keyHashes.Select(h => h.ToLowerInvariant()).ToArray(), active), null);
    }

    /// <summary>null si el límite sirve. Con una ventana de 0, calcularlo dividía entre cero en cada llamada.</summary>
    public static string? ErrorDeLimite(int permits, int windowSeconds) =>
        windowSeconds <= 0 ? "window_seconds debe ser mayor que 0: el plan queda sin este límite"
        : permits < 0 ? "permits no puede ser negativo: el plan queda sin este límite"
        : null;

    private static bool Es(string? valor, params string[] opciones) =>
        valor is not null && opciones.Contains(valor, StringComparer.OrdinalIgnoreCase);
}
