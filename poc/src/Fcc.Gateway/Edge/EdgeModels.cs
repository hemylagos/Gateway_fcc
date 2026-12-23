using System.Text.Json.Serialization;
using System.Collections.Frozen;

namespace Fcc.Gateway.Edge;

/// <summary>Estado de un tenant visto por el gateway (tabla edge.tenant_edge).</summary>
public sealed record TenantEdge(Guid TenantId, string PlanCode, string Status)
{
    public bool IsActive => Status == "active";
}

/// <summary>Conexión entrante configurable (tabla edge.inbound_connection). ADR-021 D10.</summary>
public sealed record InboundConnection(
    string ConnectionId,
    Guid TenantId,
    string Strategy,                // api_key | hmac
    InboundSettings Settings,
    string[] Secrets,               // secretos HMAC ya resueltos (en producción: Secrets Manager)
    string[] KeyHashes,             // SHA-256 hex de API keys activas
    bool Active);

public sealed record InboundSettings
{
    public string Header { get; init; } = "X-Signature";
    public string Algorithm { get; init; } = "sha256";     // sha256 | sha1
    public string Encoding { get; init; } = "hex";         // hex | base64
    public string Prefix { get; init; } = "";              // p. ej. "sha256="
    public string? TimestampHeader { get; init; }          // si existe, se firma "{ts}.{cuerpo}"
    public int ToleranceSeconds { get; init; } = 300;
}

/// <summary>API key para la API pública (tabla edge.api_key).</summary>
public sealed record ApiCredential(string KeyHash, Guid TenantId, string CredentialId);

public sealed record PlanLimit(int Permits, int WindowSeconds, bool CaptureBody);

/// <summary>
/// Conexión de salida de un negocio hacia su sistema, p. ej. su ERP (tabla edge.outbound_connection, ADR-021 D6).
/// El secreto ya viene resuelto; en producción sale de Secrets Manager.
/// </summary>
public sealed record OutboundConnection(
    Guid TenantId,
    string Conexion,
    Uri BaseUrl,
    string AuthStrategy,            // api_key | bearer | basic | none | oauth2_cc | hmac
    string AuthHeader,              // api_key y hmac
    string? Secret,                 // en oauth2_cc, el client_secret
    string[] AllowedHosts,
    int TimeoutMs,
    IReadOnlyDictionary<string, int> ContractTimeouts,
    bool EsSistemaPrueba,
    OAuth2Settings? OAuth2 = null,  // solo oauth2_cc
    HmacSettings? Hmac = null,      // solo hmac
    bool ReconoceIdempotencia = false);   // su sistema descarta un repetido por su Idempotency-Key

/// <summary>oauth2_cc: dónde y con qué se pide el token. El client_secret es OutboundConnection.Secret.</summary>
public sealed record OAuth2Settings(Uri TokenUrl, string ClientId, string? Scope, bool SecretEnFormulario);

/// <summary>hmac: Header lleva Prefix + hex(HMAC-SHA256(secreto, timestamp + "." + cuerpo)); TimestampHeader, el timestamp.</summary>
public sealed record HmacSettings(string Header, string TimestampHeader, string Prefix);

/// <summary>auth_settings de edge.outbound_connection, tal como vienen en el JSON. Nunca trae el secreto.</summary>
public sealed record OutboundAuthSettings
{
    [JsonPropertyName("header")] public string? Header { get; init; }
    [JsonPropertyName("token_url")] public string? TokenUrl { get; init; }
    [JsonPropertyName("client_id")] public string? ClientId { get; init; }
    [JsonPropertyName("scope")] public string? Scope { get; init; }
    [JsonPropertyName("client_auth")] public string? ClientAuth { get; init; }      // basic (por defecto) | post
    [JsonPropertyName("timestamp_header")] public string? TimestampHeader { get; init; }
    [JsonPropertyName("prefix")] public string? Prefix { get; init; }
}

/// <summary>Clave con la que FCC llama a la salida (tabla edge.service_credential).</summary>
public sealed record ServiceCredential(string CredentialId, string KeyHash, string Scope);

/// <summary>Ruta o cluster excluido por validación (ADR-021 D5: validación por elemento).</summary>
public sealed record ExcludedItem(string Kind, string Id, string Error);

/// <summary>
/// Foto inmutable de los datos de clientes. Se reemplaza de una sola vez en cada recarga (RF-09):
/// dar de alta un cliente nunca toca la configuración de rutas de YARP.
/// </summary>
public sealed class EdgeData
{
    public static readonly EdgeData Empty = new(
        0,
        FrozenDictionary<Guid, TenantEdge>.Empty,
        FrozenDictionary<string, Guid>.Empty,
        FrozenDictionary<string, InboundConnection>.Empty,
        FrozenDictionary<string, ApiCredential>.Empty,
        FrozenDictionary<string, PlanLimit>.Empty);

    public EdgeData(
        long version,
        FrozenDictionary<Guid, TenantEdge> tenants,
        FrozenDictionary<string, Guid> channelBindings,
        FrozenDictionary<string, InboundConnection> connections,
        FrozenDictionary<string, ApiCredential> apiKeys,
        FrozenDictionary<string, PlanLimit> limits,
        FrozenDictionary<string, OutboundConnection>? outbound = null,
        FrozenDictionary<string, ServiceCredential>? serviceKeys = null,
        FrozenSet<string>? outboundInvalidas = null)
    {
        Version = version;
        Tenants = tenants;
        ChannelBindings = channelBindings;
        Connections = connections;
        ApiKeys = apiKeys;
        Limits = limits;
        Outbound = outbound ?? FrozenDictionary<string, OutboundConnection>.Empty;
        ServiceKeys = serviceKeys ?? FrozenDictionary<string, ServiceCredential>.Empty;
        OutboundInvalidas = outboundInvalidas ?? FrozenSet<string>.Empty;
    }

    public long Version { get; }
    public FrozenDictionary<Guid, TenantEdge> Tenants { get; }
    /// <summary>Clave: "{canal}:{id_type}:{external_id}", p. ej. "whatsapp:phone_number:106540352242922".</summary>
    public FrozenDictionary<string, Guid> ChannelBindings { get; }
    public FrozenDictionary<string, InboundConnection> Connections { get; }
    /// <summary>Clave: hash SHA-256 hex de la API key.</summary>
    public FrozenDictionary<string, ApiCredential> ApiKeys { get; }
    /// <summary>Clave: "{plan}:{familia}".</summary>
    public FrozenDictionary<string, PlanLimit> Limits { get; }
    /// <summary>Solo con el rol de salida. Clave: "{tenant_id}:{conexion}".</summary>
    public FrozenDictionary<string, OutboundConnection> Outbound { get; }
    /// <summary>Solo con el rol de salida. Clave: hash SHA-256 hex de la clave de servicio.</summary>
    public FrozenDictionary<string, ServiceCredential> ServiceKeys { get; }
    /// <summary>
    /// Conexiones de salida activas pero mal configuradas, p. ej. sin credencial: 409 invalid_connection. Misma clave que
    /// Outbound. Va en la misma foto: con state.Excluded, una llamada en plena recarga podía ver una lista de otra versión.
    /// </summary>
    public FrozenSet<string> OutboundInvalidas { get; }

    /// <summary>id_type de una cuenta: WABA en WhatsApp, página en Messenger, cuenta en Instagram.</summary>
    public const string Account = "account";
    /// <summary>id_type de un número de WhatsApp (phone_number_id).</summary>
    public const string PhoneNumber = "phone_number";

    public static string BindingKey(string channel, string idType, string externalId) => $"{channel}:{idType}:{externalId}";
    public static string LimitKey(string plan, string family) => $"{plan}:{family}";
    public static string OutboundKey(Guid tenantId, string conexion) => $"{tenantId}:{conexion}";
}
