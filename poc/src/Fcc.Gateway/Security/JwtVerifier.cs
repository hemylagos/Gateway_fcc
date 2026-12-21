using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Fcc.Gateway.Security;

/// <summary>
/// Valida el JWT de la API (SPEC-008 RF-02): firma, iss, aud, exp y nbf con 30 s de tolerancia,
/// y toma la empresa y la credencial de los claims.
/// Nombres de los claims (CAMBIOS-GATEWAY-9, 3.5):
///   Jwt:TenantClaim       -> claim con el GUID de la empresa. Por defecto tenant_id; FCC usa empresa_id.
///   Jwt:CredentialClaims  -> lista separada por comas; se usa el primero que exista. Por defecto client_id;
///                            para FCC, "client_id,sub" (sub es el GUID del agente).
/// Claves, en este orden:
///   Jwt:Authority      -> metadatos OIDC y JWKS de la identidad de FCC (SPEC-005), en caché con rotación.
///   Jwt:DevSigningKey  -> clave HS256 local, solo para desarrollo, mientras SPEC-005 no esté lista.
/// Sin ninguna de las dos, las rutas JWT responden 503 jwt_not_configured.
/// </summary>
public sealed class JwtVerifier
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly TokenValidationParameters? _parameters;
    private readonly ConfigurationManager<OpenIdConnectConfiguration>? _oidc;
    private readonly string? _metadataAddress;
    private readonly HttpDocumentRetriever? _retriever;
    private readonly ILogger<JwtVerifier> _logger;
    private volatile int _llaves;
    private volatile bool _stale;
    private DateTimeOffset? _ultimaRevisionBuena;
    private readonly string _tenantClaim;
    private readonly string[] _credentialClaims;

    /// <summary>Largo máximo de la credencial que se toma de un claim: va al registro de tráfico y a X-Fcc-Credential-Id.</summary>
    public const int MaxCredencial = 128;

    public JwtVerifier(IConfiguration configuration, ILogger<JwtVerifier> logger)
    {
        _logger = logger;
        _tenantClaim = string.IsNullOrWhiteSpace(configuration["Jwt:TenantClaim"]) ? "tenant_id" : configuration["Jwt:TenantClaim"]!.Trim();
        var credenciales = (configuration["Jwt:CredentialClaims"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _credentialClaims = credenciales.Length > 0 ? credenciales : ["client_id"];
        var issuer = configuration["Jwt:Issuer"];
        var audience = configuration["Jwt:Audience"];
        var authority = configuration["Jwt:Authority"];
        var devKey = configuration["Jwt:DevSigningKey"];

        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience)
            || (string.IsNullOrWhiteSpace(authority) && string.IsNullOrWhiteSpace(devKey)))
        {
            logger.LogWarning("JWT sin configurar (Jwt:Issuer, Jwt:Audience y Jwt:Authority o Jwt:DevSigningKey): las rutas JWT responderán 503");
            return;
        }

        _parameters = new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,       // alg=none se rechaza
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        if (!string.IsNullOrWhiteSpace(authority))
        {
            _metadataAddress = authority.TrimEnd('/') + "/.well-known/openid-configuration";
            _retriever = new HttpDocumentRetriever { RequireHttps = authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase) };
            _oidc = new ConfigurationManager<OpenIdConnectConfiguration>(
                _metadataAddress, new OpenIdConnectConfigurationRetriever(), _retriever);
            _parameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256];
            logger.LogInformation("JWT con claves de {Authority}", authority);
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(devKey!);
            if (bytes.Length < 32) throw new InvalidOperationException("Jwt:DevSigningKey debe tener al menos 32 bytes");
            _parameters.IssuerSigningKey = new SymmetricSecurityKey(bytes);
            _parameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
            logger.LogWarning("JWT con clave de DESARROLLO (Jwt:DevSigningKey). No usar en producción");
        }
    }

    public bool Configured => _parameters is not null;

    /// <summary>true si las llaves vienen de Jwt:Authority (JWKS); false con la llave de desarrollo o sin JWT.</summary>
    public bool UsaJwks => _oidc is not null;

    /// <summary>Cuántas llaves tiene cargadas del JWKS. Con 0 y UsaJwks, /readyz responde 503 jwks_unavailable (FCC-07).</summary>
    public int LlavesJwks => _llaves;

    /// <summary>true si ya tenía llaves y la última revisión del JWKS falló: sigue con las que tiene.</summary>
    public bool JwksStale => _stale;

    public DateTimeOffset? UltimaRevisionBuena => _ultimaRevisionBuena;

    /// <summary>
    /// Pide los metadatos y el JWKS al servidor de identidad (CAMBIOS-GATEWAY-8, 3.7). Lo llama JwksMonitor cada cierto tiempo.
    /// Si falla y ya había llaves, se queda con ellas y marca JwksStale; la validación de tokens sigue con su caché.
    /// Devuelve true si la revisión salió bien.
    /// </summary>
    public async Task<bool> RevisarJwksAsync(CancellationToken ct)
    {
        if (_metadataAddress is null || _retriever is null) return true;
        try
        {
            var config = await OpenIdConnectConfigurationRetriever.GetAsync(_metadataAddress, _retriever, ct);
            if (config.SigningKeys.Count == 0) throw new InvalidOperationException("el JWKS no tiene llaves");
            if (_stale || _llaves == 0)
                _logger.LogInformation("JWKS disponible: {Llaves} llaves de {Address}", config.SigningKeys.Count, _metadataAddress);
            _llaves = config.SigningKeys.Count;
            _stale = false;
            _ultimaRevisionBuena = DateTimeOffset.UtcNow;
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (_llaves > 0)
            {
                if (!_stale) _logger.LogWarning("JWKS no disponible ({Error}); se siguen usando las {Llaves} llaves cargadas", ex.Message, _llaves);
                _stale = true;
            }
            else
            {
                _logger.LogWarning("JWKS no disponible ({Error}): sin llaves, /readyz responde 503", ex.Message);
            }
            return false;
        }
    }

    /// <summary>Valida "Authorization: Bearer ...". Devuelve el tenant y la credencial, o el error.</summary>
    public async Task<Verification> VerifyAsync(string? authorization, CancellationToken ct)
    {
        if (_parameters is null) return Verification.Fail(503, "jwt_not_configured");

        if (string.IsNullOrEmpty(authorization) || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Verification.Fail(401, "missing_credentials");

        var parameters = _parameters;
        if (_oidc is not null)
        {
            try
            {
                var config = await _oidc.GetConfigurationAsync(ct);
                parameters = _parameters.Clone();
                parameters.IssuerSigningKeys = config.SigningKeys;
            }
            catch (Exception)
            {
                return Verification.Fail(503, "jwks_unavailable");
            }
        }

        var token = authorization["Bearer ".Length..].Trim();
        var result = await _handler.ValidateTokenAsync(token, parameters);

        // Llave desconocida: puede ser una rotación en el servidor de identidad.
        // Se piden las llaves de nuevo y se reintenta una sola vez.
        if (_oidc is not null && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            try
            {
                _oidc.RequestRefresh();
                parameters.IssuerSigningKeys = (await _oidc.GetConfigurationAsync(ct)).SigningKeys;
            }
            catch (Exception)
            {
                return Verification.Fail(503, "jwks_unavailable");
            }
            result = await _handler.ValidateTokenAsync(token, parameters);
        }

        if (!result.IsValid)
            return Verification.Fail(401, result.Exception is SecurityTokenExpiredException ? "token_expired" : "invalid_token");

        // Token sin el claim de la empresa (p. ej. el superadmin de FCC, que no lleva empresa_id): 401 missing_tenant.
        if (!result.Claims.TryGetValue(_tenantClaim, out var t) || t is not string ts || !Guid.TryParse(ts, out var tenantId))
            return Verification.Fail(401, "missing_tenant");

        return new Verification(0, tenantId, $"jwt:{Credencial(result.Claims) ?? "sin-client-id"}");
    }

    /// <summary>
    /// El primer claim de Jwt:CredentialClaims con un valor usable: texto (o número) de 1 a 128 caracteres visibles ASCII.
    /// Los vacíos, muy largos o con otros caracteres se saltan, porque el valor va a un encabezado y al registro de tráfico.
    /// </summary>
    private string? Credencial(IDictionary<string, object> claims)
    {
        foreach (var nombre in _credentialClaims)
        {
            if (!claims.TryGetValue(nombre, out var v)) continue;
            var texto = v switch
            {
                string s => s,
                int or long or decimal or double => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
            if (texto is { Length: > 0 and <= MaxCredencial } && texto.All(ch => ch is > ' ' and <= '~'))
                return texto;
        }
        return null;
    }
}
