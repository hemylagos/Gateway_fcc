using Fcc.Gateway.Cola;

namespace Fcc.Gateway.Entrega;

/// <summary>Arranque de los roles delivery y reenvio. No usan PostgreSQL, Redis ni YARP, y no publican rutas.</summary>
public static class EntregaApp
{
    public static async Task EjecutarAsync(WebApplicationBuilder builder, string role, string replica)
    {
        var cola = builder.Configuration.GetSection("Cola").Get<ColaOptions>() ?? new ColaOptions();
        if (string.IsNullOrWhiteSpace(cola.Clave)) throw new InvalidOperationException("Falta Cola:Clave");
        if (cola.Colas is < 1 or > 64) throw new InvalidOperationException("Cola:Colas va de 1 a 64");
        if (role == "reenvio")
        {
            Environment.ExitCode = await Reenvio.EjecutarAsync(cola, builder.Configuration.GetValue<bool>("Reenvio:Confirmar"));
            return;
        }

        var opciones = builder.Configuration.GetSection("Entrega").Get<EntregaOptions>() ?? new EntregaOptions();
        opciones.Validar();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(25));
        builder.Services.AddSingleton(cola);
        builder.Services.AddSingleton(opciones);
        builder.Services.AddSingleton(new Freno(opciones.FrenoFallidos, TimeSpan.FromSeconds(opciones.FrenoSegundos), () => DateTimeOffset.UtcNow));
        builder.Services.AddSingleton(sp => new Entregador(Entregador.CrearCliente(), opciones, sp.GetRequiredService<Freno>(), sp.GetRequiredService<ILogger<Entregador>>()));
        builder.Services.AddSingleton<EntregaWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<EntregaWorker>());

        var app = builder.Build();
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
        app.MapGet("/readyz", (EntregaWorker w) => w.Conectado
            ? Results.Ok(new { status = "ready" }) : Results.Json(new { status = "queue_unavailable" }, statusCode: 503));
        app.MapGet("/edge/status", (EntregaWorker w, Entregador e, Freno f) => Results.Ok(new
        {
            replica,
            role,
            conectada = w.Conectado,
            fccDisponible = e.FccDisponible,
            detenida = f.Detenida,
            pendientes = w.Pendientes,
            enMano = w.EnMano,
            masAntiguoSegundos = w.MasAntiguoSegundos,
            fallidos = w.Fallidos,
            entregados = w.Entregados,
            enviadosAFallidos = w.AFallidos,
            ultimaEntregaUtc = w.UltimaEntrega,
        }));
        await app.RunAsync();
    }
}
