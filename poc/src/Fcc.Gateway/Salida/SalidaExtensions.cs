using System.Text.Json;
using System.Text.RegularExpressions;
using Fcc.Gateway.Edge;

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
        services.AddSingleton<SalidaHandler>();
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
            if (strategy == "api_key" && (!HeaderName().IsMatch(settings.Header)
                || settings.Header.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)))
                return (null, $"auth_settings.header '{settings.Header}' no es un nombre de encabezado permitido");
        }

        return (new OutboundConnection(tenantId, conexion, uri, strategy, settings.Header, secret,
            allowedHosts.Select(h => h.Trim().ToLowerInvariant()).ToArray(), timeoutMs,
            contractTimeouts, esSistemaPrueba), null);
    }
}
