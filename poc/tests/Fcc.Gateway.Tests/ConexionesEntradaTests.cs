using Fcc.Gateway.Edge;

namespace Fcc.Gateway.Tests;

/// <summary>Una fila mala de un negocio se excluye sola, sin frenar la recarga de los demás (AV-20).</summary>
public class ConexionesEntradaTests
{
    private static readonly Dictionary<string, string> Secretos = new() { ["s1"] = "uno", ["s2"] = "dos", ["vacio"] = "" };

    private static (InboundConnection? Connection, string? Error) Hmac(string settings, params string[] refs) =>
        ConexionesEntrada.Build("c", Guid.NewGuid(), "hmac", settings, refs.Length == 0 ? ["s1"] : refs, [], true, Secretos);

    [Theory]
    [InlineData("""{"toleranceSeconds":"300"}""", "settings inválido")]
    [InlineData("[]", "settings inválido")]
    [InlineData("""{"header":5}""", "settings inválido")]
    [InlineData("""{"header":null}""", "settings.header")]
    [InlineData("""{"header":"con espacio"}""", "settings.header")]
    [InlineData("""{"algorithm":"md5"}""", "settings.algorithm")]
    [InlineData("""{"algorithm":null}""", "settings.algorithm")]
    [InlineData("""{"encoding":"base32"}""", "settings.encoding")]
    [InlineData("""{"prefix":null}""", "settings.prefix")]
    [InlineData("""{"timestampHeader":""}""", "settings.timestampHeader")]
    [InlineData("""{"toleranceSeconds":0}""", "settings.toleranceSeconds")]
    public void Un_settings_malo_excluye_la_conexion_con_su_motivo(string settings, string motivo)
    {
        var (connection, error) = Hmac(settings);
        Assert.Null(connection);
        Assert.StartsWith(motivo, error);
    }

    [Theory]
    [InlineData("""{"header":"X-Shopify-Hmac-Sha256","algorithm":"SHA256","encoding":"Base64"}""")]
    [InlineData("""{"header":"X-Signature","algorithm":"sha1","encoding":"hex","prefix":"sha1=","timestampHeader":"X-Timestamp","toleranceSeconds":60}""")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Un_settings_bueno_pasa(string settings)
    {
        var (connection, error) = Hmac(settings);
        Assert.Null(error);
        Assert.Equal(["uno"], connection!.Secrets);
    }

    [Theory]
    [InlineData("no-existe")]
    [InlineData("vacio")]           // un secreto vacío aceptaría firmas de cualquiera
    public void Sin_ningun_secreto_se_excluye(string referencia)
    {
        var (connection, error) = Hmac("{}", referencia);
        Assert.Null(connection);
        Assert.Contains(referencia, error);
    }

    [Fact]
    public void Con_un_secreto_de_dos_sigue_funcionando() =>
        Assert.Equal(["dos"], Hmac("{}", "no-existe", "s2").Connection!.Secrets);

    [Fact]
    public void Una_conexion_con_API_key_no_necesita_secreto_y_guarda_los_hashes_en_minuscula()
    {
        var (connection, error) = ConexionesEntrada.Build("c", Guid.NewGuid(), "api_key", """{"header":"X-Api-Key"}""", [], ["ABC"], true, Secretos);
        Assert.Null(error);
        Assert.Equal(["abc"], connection!.KeyHashes);
    }

    [Theory]
    [InlineData(5, 0, false)]
    [InlineData(5, -1, false)]
    [InlineData(-1, 60, false)]
    [InlineData(0, 60, true)]
    [InlineData(5, 1, true)]
    public void Un_limite_con_ventana_de_cero_no_se_usa(int permits, int ventana, bool sirve) =>
        Assert.Equal(sirve, ConexionesEntrada.ErrorDeLimite(permits, ventana) is null);
}
