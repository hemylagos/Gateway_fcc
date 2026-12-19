using System.Diagnostics;
using System.Threading.RateLimiting;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Pipeline;
using Fcc.Gateway.RateLimiting;
using Fcc.Gateway.Salida;
using Fcc.Gateway.Security;
using Microsoft.AspNetCore.HttpOverrides;
using StackExchange.Redis;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
var replica = builder.Configuration["Edge:Replica"] ?? Environment.MachineName;
// Mismo binario, dos roles (ADR-021 D6): ingress, la entrada desde internet; egress, la salida de FCC hacia el ERP.
var role = EdgeRole.Get(builder.Configuration);
var egress = role == "egress";

// Sin estos secretos la entrada no arranca: un secreto vacío aceptaría firmas falsas.
if (!egress)
    foreach (var key in new[] { "Meta:AppSecret", "Meta:VerifyToken" })
        if (string.IsNullOrWhiteSpace(builder.Configuration[key]))
            throw new InvalidOperationException($"Falta {key}");

// IP real del cliente: solo se acepta X-Forwarded-For si viene de un proxy de confianza (en AWS, las subredes del ALB).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    o.ForwardLimit = 1;
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
    foreach (var cidr in (builder.Configuration["Edge:TrustedProxies"] ?? "")
                 .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
});

// Entrada: no se confía en la traza que llega de afuera, cada llamada inicia la suya (ADR-021 D8).
// Salida: la llamada viene de FCC, que es interno, y su traza se continúa (CAMBIOS-GATEWAY-6, 1.1).
if (!egress)
    builder.Services.AddSingleton<DistributedContextPropagator, IgnoreInboundTracePropagator>();

// Garantiza que cada llamada tenga una Activity (traceparent W3C) aunque no haya exportador configurado.
ActivitySource.AddActivityListener(new ActivityListener
{
    ShouldListenTo = s => s.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || s.Name.StartsWith("Yarp", StringComparison.Ordinal),
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
});

builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(20));

// ---------- configuración desde PostgreSQL ----------
builder.Services.AddSingleton(new EdgeState { Replica = replica });
builder.Services.AddSingleton<EdgeProxyConfigProvider>();
builder.Services.AddSingleton<IProxyConfigProvider>(sp => sp.GetRequiredService<EdgeProxyConfigProvider>());
builder.Services.AddReverseProxy();
builder.Services.AddHostedService<EdgeConfigLoader>();

if (egress)
{
    builder.Services.AddSalida(builder.Configuration);
}
else
{
    // ---------- límites ----------
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var options = ConfigurationOptions.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379");
        options.AbortOnConnectFail = false;      // el gateway arranca aunque Redis esté caído
        options.ConnectTimeout = 1000;
        options.SyncTimeout = 250;
        options.AsyncTimeout = 250;
        return ConnectionMultiplexer.Connect(options);
    });
    builder.Services.AddSingleton<TenantRateLimiter>();

    // Límite global de protección por IP, independiente del tenant (SPEC-008 RF-05).
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        {
            // Meta tiene su propio contador: el ruido en otras rutas no le quita cupo.
            var meta = ctx.Request.Path.StartsWithSegments("/webhooks/meta");
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(
                (meta ? "meta:" : "ip:") + ip,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = meta
                        ? builder.Configuration.GetValue("Edge:MetaPerIpPerMinute", 60000)
                        : builder.Configuration.GetValue("Edge:GlobalPerIpPerMinute", 6000),
                    Window = TimeSpan.FromMinutes(1),
                });
        });
    });

    // JWT de la API (SPEC-008 RF-02).
    builder.Services.AddSingleton<JwtVerifier>();
}

// ---------- registro ------------
builder.Services.AddSingleton<TrafficLog>();
builder.Services.AddHostedService<TrafficLogWriter>();

var app = builder.Build();

if (!egress)
{
    app.UseForwardedHeaders();   // antes del límite por IP
    app.UseRateLimiter();
}

// Salud (SPEC-008 RF-08): Redis o PostgreSQL caídos no sacan a la réplica, porque ambos tienen degradación.
// Sin límite por IP: si el balanceador recibe 429 aquí, sacaría de servicio a la réplica.
app.MapGet("/healthz", () => Results.Ok(new { status = "alive" })).DisableRateLimiting();
app.MapGet("/readyz", (EdgeState s) => s.Data.Version > 0
    ? Results.Ok(new { status = "ready", version = s.Data.Version })
    : Results.Json(new { status = "no_config" }, statusCode: 503)).DisableRateLimiting();

// Estado de la réplica para la prueba de concepto. En producción va solo por la red interna.
app.MapGet("/edge/status", (EdgeState s, IServiceProvider sp) => Results.Ok(new
{
    replica = s.Replica,
    role,
    configVersion = s.Data.Version,
    routesPublishedAtVersion = s.RouteFingerprintVersion,
    routes = s.RouteCount,
    clusters = s.ClusterCount,
    tenants = s.Data.Tenants.Count,
    channelBindings = s.Data.ChannelBindings.Count,
    connections = s.Data.Connections.Count,
    outboundConnections = s.Data.Outbound.Count,
    serviceKeys = s.Data.ServiceKeys.Count,
    circuitsOpen = sp.GetService<CircuitBreakers>()?.OpenCount,
    excluded = s.Excluded,
    listenConnected = s.ListenConnected,
    rateLimitDegraded = s.RateLimitDegraded,
    logDropped = Interlocked.Read(ref s.LogDropped),
    lastReloadUtc = s.LastReloadUtc,
    lastReloadError = s.LastReloadError,
}));

if (egress)
{
    // Salida: solo /salida/... (más salud y estado). Este puerto no pasa por el balanceador ni por el túnel.
    app.MapSalida();
}
else
{
    // Verificación de suscripción de Meta (GET). El POST lo atiende la ruta de YARP (solo POST).
    app.MapGet("/webhooks/meta", (HttpRequest req, IConfiguration cfg) =>
        req.Query["hub.mode"] == "subscribe" && req.Query["hub.verify_token"] == cfg["Meta:VerifyToken"]
            ? Results.Text(req.Query["hub.challenge"].ToString())
            : Results.StatusCode(403));

    // La salida no existe en la entrada, aunque alguien cree una ruta que la cubra.
    app.Map("/salida/{**rest}", () => Results.NotFound());

    app.MapReverseProxy(proxy =>
    {
        proxy.UseMiddleware<EdgeMiddleware>();
    });
}

app.Run();




///arranque conecta todos los servicios y luego se queda escuchando peticiones. El proxy de YARP se encarga de enrutar las peticiones a los microservicios de backend según la configuración que se carga desde PostgreSQL.