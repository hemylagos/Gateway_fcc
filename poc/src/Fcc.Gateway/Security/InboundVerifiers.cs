using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fcc.Gateway.Edge;

namespace Fcc.Gateway.Security;

/// <summary>Resultado de identificar y verificar una llamada entrante.</summary>
public sealed record Verification(
    int StatusCode,                 // 0 = sigue; otro = responder ya con ese código
    Guid? TenantId = null,
    string? CredentialId = null,
    string? TenantMarker = null,    // "multi" | "orphan"
    string? Error = null)
{
    public bool Continue => StatusCode == 0;
    public static Verification Fail(int status, string error) => new(status, Error: error);
}

/// <summary>
/// Estrategias de verificación de entrada (ADR-021 D3 y D10). Ninguna tiene lógica de un cliente concreto:
/// todo lo variable sale de la configuración de la conexión.
/// </summary>
public static class InboundVerifiers
{
    /// <summary>
    /// Webhook de Meta: firma X-Hub-Signature-256 con el app secret y resolución del tenant.
    /// WhatsApp: por número (value.metadata.phone_number_id); por WABA (entry[].id) solo si el evento no trae número.
    /// Messenger e Instagram: por entry[].id (página o cuenta).
    /// </summary>
    public static Verification Meta(byte[] body, string? signatureHeader, string appSecret, EdgeData data)
    {
        if (string.IsNullOrEmpty(appSecret)) return Verification.Fail(500, "missing_app_secret");

        if (string.IsNullOrEmpty(signatureHeader) || !signatureHeader.StartsWith("sha256=", StringComparison.Ordinal))
            return Verification.Fail(401, "invalid_signature");

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        if (!FixedTimeEqualsHex(expected, signatureHeader["sha256=".Length..]))
            return Verification.Fail(401, "invalid_signature");

        // Solo se leen los campos mínimos para resolver el tenant: object, entry[].id y el phone_number_id.
        string? obj;
        List<(string EntryId, List<string> PhoneIds)> entryIds = [];
        try
        {
            using var doc = JsonDocument.Parse(body);
            obj = doc.RootElement.TryGetProperty("object", out var o) ? o.GetString() : null;
            if (doc.RootElement.TryGetProperty("entry", out var entries) && entries.ValueKind == JsonValueKind.Array)
                foreach (var e in entries.EnumerateArray())
                {
                    if (!e.TryGetProperty("id", out var id)) continue;
                    var phones = new List<string>();
                    if (e.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
                        foreach (var ch in changes.EnumerateArray())
                            if (ch.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object
                                && v.TryGetProperty("metadata", out var md) && md.ValueKind == JsonValueKind.Object
                                && md.TryGetProperty("phone_number_id", out var pn))
                                phones.Add(pn.ToString());
                    entryIds.Add((id.ToString(), phones.Distinct().ToList()));
                }
        }
        // JSON válido pero con otra forma ([] o entry: [5]): también es 400, no 500.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Verification.Fail(400, "invalid_json");
        }

        var channel = obj switch
        {
            "whatsapp_business_account" => "whatsapp",
            "page" => "messenger",
            "instagram" => "instagram",
            _ => null,
        };
        if (channel is null || entryIds.Count == 0)
            return Verification.Fail(400, "unknown_meta_object");

        // Claves a resolver: en WhatsApp, cada número del evento; si el evento no trae número, su WABA.
        var keys = new List<string>();
        foreach (var (entryId, phones) in entryIds)
        {
            if (channel == "whatsapp" && phones.Count > 0)
                keys.AddRange(phones.Select(p => EdgeData.BindingKey(channel, EdgeData.PhoneNumber, p)));
            else
                keys.Add(EdgeData.BindingKey(channel, EdgeData.Account, entryId));
        }

        var tenantIds = new HashSet<Guid>();
        var orphan = false;
        string? firstKey = null;
        foreach (var key in keys)
        {
            if (data.ChannelBindings.TryGetValue(key, out var t)) { tenantIds.Add(t); firstKey ??= key; }
            else orphan = true;
        }

        // Canal sin vínculo: 200 para que Meta no reintente, no se reenvía, se alerta (SPEC-008 RF-03.5).
        if (tenantIds.Count == 0)
            return new Verification(200, TenantMarker: "orphan", Error: "orphan_channel");

        if (tenantIds.Count > 1)
            return new Verification(0, TenantMarker: orphan ? "multi+orphan" : "multi");

        return new Verification(0, TenantId: tenantIds.First(), CredentialId: firstKey,
            TenantMarker: orphan ? "orphan_partial" : null);
    }

    /// <summary>API pública con API key en X-Api-Key (en producción, además JWT de la identidad de FCC).</summary>
    public static Verification ApiKey(string? key, EdgeData data)
    {
        if (string.IsNullOrEmpty(key)) return Verification.Fail(401, "missing_credentials");
        var hash = Sha256Hex(key);
        return data.ApiKeys.TryGetValue(hash, out var cred)
            ? new Verification(0, cred.TenantId, cred.CredentialId)
            : Verification.Fail(401, "invalid_credentials");
    }

    /// <summary>Webhook de un sistema del cliente en /hooks/{connectionId}, con su estrategia configurada.</summary>
    public static Verification Connection(
        string? connectionId, byte[] body, IHeaderDictionary headers, EdgeData data, DateTimeOffset now)
    {
        if (connectionId is null || !data.Connections.TryGetValue(connectionId, out var c) || !c.Active)
            return Verification.Fail(404, "unknown_connection");

        return c.Strategy switch
        {
            "api_key" => ConnectionApiKey(c, headers),
            "hmac" => ConnectionHmac(c, body, headers, now),
            _ => Verification.Fail(500, "unsupported_strategy"),
        };
    }

    private static Verification ConnectionApiKey(InboundConnection c, IHeaderDictionary headers)
    {
        var key = headers[c.Settings.Header].ToString();
        if (string.IsNullOrEmpty(key)) return Verification.Fail(401, "missing_credentials");

        var hash = Encoding.ASCII.GetBytes(Sha256Hex(key));
        // Se recorren todas las claves activas (rotación sin corte) en tiempo constante.
        var match = false;
        foreach (var candidate in c.KeyHashes)
            match |= CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(candidate));

        return match
            ? new Verification(0, c.TenantId, $"conn:{c.ConnectionId}")
            : Verification.Fail(401, "invalid_credentials");
    }

    private static Verification ConnectionHmac(InboundConnection c, byte[] body, IHeaderDictionary headers, DateTimeOffset now)
    {
        var s = c.Settings;
        var provided = headers[s.Header].ToString();
        if (string.IsNullOrEmpty(provided)) return Verification.Fail(401, "invalid_signature");
        if (s.Prefix.Length > 0)
        {
            if (!provided.StartsWith(s.Prefix, StringComparison.Ordinal)) return Verification.Fail(401, "invalid_signature");
            provided = provided[s.Prefix.Length..];
        }

        var signed = body;
        if (s.TimestampHeader is not null)
        {
            var tsText = headers[s.TimestampHeader].ToString();
            if (!long.TryParse(tsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ts)
                || Math.Abs(now.ToUnixTimeSeconds() - ts) > s.ToleranceSeconds)
                return Verification.Fail(401, "stale_timestamp");
            signed = [.. Encoding.UTF8.GetBytes($"{tsText}."), .. body];
        }

        foreach (var secret in c.Secrets)
        {
            var key = Encoding.UTF8.GetBytes(secret);
            var mac = s.Algorithm.Equals("sha1", StringComparison.OrdinalIgnoreCase)
                ? HMACSHA1.HashData(key, signed)
                : HMACSHA256.HashData(key, signed);

            var ok = s.Encoding.Equals("base64", StringComparison.OrdinalIgnoreCase)
                ? FixedTimeEqualsBase64(mac, provided)
                : FixedTimeEqualsHex(mac, provided);
            if (ok) return new Verification(0, c.TenantId, $"conn:{c.ConnectionId}");
        }

        return Verification.Fail(401, "invalid_signature");
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool FixedTimeEqualsHex(byte[] expected, string providedHex)
    {
        try { return CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(providedHex)); }
        catch (FormatException) { return false; }
    }

    private static bool FixedTimeEqualsBase64(byte[] expected, string providedB64)
    {
        try { return CryptographicOperations.FixedTimeEquals(expected, Convert.FromBase64String(providedB64)); }
        catch (FormatException) { return false; }
    }
}
