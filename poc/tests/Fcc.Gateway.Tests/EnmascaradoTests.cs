using System.Diagnostics;
using System.Text.Json.Nodes;
using Fcc.Gateway.Logging;
using Microsoft.Extensions.Configuration;

namespace Fcc.Gateway.Tests;

/// <summary>CA-13: copia segura de cuerpos y encabezados (CAMBIOS-GATEWAY-8, 3.3).</summary>
public class EnmascaradoTests
{
    private readonly Enmascarado _e = new();

    [Theory]
    [InlineData("Tarjeta 4111111111111111 ok", "Tarjeta ************1111 ok")]
    [InlineData("Tarjeta 4111 1111 1111 1111 ok", "Tarjeta ************1111 ok")]
    [InlineData("Tarjeta 4111-1111-1111-1111 ok", "Tarjeta ************1111 ok")]
    [InlineData("Amex 378282246310005", "Amex ***********0005")]                    // 15 dígitos
    [InlineData("4000056655665556", "************5556")]
    public void Una_tarjeta_valida_se_enmascara(string entrada, string esperado) =>
        Assert.Equal(esperado, _e.Cuerpo(entrada));

    [Theory]
    [InlineData("Pedido 4111111111111112")]           // 16 dígitos que no pasan Luhn
    [InlineData("Teléfono 9999-8888")]
    [InlineData("Cuenta 12345678901234567890123")]    // más de 19 dígitos seguidos
    public void Lo_que_no_es_tarjeta_no_se_toca(string entrada) =>
        Assert.Equal(entrada, _e.Cuerpo(entrada));

    [Theory]
    [InlineData("DNI 0801-1990-12345.", "DNI ****-****-*2345.")]
    [InlineData("DNI 0801199012345.", "DNI *********2345.")]
    [InlineData("{\"documento\":\"0801-1990-12345\"}", "{\"documento\":\"****-****-*2345\"}")]
    public void Un_dni_con_y_sin_guiones_se_enmascara(string entrada, string esperado) =>
        Assert.Equal(esperado, _e.Cuerpo(entrada));

    [Fact]
    public void Los_campos_sensibles_se_enmascaran_en_cualquier_nivel()
    {
        var entrada = """
            {"usuario":{"Password":"p4ss","datos":[{"accessToken":"t0k","PIN":1234,"cvv":{"a":1}}],"client_secret":"s3c"},
             "clave":"c1","shipping":"normal","spinner":true,"nombre":"Ana","Authorization":"Bearer abc"}
            """;

        var salida = JsonNode.Parse(_e.Cuerpo(entrada))!;

        Assert.Equal("***", (string?)salida["usuario"]!["Password"]);
        Assert.Equal("***", (string?)salida["usuario"]!["datos"]![0]!["accessToken"]);
        Assert.Equal("***", (string?)salida["usuario"]!["datos"]![0]!["PIN"]);
        Assert.Equal("***", (string?)salida["usuario"]!["datos"]![0]!["cvv"]);
        Assert.Equal("***", (string?)salida["usuario"]!["client_secret"]);
        Assert.Equal("***", (string?)salida["clave"]);
        Assert.Equal("***", (string?)salida["Authorization"]);
        Assert.Equal("normal", (string?)salida["shipping"]);     // "pin" dentro de otra palabra no cuenta
        Assert.True((bool)salida["spinner"]!);
        Assert.Equal("Ana", (string?)salida["nombre"]);
        foreach (var secreto in new[] { "p4ss", "t0k", "1234", "s3c", "c1", "abc" })
            Assert.DoesNotContain(secreto, salida.ToJsonString());
    }

    [Fact]
    public void Una_tarjeta_escrita_como_numero_json_se_enmascara()
    {
        var salida = _e.Cuerpo("""{"items":[{"tarjeta":4111111111111111,"cantidad":3}]}""");
        Assert.Equal("""{"items":[{"tarjeta":"************1111","cantidad":3}]}""", salida);
    }

    [Theory]
    [InlineData("""{"password": "abc", "tarjeta": "4111 1111 1111 1111" """)]   // sin cerrar
    [InlineData("""{password: abc, tarjeta: 4111 1111 1111 1111}""")]           // sin comillas
    [InlineData("""[1, 2, "password=abc", 4111111111111111""")]
    public void Un_json_mal_formado_se_trata_como_texto(string entrada)
    {
        var salida = _e.Cuerpo(entrada);
        Assert.DoesNotContain("abc", salida);
        Assert.DoesNotContain("4111", salida);
        Assert.Contains("************1111", salida);
    }

    [Fact]
    public void En_texto_y_formularios_se_enmascaran_los_campos()
    {
        Assert.Equal("usuario=ana&password=***&pin=***", _e.Cuerpo("usuario=ana&password=s3creta&pin=9876"));
        Assert.Equal("Authorization: ***\nX: 1", _e.Cuerpo("Authorization: Bearer eyJhbGciOi.x.y\nX: 1"));
    }

    [Fact]
    public void Authorization_y_las_firmas_nunca_aparecen_en_los_encabezados()
    {
        var entrada = new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer abc",
            ["authorization"] = "Basic xyz",
            ["Proxy-Authorization"] = "Basic xyz",
            ["Cookie"] = "sesion=1",
            ["X-Api-Key"] = "k1",
            ["X-Fcc-Service-Key"] = "k2",
            ["X-Hub-Signature-256"] = "sha256=ab",
            ["X-Signature"] = "f1",
            ["X-Auth-Token"] = "t1",
            ["Content-Type"] = "application/json",
            ["X-Documento"] = "0801-1990-12345",
        };

        var salida = _e.Encabezados(entrada);

        Assert.Equal(["Content-Type", "X-Documento"], salida.Keys.Order());
        Assert.Equal("****-****-*2345", salida["X-Documento"]);
        foreach (var secreto in new[] { "abc", "xyz", "sesion", "k1", "k2", "sha256", "f1", "t1" })
            Assert.DoesNotContain(salida.Values, v => v.Contains(secreto));
    }

    [Fact]
    public void Los_documentos_salen_de_la_configuracion()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Enmascarado:Documentos:0"] = @"\d{4}-?\d{4}-?\d{6}",   // RTN de Honduras (14 dígitos)
        }).Build();
        var e = Enmascarado.DesdeConfiguracion(config);

        Assert.Equal("RTN ****-****-**2345", e.Cuerpo("RTN 0801-1990-112345"));
        Assert.Equal("DNI 0801-1990-12345", e.Cuerpo("DNI 0801-1990-12345"));   // la lista reemplaza a la de por defecto
    }

    [Fact]
    public void Un_documento_no_se_busca_dentro_de_un_numero_mas_largo()
    {
        // 16 dígitos que no pasan Luhn: contienen 13 seguidos, pero no son un DNI.
        Assert.Equal("Ref 1234567890123456", _e.Cuerpo("Ref 1234567890123456"));
    }

    [Fact]
    public void Un_cuerpo_grande_de_numeros_no_tarda()
    {
        var entrada = string.Join(' ', Enumerable.Repeat("12", 300_000));
        var reloj = Stopwatch.StartNew();
        _e.Cuerpo(entrada);
        Assert.True(reloj.Elapsed < TimeSpan.FromSeconds(3), $"tardó {reloj.Elapsed}");
    }

    [Fact]
    public void Vacio_y_nulo_no_fallan()
    {
        Assert.Equal("", _e.Cuerpo(""));
        Assert.Equal("", _e.Cuerpo(null));
        Assert.Equal("null", _e.Cuerpo("null"));
    }
}
