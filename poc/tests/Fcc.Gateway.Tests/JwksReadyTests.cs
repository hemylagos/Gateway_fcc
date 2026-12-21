using System.Collections.Frozen;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Pipeline;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Fcc.Gateway.Tests;

/// <summary>/readyz revisa el JWKS de la identidad (FCC-07, CAMBIOS-GATEWAY-8 3.7). Mismo servidor de identidad que JwtRotationTests.</summary>
public class JwksReadyTests : IAsyncLifetime
{
    private readonly RsaSecurityKey _llave = new(RSA.Create(2048)) { KeyId = "k1" };
    private WebApplication _idp = null!;
    private volatile bool _idpCaido;
    private volatile bool _jwksVacio;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        _idp = b.Build();
        _idp.Urls.Add("http://127.0.0.1:0");
        _idp.MapGet("/.well-known/openid-configuration", (HttpRequest r) => _idpCaido
            ? Results.StatusCode(503)
            : Results.Json(new { issuer = "emisor", jwks_uri = $"http://{r.Host}/jwks" }));
        _idp.MapGet("/jwks", () =>
        {
            if (_idpCaido) return Results.StatusCode(503);
            var p = _llave.Rsa.ExportParameters(false);
            return Results.Json(new
            {
                keys = _jwksVacio ? [] : new[] { new { kty = "RSA", use = "sig", kid = _llave.KeyId,
                    n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } },
            });
        });
        await _idp.StartAsync();
    }

    public async Task DisposeAsync() => await _idp.DisposeAsync();

    private static JwtVerifier Verificador(string? authority, string? devKey = null) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "emisor", ["Jwt:Audience"] = "fcc", ["Jwt:Authority"] = authority, ["Jwt:DevSigningKey"] = devKey,
        }).Build(), NullLogger<JwtVerifier>.Instance);

    /// <summary>Una réplica con configuración cargada, el verificador dado y /readyz de MapSalud.</summary>
    private static async Task<(WebApplication App, HttpClient Http)> Replica(JwtVerifier verifier)
    {
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        var state = new EdgeState();
        state.Swap(new EdgeData(1, FrozenDictionary<Guid, TenantEdge>.Empty, FrozenDictionary<string, Guid>.Empty,
            FrozenDictionary<string, InboundConnection>.Empty, FrozenDictionary<string, ApiCredential>.Empty,
            FrozenDictionary<string, PlanLimit>.Empty), []);
        b.Services.AddSingleton(state);
        b.Services.AddSingleton(verifier);
        var app = b.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapSalud();
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task<(HttpStatusCode Codigo, string Status)> Readyz(HttpClient http)
    {
        var r = await http.GetAsync("/readyz");
        return (r.StatusCode, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString()!);
    }

    private string Token() => "Bearer " + new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "emisor", Audience = "fcc", Expires = DateTime.UtcNow.AddMinutes(5),
        Claims = new Dictionary<string, object> { ["tenant_id"] = Guid.NewGuid().ToString() },
        SigningCredentials = new SigningCredentials(_llave, SecurityAlgorithms.RsaSha256),
    });

    [Fact]
    public async Task Sin_servidor_de_identidad_readyz_da_503_jwks_unavailable()
    {
        var v = Verificador("http://127.0.0.1:9");   // nadie escucha
        var (app, http) = await Replica(v);
        await using var _ = app;

        Assert.False(await v.RevisarJwksAsync(default));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "jwks_unavailable"), await Readyz(http));
        Assert.False(v.JwksStale);   // nunca tuvo llaves: no está "vieja", no hay
    }

    [Fact]
    public async Task Antes_de_la_primera_revision_tampoco_esta_lista()
    {
        var (app, http) = await Replica(Verificador(_idp.Urls.First()));
        await using var _ = app;
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "jwks_unavailable"), await Readyz(http));
    }

    [Fact]
    public async Task Con_el_servidor_readyz_da_200()
    {
        var v = Verificador(_idp.Urls.First());
        var (app, http) = await Replica(v);
        await using var _ = app;

        Assert.True(await v.RevisarJwksAsync(default));
        Assert.Equal((HttpStatusCode.OK, "ready"), await Readyz(http));
        Assert.Equal(1, v.LlavesJwks);
        Assert.False(v.JwksStale);
        Assert.NotNull(v.UltimaRevisionBuena);
    }

    [Fact]
    public async Task Si_el_servidor_se_cae_despues_sigue_en_200_y_jwksStale_pasa_a_true()
    {
        var v = Verificador(_idp.Urls.First());
        var (app, http) = await Replica(v);
        await using var _ = app;
        Assert.True(await v.RevisarJwksAsync(default));
        Assert.True((await v.VerifyAsync(Token(), default)).Continue);

        _idpCaido = true;
        Assert.False(await v.RevisarJwksAsync(default));

        Assert.Equal((HttpStatusCode.OK, "ready"), await Readyz(http));
        Assert.True(v.JwksStale);
        Assert.Equal(1, v.LlavesJwks);
        Assert.True((await v.VerifyAsync(Token(), default)).Continue);   // sigue validando con las llaves que tiene

        _idpCaido = false;
        Assert.True(await v.RevisarJwksAsync(default));
        Assert.False(v.JwksStale);
    }

    [Fact]
    public async Task Un_jwks_sin_llaves_no_cuenta()
    {
        _jwksVacio = true;
        var v = Verificador(_idp.Urls.First());
        var (app, http) = await Replica(v);
        await using var _ = app;

        Assert.False(await v.RevisarJwksAsync(default));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "jwks_unavailable"), await Readyz(http));
    }

    [Fact]
    public async Task Con_la_llave_de_desarrollo_no_cambia_nada()
    {
        var v = Verificador(null, devKey: new string('x', 32));
        var (app, http) = await Replica(v);
        await using var _ = app;

        Assert.False(v.UsaJwks);
        Assert.True(await v.RevisarJwksAsync(default));
        Assert.Equal((HttpStatusCode.OK, "ready"), await Readyz(http));
        Assert.False(v.JwksStale);
    }

    [Fact]
    public async Task El_monitor_revisa_solo_y_detecta_la_caida()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "emisor", ["Jwt:Audience"] = "fcc", ["Jwt:Authority"] = _idp.Urls.First(), ["Jwt:JwksCheckSeconds"] = "1",
        }).Build();
        var v = new JwtVerifier(config, NullLogger<JwtVerifier>.Instance);
        using var monitor = new JwksMonitor(v, config);
        await monitor.StartAsync(default);
        try
        {
            await Esperar(() => v.LlavesJwks == 1);
            _idpCaido = true;
            await Esperar(() => v.JwksStale);
        }
        finally
        {
            await monitor.StopAsync(default);
        }
    }

    private static async Task Esperar(Func<bool> condicion)
    {
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (!condicion() && DateTime.UtcNow < limite) await Task.Delay(50);
        Assert.True(condicion());
    }
}
