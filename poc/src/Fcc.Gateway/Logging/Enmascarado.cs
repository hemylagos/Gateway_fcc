using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fcc.Gateway.Logging;

/// <summary>Configuración del enmascarado (sección Enmascarado del appsettings o Enmascarado__... en el entorno).</summary>
public sealed class EnmascaradoOptions
{
    public static readonly string[] DocumentosPorDefecto = [@"\d{4}-?\d{4}-?\d{5}"];
    public static readonly string[] CamposPorDefecto = ["password", "clave", "token", "secret", "authorization", "cvv", "pin"];

    // Sin valor inicial: el binder de configuración agrega a un arreglo que ya tiene elementos en lugar de reemplazarlo.

    /// <summary>Expresiones de documentos de identidad. Si no se configura, el DNI de Honduras con o sin guiones.</summary>
    public string[]? Documentos { get; set; }

    /// <summary>Nombres de campo cuyo valor nunca se guarda, en cualquier nivel del JSON y sin importar mayúsculas.</summary>
    public string[]? Campos { get; set; }
}

/// <summary>
/// Copia segura de un cuerpo o de unos encabezados antes de guardarlos (CA-13, CAMBIOS-GATEWAY-8 3.3).
/// Hoy el gateway no guarda cuerpos; en AWS esta misma clase se usa antes de subir a S3.
/// - Tarjetas: 13 a 19 dígitos, con espacios o guiones, que pasan Luhn → ************1234.
/// - Documentos: cada expresión de Documentos → los dígitos salvo los 4 últimos como *, con los guiones (****-****-*2345).
/// - Campos por nombre (password, token, ...): el valor completo → "***". Cuenta también como parte del nombre:
///   accessToken, client_secret y X-Pin cuentan; shipping o spinner no.
/// - Un JSON mal formado se trata como texto y nunca lanza error.
/// </summary>
public sealed class Enmascarado
{
    private static readonly TimeSpan Limite = TimeSpan.FromMilliseconds(250);
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Grupos de dígitos separados por un espacio o un guion: de ahí se sacan las tarjetas.
    private static readonly Regex Tramos = new(@"(?<!\d)\d+(?:[ -]\d+)*(?!\d)", RegexOptions.CultureInvariant, Limite);

    /// <summary>Encabezados que nunca se guardan: credenciales, cookies y firmas.</summary>
    private static readonly HashSet<string> EncabezadosProhibidos = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "X-Fcc-Service-Key",
    };

    private readonly Regex[] _documentos;
    private readonly HashSet<string> _campos;
    private readonly Regex _camposEnTexto;

    public Enmascarado(EnmascaradoOptions? options = null)
    {
        options ??= new EnmascaradoOptions();
        // Los límites de dígitos evitan enmascarar un pedazo de un número más largo (una tarjeta, un teléfono).
        _documentos = (options.Documentos ?? EnmascaradoOptions.DocumentosPorDefecto)
            .Select(d => new Regex($@"(?<!\d)(?:{d})(?!\d)", RegexOptions.CultureInvariant, Limite))
            .ToArray();
        _campos = new HashSet<string>((options.Campos ?? EnmascaradoOptions.CamposPorDefecto).Select(c => c.ToLowerInvariant()));
        // Texto (formularios, registros): campo=valor o campo: valor.
        _camposEnTexto = new Regex(@"(?<nombre>[A-Za-z][\w.-]*)(?<sep>""?\s*[=:]\s*""?)(?<valor>(?:(?:Bearer|Basic)\s+)?[^&\s"",;]+)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Limite);
    }

    public static Enmascarado DesdeConfiguracion(IConfiguration configuration) =>
        new(configuration.GetSection("Enmascarado").Get<EnmascaradoOptions>());

    /// <summary>
    /// Copia segura de un cuerpo JSON o de texto. Nunca lanza error por el contenido: si una expresión tarda demasiado,
    /// devuelve "***" en lugar del cuerpo, porque guardar algo sin enmascarar sería peor que perderlo.
    /// </summary>
    public string Cuerpo(string? cuerpo)
    {
        if (string.IsNullOrEmpty(cuerpo)) return cuerpo ?? "";
        try { return CuerpoSinLimite(cuerpo); }
        catch (RegexMatchTimeoutException) { return "***"; }
    }

    private string CuerpoSinLimite(string cuerpo)
    {
        var recortado = cuerpo.TrimStart();
        if (recortado.StartsWith('{') || recortado.StartsWith('['))
        {
            try
            {
                var nodo = JsonNode.Parse(cuerpo);
                if (nodo is not null) return Nodo(nodo)?.ToJsonString(Json) ?? "null";
            }
            catch (JsonException)
            {
                // Mal formado: se trata como texto.
            }
        }

        return Texto(cuerpo);
    }

    /// <summary>Encabezados que se pueden guardar: sin credenciales, cookies ni firmas, y con los valores enmascarados.</summary>
    public IReadOnlyDictionary<string, string> Encabezados(IEnumerable<KeyValuePair<string, string>> encabezados)
    {
        var seguros = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (nombre, valor) in encabezados)
        {
            if (EncabezadosProhibidos.Contains(nombre) || EsFirma(nombre) || EsCampoSensible(nombre)) continue;
            try { seguros[nombre] = Valor(valor); }
            catch (RegexMatchTimeoutException) { seguros[nombre] = "***"; }
        }

        return seguros;
    }

    private static bool EsFirma(string nombre) =>
        nombre.Contains("signature", StringComparison.OrdinalIgnoreCase) || nombre.Contains("firma", StringComparison.OrdinalIgnoreCase);

    /// <summary>accessToken → access, token; client_secret → client, secret; X-Pin → x, pin.</summary>
    private bool EsCampoSensible(string nombre)
    {
        var partes = Regex.Replace(nombre, "(?<=[a-z0-9])(?=[A-Z])", "_", RegexOptions.None, Limite)
            .ToLowerInvariant()
            .Split(['_', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        return partes.Any(_campos.Contains) || _campos.Contains(nombre.ToLowerInvariant());
    }

    private JsonNode? Nodo(JsonNode? nodo)
    {
        switch (nodo)
        {
            case JsonObject obj:
                foreach (var (nombre, hijo) in obj.ToList())
                    obj[nombre] = EsCampoSensible(nombre) ? JsonValue.Create("***") : Nodo(hijo?.DeepClone());
                return obj;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++) arr[i] = Nodo(arr[i]?.DeepClone());
                return arr;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(Valor(v.GetValue<string>()));
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                // Una tarjeta escrita como número: si cambia, queda como texto.
                var crudo = v.ToJsonString();
                var seguro = Valor(crudo);
                return seguro == crudo ? v : JsonValue.Create(seguro);
            default:
                return nodo;
        }
    }

    private string Texto(string texto)
    {
        var sinCampos = _camposEnTexto.Replace(texto, m =>
            EsCampoSensible(m.Groups["nombre"].Value) ? m.Groups["nombre"].Value + m.Groups["sep"].Value + "***" : m.Value);
        return Valor(sinCampos);
    }

    /// <summary>Documentos primero (conservan sus guiones) y después tarjetas.</summary>
    private string Valor(string valor)
    {
        foreach (var documento in _documentos)
            valor = documento.Replace(valor, m => OcultarDigitos(m.Value));
        return Tramos.Replace(valor, m => Tarjetas(m.Value));
    }

    /// <summary>Busca, de izquierda a derecha, grupos seguidos con 13 a 19 dígitos que pasen Luhn.</summary>
    private static string Tarjetas(string tramo)
    {
        var grupos = Regex.Split(tramo, "([ -])", RegexOptions.None, Limite);   // dígitos, separador, dígitos, ...
        var sb = new StringBuilder();
        var i = 0;
        while (i < grupos.Length)
        {
            var encontrada = false;
            if (i % 2 == 0)
            {
                // La más larga que empiece aquí, sin pasar de 19 dígitos (así el costo no crece con el largo del tramo).
                var digitos = new StringBuilder();
                string? tarjeta = null;
                var fin = -1;
                for (var j = i; j < grupos.Length && digitos.Length + grupos[j].Length <= 19; j += 2)
                {
                    digitos.Append(grupos[j]);
                    if (digitos.Length >= 13 && Luhn(digitos.ToString())) { tarjeta = digitos.ToString(); fin = j; }
                }

                if (tarjeta is not null)
                {
                    sb.Append(new string('*', tarjeta.Length - 4)).Append(tarjeta[^4..]);
                    i = fin + 1;
                    encontrada = true;
                }
            }

            if (!encontrada) sb.Append(grupos[i++]);
        }

        return sb.ToString();
    }

    public static bool Luhn(string digitos)
    {
        var suma = 0;
        var doble = false;
        for (var i = digitos.Length - 1; i >= 0; i--)
        {
            var d = digitos[i] - '0';
            if (doble && (d *= 2) > 9) d -= 9;
            suma += d;
            doble = !doble;
        }

        return suma % 10 == 0;
    }

    private static string OcultarDigitos(string valor)
    {
        var total = valor.Count(char.IsAsciiDigit);
        var visto = 0;
        var sb = new StringBuilder(valor.Length);
        foreach (var c in valor)
        {
            if (!char.IsAsciiDigit(c)) { sb.Append(c); continue; }
            sb.Append(++visto <= total - 4 ? '*' : c);
        }

        return sb.ToString();
    }
}
