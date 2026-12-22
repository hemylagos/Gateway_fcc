namespace Fcc.Gateway.Cola;

public static class ColaExtensions
{
    /// <summary>Con Cola:Activa en false (por defecto) no registra nada: el gateway se comporta como siempre.</summary>
    public static IServiceCollection AddColaEntrada(this IServiceCollection services, IConfiguration configuration)
    {
        var opciones = configuration.GetSection("Cola").Get<ColaOptions>() ?? new ColaOptions();
        if (!opciones.Activa) return services;
        if (string.IsNullOrWhiteSpace(opciones.Clave)) throw new InvalidOperationException("Falta Cola:Clave (COLA_PUB_PASSWORD)");
        if (opciones.Colas is < 1 or > 64) throw new InvalidOperationException("Cola:Colas va de 1 a 64");
        if (opciones.ConfirmacionMs is < 100 or > 10000) throw new InvalidOperationException("Cola:ConfirmacionMs va de 100 a 10000");
        if (opciones.Canales is < 1 or > 256) throw new InvalidOperationException("Cola:Canales va de 1 a 256");

        services.AddSingleton(opciones);
        services.AddSingleton<ColaRabbit>();
        services.AddSingleton<IColaEntrada>(sp => sp.GetRequiredService<ColaRabbit>());
        services.AddHostedService(sp => sp.GetRequiredService<ColaRabbit>());
        return services;
    }
}
