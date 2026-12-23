using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Security;

namespace Fcc.Gateway.Tests;

public class MetaTests
{
    private const string Secret = "secreto-de-prueba";
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid B = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly EdgeData Data = new(1,
        FrozenDictionary<Guid, TenantEdge>.Empty,
        new Dictionary<string, Guid>
        {
            ["whatsapp:account:WABA"] = A,
            ["whatsapp:phone_number:NUM-A"] = A,
            ["whatsapp:phone_number:NUM-B"] = B,
            ["messenger:account:PAGINA"] = A,
            ["instagram:account:CUENTA"] = B,
        }.ToFrozenDictionary(),
        FrozenDictionary<string, InboundConnection>.Empty,
        FrozenDictionary<string, ApiCredential>.Empty,
        FrozenDictionary<string, PlanLimit>.Empty);

    private static Verification Verify(string json, string? secret = null)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? Secret), body);
        return InboundVerifiers.Meta(body, "sha256=" + Convert.ToHexStringLower(mac), Secret, Data);
    }

    private static string Message(params string[] phones) =>
        """{"object":"whatsapp_business_account","entry":[{"id":"WABA","changes":["""
        + string.Join(",", phones.Select(p => "{\"value\":{\"metadata\":{\"phone_number_id\":\"" + p + "\"}}}"))
        + "]}]}";

    [Fact]
    public void El_numero_decide_la_empresa_aunque_el_waba_sea_de_otra() =>
        Assert.Equal(B, Verify(Message("NUM-B")).TenantId);

    [Fact]
    public void Sin_numero_se_usa_el_waba() => Assert.Equal(A, Verify(Message()).TenantId);

    [Fact]
    public void Dos_empresas_en_un_envio_quedan_como_multi_y_sin_empresa()
    {
        var r = Verify(Message("NUM-A", "NUM-B"));
        Assert.True(r.Continue);
        Assert.Null(r.TenantId);
        Assert.Equal("multi", r.TenantMarker);
    }

    [Fact]
    public void Numero_sin_registrar_responde_200_y_no_sigue()
    {
        var r = Verify(Message("NUM-X"));
        Assert.Equal(200, r.StatusCode);
        Assert.Equal("orphan_channel", r.Error);
    }

    private static string Aviso(string tipo, string cuenta) =>
        $$$"""{"object":"{{{tipo}}}","entry":[{"id":"{{{cuenta}}}","messaging":[{"sender":{"id":"1"},"recipient":{"id":"{{{cuenta}}}"},"message":{"text":"hola"}}]}]}""";

    [Theory]
    [InlineData("page", "PAGINA", "11111111-1111-1111-1111-111111111111")]
    [InlineData("instagram", "CUENTA", "22222222-2222-2222-2222-222222222222")]
    public void Messenger_e_Instagram_se_resuelven_por_su_cuenta(string tipo, string cuenta, string empresa)
    {
        var r = Verify(Aviso(tipo, cuenta));
        Assert.True(r.Continue);
        Assert.Equal(Guid.Parse(empresa), r.TenantId);
        Assert.Null(r.TenantMarker);
    }

    [Theory]
    [InlineData("page", "OTRA")]
    [InlineData("instagram", "OTRA")]
    [InlineData("instagram", "PAGINA")]   // registrada, pero en Messenger
    public void Cuenta_sin_registrar_en_su_canal_responde_200_y_no_sigue(string tipo, string cuenta)
    {
        var r = Verify(Aviso(tipo, cuenta));
        Assert.Equal(200, r.StatusCode);
        Assert.Equal("orphan_channel", r.Error);
    }

    [Fact]
    public void Firma_de_otro_secreto_da_401() => Assert.Equal(401, Verify(Message("NUM-A"), "otro").StatusCode);

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{mal")]
    [InlineData("""{"object":"whatsapp_business_account","entry":[5]}""")]
    public void Json_con_forma_inesperada_da_400(string json) => Assert.Equal(400, Verify(json).StatusCode);
}
