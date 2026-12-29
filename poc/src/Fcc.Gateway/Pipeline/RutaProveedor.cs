using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Yarp.ReverseProxy.Forwarder;

namespace Fcc.Gateway.Pipeline;

/// <summary>
/// Avisos de los proveedores de WhatsApp: /webhooks/proveedor/{clave} (CAMBIOS-GATEWAY-16). El gateway no valida la firma ni
/// sabe de qué negocio son: lo hace FCC. La clave identifica al canal, así que no se guarda en ningún registro.
/// </summary>
public static partial class RutaProveedor
{
    public const string Base = "/webhooks/proveedor";

    public static bool Es(PathString ruta) => ruta.StartsWithSegments(Base);

    /// <summary>La ruta como se guarda en edge.traffic_log.</summary>
    public static string ParaRegistro(PathString ruta) => Es(ruta) ? Base : ruta.ToString();

    /// <summary>Quita la clave de cualquier texto: una URL, el nombre de un span.</summary>
    public static string SinClave(string texto) => Clave().Replace(ConBase().Replace(texto, Base), "prov-***");

    [GeneratedRegex(@"/webhooks/proveedor/[^?]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConBase();

    [GeneratedRegex("prov-[0-9a-f]{32}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Clave();

    /// <summary>
    /// El proxy de la entrada. Los encabezados llegan a FCC con los mismos bytes con que los mandó el proveedor. Por defecto,
    /// HttpClient solo envía ASCII: una tilde en cualquier encabezado terminaba en 502.
    /// </summary>
    public static IReverseProxyBuilder AddProxyDeEntrada(this IServiceCollection services)
    {
        services.AddEsperaPorConexion();
        services.Configure<KestrelServerOptions>(o => o.RequestHeaderEncodingSelector = _ => Encoding.Latin1);
        return services.AddReverseProxy()
            .ConfigureHttpClient((_, handler) => handler.RequestHeaderEncodingSelector = (_, _) => Encoding.Latin1);
    }
}
