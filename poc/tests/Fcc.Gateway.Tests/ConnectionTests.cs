using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.Http;

namespace Fcc.Gateway.Tests;

/// <summary>Webhooks de sistemas de clientes en /hooks/{connectionId} (SPEC-008 CA-20).</summary>
public class ConnectionTests
{
    private const string ShopifySecret = "secreto-shopify-de-prueba";
    private const string GenericSecret = "secreto-generico-de-prueba";
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid B = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Hora fija: la prueba de la marca de tiempo no depende del reloj.
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"id":1001,"total":"25.00"}""");

    private static readonly EdgeData Data = new(1,
        FrozenDictionary<Guid, TenantEdge>.Empty,
        FrozenDictionary<string, Guid>.Empty,
        new Dictionary<string, InboundConnection>
        {
            ["shopify"] = new("shopify", A, "hmac",
                new InboundSettings { Header = "X-Shopify-Hmac-Sha256", Encoding = "base64" },
                [ShopifySecret], [], true),
            ["generico"] = new("generico", B, "hmac",
                new InboundSettings { Header = "X-Signature", Encoding = "hex", Prefix = "sha256=", TimestampHeader = "X-Timestamp" },
                [GenericSecret], [], true),
            ["llaves"] = new("llaves", A, "api_key",
                new InboundSettings { Header = "X-Api-Key" },
                [], [Sha256Hex("llave-vieja"), Sha256Hex("llave-nueva")], true),
            ["inactiva"] = new("inactiva", A, "api_key",
                new InboundSettings { Header = "X-Api-Key" },
                [], [Sha256Hex("llave-vieja")], false),
        }.ToFrozenDictionary(),
        FrozenDictionary<string, ApiCredential>.Empty,
        FrozenDictionary<string, PlanLimit>.Empty);

    private static string Sha256Hex(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private static string ShopifySignature(byte[] body) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ShopifySecret), body));

    private static HeaderDictionary GenericHeaders(byte[] body, long timestamp)
    {
        var signed = Encoding.UTF8.GetBytes($"{timestamp}.").Concat(body).ToArray();
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(GenericSecret), signed);
        return new HeaderDictionary
        {
            ["X-Signature"] = "sha256=" + Convert.ToHexStringLower(mac),
            ["X-Timestamp"] = timestamp.ToString(),
        };
    }

    private static Verification Verify(string connectionId, byte[] body, HeaderDictionary headers) =>
        InboundVerifiers.Connection(connectionId, body, headers, Data, Now);

    [Fact]
    public void Shopify_hmac_base64_del_cuerpo_se_acepta_con_la_empresa_de_la_conexion()
    {
        var r = Verify("shopify", Body, new HeaderDictionary { ["X-Shopify-Hmac-Sha256"] = ShopifySignature(Body) });
        Assert.True(r.Continue, r.Error);
        Assert.Equal(A, r.TenantId);
        Assert.Equal("conn:shopify", r.CredentialId);
    }

    [Fact]
    public void Generico_hex_con_prefijo_y_marca_de_tiempo_firmada_se_acepta()
    {
        var r = Verify("generico", Body, GenericHeaders(Body, Now.ToUnixTimeSeconds()));
        Assert.True(r.Continue, r.Error);
        Assert.Equal(B, r.TenantId);
    }

    [Fact]
    public void Cuerpo_alterado_despues_de_firmar_da_401_invalid_signature()
    {
        var signature = ShopifySignature(Body);
        var altered = Encoding.UTF8.GetBytes("""{"id":1001,"total":"0.01"}""");
        var r = Verify("shopify", altered, new HeaderDictionary { ["X-Shopify-Hmac-Sha256"] = signature });
        Assert.Equal(401, r.StatusCode);
        Assert.Equal("invalid_signature", r.Error);
    }

    [Fact]
    public void Marca_de_tiempo_de_hace_mas_de_300_segundos_da_401_stale_timestamp()
    {
        // La firma es correcta: solo falla por vieja (reenvío de un mensaje capturado).
        var r = Verify("generico", Body, GenericHeaders(Body, Now.ToUnixTimeSeconds() - 301));
        Assert.Equal(401, r.StatusCode);
        Assert.Equal("stale_timestamp", r.Error);
    }

    [Fact]
    public void Marca_de_tiempo_dentro_de_los_300_segundos_se_acepta() =>
        Assert.True(Verify("generico", Body, GenericHeaders(Body, Now.ToUnixTimeSeconds() - 299)).Continue);

    [Theory]
    [InlineData("llave-vieja")]
    [InlineData("llave-nueva")]
    public void Api_key_cualquiera_de_las_dos_claves_activas_se_acepta(string key)
    {
        var r = Verify("llaves", Body, new HeaderDictionary { ["X-Api-Key"] = key });
        Assert.True(r.Continue, r.Error);
        Assert.Equal(A, r.TenantId);
    }

    [Fact]
    public void Api_key_desconocida_da_401() =>
        Assert.Equal(401, Verify("llaves", Body, new HeaderDictionary { ["X-Api-Key"] = "otra" }).StatusCode);

    [Theory]
    [InlineData("no-existe")]
    [InlineData("inactiva")]
    public void Conexion_desconocida_o_inactiva_da_404_unknown_connection(string connectionId)
    {
        var r = Verify(connectionId, Body, new HeaderDictionary { ["X-Api-Key"] = "llave-vieja" });
        Assert.Equal(404, r.StatusCode);
        Assert.Equal("unknown_connection", r.Error);
    }
}
