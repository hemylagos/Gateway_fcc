using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fcc.Gateway.Edge;

namespace Fcc.Gateway.Salida;

/// <summary>El servidor de tokens no respondió o no dio un token: FCC recibe 502 token_unavailable.</summary>
public sealed class TokenUnavailableException(string reason) : Exception(reason);

/// <summary>
/// Tokens de oauth2_cc (client credentials), en memoria y por conexión (CAMBIOS-GATEWAY-8, 3.8).
/// Un token se reutiliza hasta 60 s antes de que venza. Si varias llamadas lo necesitan a la vez, se pide una sola vez.
/// La llave incluye la URL, el client_id, el scope y un hash del secreto: si cualquiera cambia en edge.*, se pide otro.
/// La llamada al servidor de tokens usa el mismo HttpClient que la salida, con la misma revisión SSRF al conectar.
/// </summary>
public sealed class OAuth2Tokens(TimeProvider time)
{
    public static readonly TimeSpan Margen = TimeSpan.FromSeconds(60);
    private const int MaxRespuesta = 64 * 1024;

    private sealed class Entrada
    {
        public readonly SemaphoreSlim Candado = new(1, 1);
        public volatile string? Token;
        public DateTimeOffset UsarHasta;
    }

    private readonly ConcurrentDictionary<string, Entrada> _tokens = new();

    public static string Llave(OutboundConnection c) => string.Join('|', c.TenantId, c.Conexion, c.OAuth2!.TokenUrl.AbsoluteUri,
        c.OAuth2.ClientId, c.OAuth2.Scope, SalidaHandler.Sha256Hex(c.Secret ?? ""));

    /// <summary>
    /// Un token vigente para la conexión. rechazado: el token que el ERP acaba de rechazar con 401; si es el guardado,
    /// se pide otro (si otra llamada ya lo renovó, se usa ese).
    /// Lanza TokenUnavailableException, DestinationBlockedException u OperationCanceledException (ct).
    /// </summary>
    public async Task<string> ObtenerAsync(OutboundConnection c, HttpClient client, string? rechazado, CancellationToken ct)
    {
        var e = _tokens.GetOrAdd(Llave(c), _ => new Entrada());
        if (Sirve(e, rechazado) is { } listo) return listo;

        await e.Candado.WaitAsync(ct);
        try
        {
            if (Sirve(e, rechazado) is { } otro) return otro;
            var (token, duracion) = await PedirAsync(c, client, ct);
            e.UsarHasta = time.GetUtcNow() + duracion - Margen;
            e.Token = token;
            return token;
        }
        finally
        {
            e.Candado.Release();
        }
    }

    private string? Sirve(Entrada e, string? rechazado)
    {
        var token = e.Token;
        return token is not null && token != rechazado && time.GetUtcNow() < e.UsarHasta ? token : null;
    }

    private static async Task<(string Token, TimeSpan Duracion)> PedirAsync(OutboundConnection c, HttpClient client, CancellationToken ct)
    {
        var o = c.OAuth2!;
        var campos = new List<KeyValuePair<string, string>> { new("grant_type", "client_credentials") };
        if (o.Scope is not null) campos.Add(new("scope", o.Scope));
        using var request = new HttpRequestMessage(HttpMethod.Post, o.TokenUrl);
        if (o.SecretEnFormulario)
        {
            campos.Add(new("client_id", o.ClientId));
            campos.Add(new("client_secret", c.Secret ?? ""));
        }
        else
        {
            // RFC 6749 2.3.1: client_secret_basic, con cada parte codificada como formulario.
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(
                Uri.EscapeDataString(o.ClientId) + ":" + Uri.EscapeDataString(c.Secret ?? ""))));
        }
        request.Content = new FormUrlEncodedContent(campos);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(c.TimeoutMs);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
                throw new TokenUnavailableException($"el servidor de tokens respondió {(int)response.StatusCode}");
            if (response.Content.Headers.ContentLength > MaxRespuesta)
                throw new TokenUnavailableException("respuesta del servidor de tokens demasiado grande");

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int n;
            while ((n = await stream.ReadAsync(chunk, cts.Token)) > 0)
            {
                if (buffer.Length + n > MaxRespuesta) throw new TokenUnavailableException("respuesta del servidor de tokens demasiado grande");
                buffer.Write(chunk, 0, n);
            }

            using var doc = JsonDocument.Parse(buffer.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("access_token", out var at) || at.ValueKind != JsonValueKind.String
                || at.GetString() is not { Length: > 0 } token || token.Any(ch => ch < 0x21 || ch > 0x7E))
                throw new TokenUnavailableException("la respuesta no trae access_token");
            if (root.TryGetProperty("token_type", out var tt) && tt.ValueKind == JsonValueKind.String
                && !string.Equals(tt.GetString(), "bearer", StringComparison.OrdinalIgnoreCase))
                throw new TokenUnavailableException("token_type no es bearer");

            // Sin expires_in, 5 minutos. Con menos de 60 s, el token sirve para esta llamada y no se guarda.
            return (token, TimeSpan.FromSeconds(root.TryGetProperty("expires_in", out var ei) ? Segundos(ei) : SinDuracion));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TokenUnavailableException("el servidor de tokens no respondió a tiempo");
        }
        catch (JsonException)
        {
            throw new TokenUnavailableException("la respuesta del servidor de tokens no es JSON");
        }
        catch (HttpRequestException ex) when (!EsBloqueo(ex))
        {
            throw new TokenUnavailableException("no se pudo llegar al servidor de tokens: " + SalidaHandler.Causa(ex));
        }
        catch (IOException)
        {
            throw new TokenUnavailableException("no se pudo llegar al servidor de tokens");
        }
    }

    private const int SinDuracion = 300;

    /// <summary>expires_in en segundos. La RFC 6749 lo pide como número, pero algunos servidores lo mandan como texto ("3599").</summary>
    private static int Segundos(JsonElement valor)
    {
        var s = 0;
        var bien = valor.ValueKind switch
        {
            JsonValueKind.Number => valor.TryGetInt32(out s),
            JsonValueKind.String => int.TryParse(valor.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out s),
            _ => false,
        };
        return bien && s > 0 ? s : SinDuracion;
    }

    private static bool EsBloqueo(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is DestinationBlockedException) return true;
        return false;
    }
}
