using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Fcc.Gateway.Salida;

/// <summary>El destino no está permitido: nunca se abre la conexión.</summary>
public sealed class DestinationBlockedException(string reason) : Exception(reason);

/// <summary>
/// Protección SSRF de la salida (ADR-021 D6): que nadie use el gateway para llegar a la red interna.
/// El DNS se revisa al conectar y la conexión se abre a la IP ya revisada, así un cambio de DNS entre
/// la revisión y la conexión (DNS rebinding) no sirve.
/// </summary>
public static class SsrfGuard
{
    private static readonly IPAddress AwsMetadataV6 = IPAddress.Parse("fd00:ec2::254");

    /// <summary>
    /// Direcciones bloqueadas. En un sistema de prueba (es_sistema_prueba) se permiten las privadas y loopback,
    /// porque el simulador corre en esta máquina o en Docker; link-local y los metadatos de AWS, nunca.
    /// </summary>
    public static bool IsBlocked(IPAddress ip, bool sistemaPrueba)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            // Siempre: 0.0.0.0/8, link-local con 169.254.169.254 (metadatos), multicast, reservadas y broadcast.
            if (b[0] == 0 || (b[0] == 169 && b[1] == 254) || b[0] >= 224) return true;
            var interna = b[0] == 10 || b[0] == 127
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && (b[1] & 0xC0) == 64)     // 100.64.0.0/10, NAT del proveedor
                || (b[0] == 198 && (b[1] & 0xFE) == 18)     // 198.18.0.0/15, pruebas de red
                || (b[0] == 192 && b[1] == 0 && b[2] == 0); // 192.0.0.0/24, reservada
            return interna && !sistemaPrueba;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(AwsMetadataV6) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            if (IPAddress.IPv6Loopback.Equals(ip)) return !sistemaPrueba;
            var b = ip.GetAddressBytes();
            // NAT64 (64:ff9b::/96): la IPv4 de adentro decide.
            if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b.Skip(4).Take(8).All(x => x == 0))
                return IsBlocked(new IPAddress(b[12..]), sistemaPrueba);
            // ::, ::a.b.c.d y demás direcciones que empiezan con ceros: no son destinos válidos.
            if (b.Take(10).All(x => x == 0)) return true;
            var interna = (b[0] & 0xFE) == 0xFC;           // fc00::/7, red privada
            return interna && !sistemaPrueba;
        }

        return true;
    }

    /// <summary>Conexión del HttpClient: resuelve, revisa cada IP y conecta solo a una IP revisada.</summary>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect(bool sistemaPrueba) =>
        async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host.Trim('[', ']');
            var addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, ct);
            // Si una sola IP del nombre es interna se bloquea todo: no se elige la "buena".
            if (addresses.Length == 0 || addresses.Any(a => IsBlocked(a, sistemaPrueba)))
                throw new DestinationBlockedException($"El host {host} resuelve a una dirección no permitida");

            Exception? last = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    if (ct.IsCancellationRequested) throw;
                    last = ex;
                }
            }
            throw last!;
        };

    /// <summary>
    /// HttpClient de la salida. Sin redirecciones automáticas (una redirección hacia una IP interna
    /// saltaría la revisión), sin cookies, sin proxy del sistema y sin traceparent automático.
    /// </summary>
    public static HttpClient CreateClient(bool sistemaPrueba) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),   // vuelve a revisar el DNS cada tanto
        ConnectCallback = Connect(sistemaPrueba),
        ActivityHeadersPropagator = System.Diagnostics.DistributedContextPropagator.CreateNoOutputPropagator(),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,                     // el tiempo lo controla cada intento
    };
}
