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
        FrozenDictionary<string, PlanLimit> limits)
    {
        Version = version;
        Tenants = tenants;
        ChannelBindings = channelBindings;
        Connections = connections;
        ApiKeys = apiKeys;
        Limits = limits;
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

    /// <summary>id_type de una cuenta: WABA en WhatsApp, página en Messenger, cuenta en Instagram.</summary>
    public const string Account = "account";
    /// <summary>id_type de un número de WhatsApp (phone_number_id).</summary>
    public const string PhoneNumber = "phone_number";

    public static string BindingKey(string channel, string idType, string externalId) => $"{channel}:{idType}:{externalId}";
    public static string LimitKey(string plan, string family) => $"{plan}:{family}";
}
