using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// Trazas con OpenTelemetry (COR-06, CAMBIOS-GATEWAY-8 3.4).
/// - Se exportan por OTLP solo si está OTEL_EXPORTER_OTLP_ENDPOINT. Sin esa variable el gateway funciona igual que antes.
/// - Cada span lleva fcc.tenant_id, fcc.route_id y fcc.direction (los pone EdgeMiddleware y SalidaHandler).
/// - Nunca la consulta, los encabezados ni los cuerpos: FiltroDeAtributos los quita antes de exportar.
/// - Entrada: la traza de afuera queda como span link, no como padre (UseTrazaExterna).
/// </summary>
public static class Trazas
{
    public const string VariableEndpoint = "OTEL_EXPORTER_OTLP_ENDPOINT";

    public static bool Activadas(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration[VariableEndpoint]);

    /// <param name="extra">Para las pruebas: procesadores adicionales después del filtro.</param>
    public static IServiceCollection AddTrazas(this IServiceCollection services, IConfiguration configuration, string role,
        string replica, Action<TracerProviderBuilder>? extra = null)
    {
        if (!Activadas(configuration)) return services;
        var filtro = new FiltroDeAtributos(salida: role == "egress");

        // Las instrumentaciones usan además el propagador de OpenTelemetry:
        // - la de ASP.NET Core vuelve a leer el traceparent y, si lo encuentra, crea el span con ese padre: se saltaría
        //   IgnoreInboundTracePropagator;
        // - la de HttpClient escribe el traceparent de la llamada: la salida le mandaría al ERP la traza de FCC.
        // Con este propagador, que no hace nada, solo decide .NET: el DistributedContextPropagator de ASP.NET Core al
        // recibir (la entrada ignora el de afuera, la salida continúa el de FCC) y el de cada HttpClient al enviar
        // (YARP propaga la traza del gateway, la salida manda una nueva).
        Sdk.SetDefaultTextMapPropagator(new SinPropagacion());

        services.AddOpenTelemetry()
            .ConfigureResource(r => r
                .AddService(configuration["OTEL_SERVICE_NAME"] ?? $"fcc-gateway-{role}", serviceInstanceId: replica)
                .AddAttributes([new("fcc.role", role)]))
            .WithTracing(t =>
            {
                t.AddAspNetCoreInstrumentation(o =>
                    {
                        o.RecordException = false;   // el mensaje de una excepción puede traer datos de la llamada
                        o.EnrichWithHttpRequest = (activity, _) => filtro.Limpiar(activity);
                        o.EnrichWithHttpResponse = (activity, _) => filtro.Limpiar(activity);
                    })
                    .AddHttpClientInstrumentation(o =>
                    {
                        o.RecordException = false;
                        o.EnrichWithHttpRequestMessage = (activity, _) => filtro.Limpiar(activity);
                        o.EnrichWithHttpResponseMessage = (activity, _) => filtro.Limpiar(activity);
                    })
                    .AddSource("Yarp.ReverseProxy")
                    // Segunda defensa: limpia todo span al terminar, venga de donde venga.
                    .AddProcessor(filtro);
                extra?.Invoke(t);
                t.AddOtlpExporter();
            });
        return services;
    }

    /// <summary>
    /// Entrada (COR-06): la llamada siempre inicia su propia traza (IgnoreInboundTracePropagator). Si trae un traceparent
    /// válido, ese id queda como ActivityLink: se puede buscar la traza del cliente sin que él decida la nuestra.
    /// </summary>
    public static IApplicationBuilder UseTrazaExterna(this IApplicationBuilder app) => app.Use((ctx, next) =>
    {
        var activity = Activity.Current;
        var traceparent = ctx.Request.Headers.TraceParent.ToString();
        if (activity is not null && traceparent.Length > 0
            && ActivityContext.TryParse(traceparent, ctx.Request.Headers.TraceState.ToString(), isRemote: true, out var externa)
            && externa.TraceId != activity.TraceId)
            activity.AddLink(new ActivityLink(externa));
        return next(ctx);
    });
}

/// <summary>Propagador de OpenTelemetry que no lee ni escribe nada: la propagación la hace .NET (ver AddTrazas).</summary>
public sealed class SinPropagacion : TextMapPropagator
{
    public override ISet<string> Fields => new HashSet<string>();

    public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter) => context;

    public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter) { }
}

/// <summary>
/// Quita de los spans lo que no se puede guardar: la consulta (?..., donde Meta manda hub.verify_token),
/// los encabezados, la clave de /webhooks/proveedor y cualquier valor con un "?" de una URL.
/// En la salida, además, la ruta: como en el registro (AV-09), solo /salida/{conexion}, y hacia el ERP solo el host,
/// porque el mapa del negocio puede poner el documento de una persona en la ruta.
/// </summary>
public sealed class FiltroDeAtributos(bool salida = false) : BaseProcessor<Activity>
{
    private static readonly string[] SoloRuta = ["url.full", "http.url", "http.target", "url.original"];

    public override void OnEnd(Activity data) => Limpiar(data);

    public void Limpiar(Activity activity)
    {
        if (salida) SinRuta(activity);

        foreach (var (clave, valor) in activity.TagObjects.ToList())
        {
            if (clave is "url.query" || clave.StartsWith("http.request.header.", StringComparison.Ordinal)
                || clave.StartsWith("http.response.header.", StringComparison.Ordinal)
                || clave.StartsWith("http.request.body", StringComparison.Ordinal)
                || clave.StartsWith("http.response.body", StringComparison.Ordinal))
            {
                activity.SetTag(clave, null);
                continue;
            }

            if (valor is not string original) continue;
            var texto = RutaProveedor.SinClave(original);
            var corte = texto.IndexOf('?');
            if (corte >= 0)
                activity.SetTag(clave, SoloRuta.Contains(clave) ? texto[..corte] : null);
            else if (texto.Contains("verify_token", StringComparison.OrdinalIgnoreCase))
                activity.SetTag(clave, null);
            else if (texto != original)
                activity.SetTag(clave, texto);
        }

        // El nombre del span lo arma la instrumentación con la ruta; por si acaso, tampoco con la consulta.
        var q = activity.DisplayName.IndexOf('?');
        if (q >= 0) activity.DisplayName = activity.DisplayName[..q];
        activity.DisplayName = RutaProveedor.SinClave(activity.DisplayName);
    }

    private static void SinRuta(Activity activity)
    {
        foreach (var (clave, valor) in activity.TagObjects.ToList())
        {
            if (valor is not string texto) continue;
            if (clave is "url.path" or "http.target")
            {
                // /salida/erp/api/clientes/0801... → /salida/erp
                // /healthz, /readyz y /edge/status se quedan como están.
                var partes = texto.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (partes.Length >= 2 && partes[0].Equals("salida", StringComparison.OrdinalIgnoreCase))
                    activity.SetTag(clave, $"/salida/{partes[1]}");
            }
            else if (clave is "url.full" or "http.url" or "url.original"
                     && Uri.TryCreate(texto, UriKind.Absolute, out var uri))
            {
                activity.SetTag(clave, uri.GetLeftPart(UriPartial.Authority));
            }
        }
    }
}
