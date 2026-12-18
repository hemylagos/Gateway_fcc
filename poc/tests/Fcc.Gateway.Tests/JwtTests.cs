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
}
