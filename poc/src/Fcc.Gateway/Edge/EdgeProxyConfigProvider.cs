using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;

namespace Fcc.Gateway.Edge;

/// <summary>
/// Proveedor de configuración de YARP alimentado desde PostgreSQL.
///
/// Evita el problema de "la ruta nueva no se reconoce hasta reiniciar" (ADR-021 D5):
///   1. Cada publicación crea una instancia NUEVA de IProxyConfig con su propio CancellationTokenSource.
///   2. Primero se reemplaza la referencia y DESPUÉS se cancela el token de la configuración anterior.
///      YARP escucha el token de la configuración que ya leyó; al cancelarlo vuelve a llamar a GetConfig()
///      y recibe la nueva.
///   3. La validación por elemento ocurre antes (EdgeConfigLoader), así YARP nunca rechaza la actualización completa.
/// </summary>
public sealed class EdgeProxyConfigProvider : IProxyConfigProvider
{
    private volatile EdgeProxyConfig _current = new([], []);

    public IProxyConfig GetConfig() => _current;

    public void Publish(IReadOnlyList<RouteConfig> routes, IReadOnlyList<ClusterConfig> clusters)
    {
        var previous = _current;
        _current = new EdgeProxyConfig(routes, clusters);
        previous.SignalChange();
    }

    private sealed class EdgeProxyConfig : IProxyConfig
    {
        private readonly CancellationTokenSource _cts = new();

        public EdgeProxyConfig(IReadOnlyList<RouteConfig> routes, IReadOnlyList<ClusterConfig> clusters)
        {
            Routes = routes;
            Clusters = clusters;
            ChangeToken = new CancellationChangeToken(_cts.Token);
        }

        public IReadOnlyList<RouteConfig> Routes { get; }
        public IReadOnlyList<ClusterConfig> Clusters { get; }
        public IChangeToken ChangeToken { get; }

        public void SignalChange() => _cts.Cancel();
    }
}
