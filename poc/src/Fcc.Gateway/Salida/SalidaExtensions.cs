using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Pipeline;

namespace Fcc.Gateway.Salida;

public static partial class SalidaExtensions
{
    public static IServiceCollection AddSalida(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Salida").Get<SalidaOptions>() ?? new SalidaOptions();
        services.AddSingleton(options);
        services.AddSingleton(new CircuitBreakers(options.CircuitFailures, TimeSpan.FromSeconds(options.CircuitBreakSeconds)));
        services.AddSingleton(new Bulkheads(options.MaxConcurrentPerTenant));
        services.AddSingleton<SalidaClients>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OAuth2Tokens>();
        services.AddSingleton<SalidaHandler>();
        services.AddEncabezadosLatin1();
        return services;
    }

    /// <summary>/salida/{conexion}{ruta}, con cualquier método.</summary>
    public static IEndpointRouteBuilder MapSalida(this IEndpointRouteBuilder app)
    {
        app.Map("/salida/{conexion}/{**ruta}", ctx => ctx.RequestServices.GetRequiredService<SalidaHandler>().HandleAsync(ctx));
        return app;
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex HeaderName();

    // Encabezados que la credencial no puede pisar: los de FCC, los de la conexión HTTP y la traza.
    private static readonly HashSet<string> EncabezadosReservados = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Upgrade", "Cookie",
        "traceparent", "tracestate", "baggage",
    };

    private static bool EncabezadoPermitido(string? nombre) =>
        nombre is not null && HeaderName().IsMatch(nombre) && !EncabezadosReservados.Contains(nombre)
        && !nombre.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] Estrategias = ["api_key", "bearer", "basic", "none", "oauth2_cc", "hmac"];

    /// <summary>
    /// Arma una conexión de salida a partir de su fila, o devuelve el error por el que se excluye (ADR-021 D5).
    /// HTTP, un host fuera de la lista o una IP interna NO la excluyen: esas se rechazan en cada llamada con
    /// 403 destination_blocked, para que FCC vea la causa.
    /// </summary>
    public static (OutboundConnection? Connection, string? Error) Build(
        Guid tenantId, string conexion, string baseUrl, string strategy, string authSettingsJson, string? secretRef,
        string[] allowedHosts, int timeoutMs, string contractTimeoutsJson, bool esSistemaPrueba,
        IReadOnlyDictionary<string, string> secrets)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return (null, "base_url no es una URL http(s) válida");
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return (null, "base_url no puede llevar usuario, ?consulta ni #fragmento");
        if (allowedHosts.Length == 0)
            return (null, "allowed_hosts está vacío");
        if (!Estrategias.Contains(strategy))
            return (null, $"auth_strategy '{strategy}' no existe");

        OutboundAuthSettings settings;
        Dictionary<string, int> contractTimeouts;
        try
        {
            settings = JsonSerializer.Deserialize<OutboundAuthSettings>(authSettingsJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new OutboundAuthSettings();
            contractTimeouts = JsonSerializer.Deserialize<Dictionary<string, int>>(contractTimeoutsJson) ?? [];
        }
        catch (JsonException ex)
        {
            return (null, "auth_settings o timeouts_contrato inválido: " + ex.Message);
        }
        if (contractTimeouts.Values.Any(v => v is < 100 or > 30000))
            return (null, "timeouts_contrato: cada tiempo va de 100 a 30000 ms");

        string? secret = null;
        if (strategy != "none")
        {
            if (secretRef is null || !secrets.TryGetValue(secretRef, out secret) || secret.Length == 0)
                return (null, $"falta el secreto '{secretRef}'");
            if (strategy == "basic" && !secret.Contains(':'))
                return (null, "el secreto de basic va como usuario:clave");
            // Una clave pegada en una pantalla puede traer un salto de línea o una tilde. En un encabezado daba 500 o
            // parecía que el ERP estaba caído. El error no dice el valor. hmac no entra: su llave admite cualquier byte.
            if (strategy is "api_key" or "bearer" && secret.Any(ch => ch is < ' ' or > '~')
                || strategy is "basic" or "oauth2_cc" && secret.Any(char.IsControl))
                return (null, "la credencial tiene saltos de línea u otros caracteres que no se pueden enviar");
        }

        var header = settings.Header ?? (strategy == "hmac" ? "X-Signature" : "X-Api-Key");
        if (strategy is "api_key" or "hmac" && !EncabezadoPermitido(header))
            return (null, $"auth_settings.header '{header}' no es un nombre de encabezado permitido");

        OAuth2Settings? oauth2 = null;
        if (strategy == "oauth2_cc")
        {
            // La URL del token pasa por la misma revisión que base_url en cada llamada (HTTPS, allowed_hosts, IP).
            if (!Uri.TryCreate(settings.TokenUrl, UriKind.Absolute, out var tokenUrl)
                || (tokenUrl.Scheme != Uri.UriSchemeHttp && tokenUrl.Scheme != Uri.UriSchemeHttps))
                return (null, "auth_settings.token_url no es una URL http(s) válida");
            if (tokenUrl.UserInfo.Length > 0 || tokenUrl.Query.Length > 0 || tokenUrl.Fragment.Length > 0)
                return (null, "auth_settings.token_url no puede llevar usuario, ?consulta ni #fragmento");
            if (string.IsNullOrWhiteSpace(settings.ClientId))
                return (null, "auth_settings.client_id está vacío");
            if (settings.ClientAuth is not (null or "basic" or "post"))
                return (null, "auth_settings.client_auth va como basic o post");
            oauth2 = new OAuth2Settings(tokenUrl, settings.ClientId, string.IsNullOrWhiteSpace(settings.Scope) ? null : settings.Scope,
                settings.ClientAuth == "post");
        }

        HmacSettings? hmac = null;
        if (strategy == "hmac")
        {
            var timestampHeader = settings.TimestampHeader ?? "X-Timestamp";
            if (!EncabezadoPermitido(timestampHeader) || timestampHeader.Equals(header, StringComparison.OrdinalIgnoreCase))
                return (null, $"auth_settings.timestamp_header '{timestampHeader}' no es un nombre de encabezado permitido");
            var prefix = settings.Prefix ?? "";
            if (prefix.Length > 32 || prefix.Any(ch => ch < 0x21 || ch > 0x7E))
                return (null, "auth_settings.prefix: hasta 32 caracteres visibles, sin espacios");
            hmac = new HmacSettings(header, timestampHeader, prefix);
        }

        return (new OutboundConnection(tenantId, conexion, uri, strategy, header, secret,
            allowedHosts.Select(h => h.Trim().ToLowerInvariant()).ToArray(), timeoutMs,
            contractTimeouts, esSistemaPrueba, oauth2, hmac), null);
    }
}
