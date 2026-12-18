using System.Security.Cryptography;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Fcc.Gateway.Tests;

/// <summary>Servidor de identidad de prueba que cambia de clave, como en una rotación real.</summary>
public class JwtRotationTests
{
    [Fact]
    public async Task Tras_una_rotacion_se_aceptan_los_tokens_de_la_clave_nueva()
    {
        var current = NewKey("k1");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var idp = builder.Build();
        idp.Urls.Add("http://127.0.0.1:0");
        idp.MapGet("/.well-known/openid-configuration", (HttpRequest r) =>
            Results.Json(new { issuer = "emisor", jwks_uri = $"http://{r.Host}/jwks" }));
        idp.MapGet("/jwks", () =>
        {
            var p = current.Rsa.ExportParameters(false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", use = "sig", kid = current.KeyId,
                n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } });
        });
        await idp.StartAsync();

        var verifier = new JwtVerifier(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "emisor", ["Jwt:Audience"] = "fcc", ["Jwt:Authority"] = idp.Urls.First(),
        }).Build(), NullLogger<JwtVerifier>.Instance);

        Assert.True((await verifier.VerifyAsync(Token(current), default)).Continue);

        var old = current;
        current = NewKey("k2");

        // La recarga puede terminar después de la primera llamada: se da un margen corto.
        Verification result;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        do
        {
            result = await verifier.VerifyAsync(Token(current), default);
            if (!result.Continue) await Task.Delay(200);
        } while (!result.Continue && DateTime.UtcNow < deadline);

        Assert.True(result.Continue, result.Error);
        Assert.Equal(401, (await verifier.VerifyAsync(Token(old), default)).StatusCode);
    }

    private static RsaSecurityKey NewKey(string kid) => new(RSA.Create(2048)) { KeyId = kid };

    private static string Token(RsaSecurityKey key) => "Bearer " + new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "emisor", Audience = "fcc", Expires = DateTime.UtcNow.AddMinutes(5),
        Claims = new Dictionary<string, object> { ["tenant_id"] = Guid.NewGuid().ToString(), ["client_id"] = "prueba" },
        SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
    });
}
