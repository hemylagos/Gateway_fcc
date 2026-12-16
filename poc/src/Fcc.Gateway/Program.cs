using System.Diagnostics;
using System.Threading.RateLimiting;
using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;
using Fcc.Gateway.Pipeline;
using Fcc.Gateway.RateLimiting;
using StackExchange.Redis;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
var replica = builder.Configuration["Edge:Replica"] ?? Environment.MachineName;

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
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("Edge:GlobalPerIpPerMinute", 6000),
                Window = TimeSpan.FromMinutes(1),
            }));
});

// ---------- registro ------------
builder.Services.AddSingleton<TrafficLog>();
builder.Services.AddHostedService<TrafficLogWriter>();

var app = builder.Build();

app.UseRateLimiter();

// Salud (SPEC-008 RF-08): Redis o PostgreSQL caídos no sacan a la réplica, porque ambos tienen degradación.
app.MapGet("/healthz", () => Results.Ok(new { status = "alive" }));
app.MapGet("/readyz", (EdgeState s) => s.Data.Version > 0
    ? Results.Ok(new { status = "ready", version = s.Data.Version })
    : Results.Json(new { status = "no_config" }, statusCode: 503));

// Estado de la réplica para la prueba de concepto. En producción va solo por la red interna.
app.MapGet("/edge/status", (EdgeState s) => Results.Ok(new
{
    replica = s.Replica,
    configVersion = s.Data.Version,
    routesPublishedAtVersion = s.RouteFingerprintVersion,
    routes = s.RouteCount,
    clusters = s.ClusterCount,
    tenants = s.Data.Tenants.Count,
    channelBindings = s.Data.ChannelBindings.Count,
    connections = s.Data.Connections.Count,
    excluded = s.Excluded,
    listenConnected = s.ListenConnected,
    rateLimitDegraded = s.RateLimitDegraded,
    logDropped = Interlocked.Read(ref s.LogDropped),
    lastReloadUtc = s.LastReloadUtc,
    lastReloadError = s.LastReloadError,
}));

// Verificación de suscripción de Meta (GET). El POST lo atiende la ruta de YARP (solo POST).
app.MapGet("/webhooks/meta", (HttpRequest req, IConfiguration cfg) =>
    req.Query["hub.mode"] == "subscribe" && req.Query["hub.verify_token"] == cfg["Meta:VerifyToken"]
        ? Results.Text(req.Query["hub.challenge"].ToString())
        : Results.StatusCode(403));

app.MapReverseProxy(proxy =>
{
    proxy.UseMiddleware<EdgeMiddleware>();
});

app.Run();




///arranque conecta todos los servicios y luego se queda escuchando peticiones. El proxy de YARP se encarga de enrutar las peticiones a los microservicios de backend según la configuración que se carga desde PostgreSQL.