using System.Text;
using Fcc.Gateway.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Fcc.Gateway.Tests;

/// <summary>JWT con clave de desarrollo (SPEC-008 CA-05 y CA-06).</summary>
public class JwtTests
{
    private const string Issuer = "emisor-prueba";
    private const string Audience = "fcc";
    private const string DevKey = "clave-de-desarrollo-solo-para-pruebas-0123456789";   // 32 caracteres o más
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly JwtVerifier Verifier = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Jwt:Issuer"] = Issuer, ["Jwt:Audience"] = Audience, ["Jwt:DevSigningKey"] = DevKey,
    }).Build(), NullLogger<JwtVerifier>.Instance);

    private static string Token(
        string issuer = Issuer, bool withTenant = true, DateTime? expires = null, DateTime? notBefore = null)
    {
        var claims = new Dictionary<string, object> { ["client_id"] = "consola-A" };
        if (withTenant) claims["tenant_id"] = A.ToString();

        var exp = expires ?? DateTime.UtcNow.AddMinutes(5);
        // NotBefore e IssuedAt antes del vencimiento: si no, la librería lo rechaza por otro motivo (PRU-01).
        var nbf = notBefore ?? (exp < DateTime.UtcNow ? exp.AddMinutes(-10) : DateTime.UtcNow.AddMinutes(-1));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = Audience, Expires = exp, NotBefore = nbf, IssuedAt = nbf,
            Claims = claims,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(DevKey)), SecurityAlgorithms.HmacSha256),
        });
    }

    private static Task<Verification> Verify(string? authorization) => Verifier.VerifyAsync(authorization, default);

    private static async Task AssertFails(string? authorization, string error)
    {
        var r = await Verify(authorization);
        Assert.Equal(401, r.StatusCode);
        Assert.Equal(error, r.Error);
    }

    [Fact]
    public async Task Token_valido_con_tenant_id_sigue_con_esa_empresa()
    {
        var r = await Verify("Bearer " + Token());
        Assert.True(r.Continue, r.Error);
        Assert.Equal(A, r.TenantId);
        Assert.Equal("jwt:consola-A", r.CredentialId);
    }

    [Fact]
    public Task Token_vencido_da_401_token_expired() =>
        AssertFails("Bearer " + Token(expires: DateTime.UtcNow.AddMinutes(-5)), "token_expired");

    [Fact]
    public Task Token_de_otro_emisor_da_401_invalid_token() =>
        AssertFails("Bearer " + Token(issuer: "otro-emisor"), "invalid_token");

    [Fact]
    public Task Token_sin_tenant_id_da_401_missing_tenant() =>
        AssertFails("Bearer " + Token(withTenant: false), "missing_tenant");

    [Fact]
    public Task Token_sin_firma_alg_none_da_401()
    {
        // JsonWebTokenHandler no fabrica tokens sin firma: se arma a mano.
        static string B64(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var token = B64("""{"alg":"none","typ":"JWT"}""") + "."
            + B64($$"""{"iss":"{{Issuer}}","aud":"{{Audience}}","exp":{{exp}},"tenant_id":"{{A}}"}""") + ".";
        return AssertFails("Bearer " + token, "invalid_token");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic dXN1YXJpbzpjbGF2ZQ==")]
    public Task Sin_el_prefijo_Bearer_da_401_missing_credentials(string? authorization) =>
        AssertFails(authorization, "missing_credentials");

    [Fact]
    public Task Token_valido_sin_el_prefijo_Bearer_da_401_missing_credentials() =>
        AssertFails(Token(), "missing_credentials");

    // ---- Nombres de los claims configurables (CAMBIOS-GATEWAY-9, 3.5): el token de FCC trae empresa_id y sub ----

    private static readonly Guid Agente = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static JwtVerifier ConClaims(string? tenantClaim = null, string? credentialClaims = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = Issuer, ["Jwt:Audience"] = Audience, ["Jwt:DevSigningKey"] = DevKey,
            ["Jwt:TenantClaim"] = tenantClaim, ["Jwt:CredentialClaims"] = credentialClaims,
        }).Build(), NullLogger<JwtVerifier>.Instance);

    /// <summary>Token firmado con los claims que se pasen, y nada más.</summary>
    private static string TokenCon(Dictionary<string, object> claims) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer, Audience = Audience, Expires = DateTime.UtcNow.AddMinutes(5),
            NotBefore = DateTime.UtcNow.AddMinutes(-1), IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            Claims = claims,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(DevKey)), SecurityAlgorithms.HmacSha256),
        });

    /// <summary>Como el token de un agente de FCC: empresa_id, sub, name y rol; sin client_id.</summary>
    private static Dictionary<string, object> ClaimsDeFcc() => new()
    {
        ["empresa_id"] = A.ToString(), ["sub"] = Agente.ToString(), ["name"] = "Agente Uno", ["rol"] = "agente",
    };

    private static Task<Verification> VerifyCon(JwtVerifier v, Dictionary<string, object> claims) =>
        v.VerifyAsync("Bearer " + TokenCon(claims), default);

    [Fact]
    public async Task Con_TenantClaim_empresa_id_toma_la_empresa_de_ese_claim()
    {
        var r = await VerifyCon(ConClaims("empresa_id"), ClaimsDeFcc());
        Assert.True(r.Continue, r.Error);
        Assert.Equal(A, r.TenantId);
    }

    [Fact]
    public async Task Con_TenantClaim_empresa_id_un_token_con_solo_tenant_id_da_missing_tenant()
    {
        var r = await VerifyCon(ConClaims("empresa_id"), new() { ["tenant_id"] = A.ToString(), ["client_id"] = "consola-A" });
        Assert.Equal(401, r.StatusCode);
        Assert.Equal("missing_tenant", r.Error);
    }

    [Theory]
    [InlineData("farmacia-demo")]
    [InlineData("12345")]
    [InlineData("")]
    public async Task Con_TenantClaim_empresa_id_que_no_es_GUID_da_missing_tenant(string empresa)
    {
        var claims = ClaimsDeFcc();
        claims["empresa_id"] = empresa;
        var r = await VerifyCon(ConClaims("empresa_id"), claims);
        Assert.Equal(401, r.StatusCode);
        Assert.Equal("missing_tenant", r.Error);
    }

    [Fact]
    public async Task Sin_configurar_nada_sigue_leyendo_tenant_id_y_client_id()
    {
        var v = ConClaims();
        var r = await v.VerifyAsync("Bearer " + Token(), default);
        Assert.True(r.Continue, r.Error);
        Assert.Equal(A, r.TenantId);
        Assert.Equal("jwt:consola-A", r.CredentialId);

        // Y no toma empresa_id por su cuenta.
        var fcc = await VerifyCon(v, ClaimsDeFcc());
        Assert.Equal("missing_tenant", fcc.Error);
    }

    [Fact]
    public async Task Con_CredentialClaims_client_id_sub_y_sin_client_id_la_credencial_es_el_sub()
    {
        var r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"), ClaimsDeFcc());
        Assert.True(r.Continue, r.Error);
        Assert.Equal($"jwt:{Agente}", r.CredentialId);
    }

    [Fact]
    public async Task Con_CredentialClaims_client_id_sub_y_los_dos_gana_client_id()
    {
        var claims = ClaimsDeFcc();
        claims["client_id"] = "consola-fcc";
        var r = await VerifyCon(ConClaims("empresa_id", " client_id , sub "), claims);
        Assert.True(r.Continue, r.Error);
        Assert.Equal("jwt:consola-fcc", r.CredentialId);
    }

    [Fact]
    public async Task Token_de_superadmin_sin_empresa_id_da_missing_tenant()
    {
        var r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"),
            new() { ["sub"] = Agente.ToString(), ["name"] = "Superadmin", ["rol"] = "superadmin" });
        Assert.Equal(401, r.StatusCode);
        Assert.Equal("missing_tenant", r.Error);
    }

    [Fact]
    public async Task Sin_ninguno_de_los_claims_de_credencial_queda_sin_client_id()
    {
        var claims = ClaimsDeFcc();
        claims.Remove("sub");
        var r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"), claims);
        Assert.True(r.Continue, r.Error);
        Assert.Equal("jwt:sin-client-id", r.CredentialId);
    }

    [Theory]
    [InlineData("")]                       // vacío
    [InlineData("con espacio")]            // va a un encabezado y al registro: solo ASCII visible
    [InlineData("con\r\nsalto")]
    [InlineData("ñandú")]
    public async Task Un_claim_de_credencial_inusable_se_salta_y_se_usa_el_siguiente(string clientId)
    {
        var claims = ClaimsDeFcc();
        claims["client_id"] = clientId;
        var r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"), claims);
        Assert.True(r.Continue, r.Error);
        Assert.Equal($"jwt:{Agente}", r.CredentialId);
    }

    [Fact]
    public async Task Un_claim_de_credencial_demasiado_largo_se_salta()
    {
        var claims = ClaimsDeFcc();
        claims["client_id"] = new string('x', JwtVerifier.MaxCredencial + 1);
        var r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"), claims);
        Assert.Equal($"jwt:{Agente}", r.CredentialId);

        claims["client_id"] = new string('x', JwtVerifier.MaxCredencial);
        r = await VerifyCon(ConClaims("empresa_id", "client_id,sub"), claims);
        Assert.Equal("jwt:" + new string('x', JwtVerifier.MaxCredencial), r.CredentialId);
    }
}
