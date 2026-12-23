namespace Fcc.Gateway.Entrega;

/// <summary>Rol delivery: toma los webhooks de Meta de la cola y los entrega a FCC (CAMBIOS-GATEWAY-12, etapa 2).</summary>
public sealed record EntregaOptions
{
    /// <summary>Dirección de FCC, sin ruta: se le agrega la misma con la que llegó el webhook.</summary>
    public string Destino { get; init; } = "";
    public string Salud { get; init; } = "/health";
    public int TiempoMs { get; init; } = 30_000;
    /// <summary>Con FCC caído este tiempo, el mensaje vuelve a su cola y se espera a que FCC responda.</summary>
    public int SoltarSegundos { get; init; } = 300;
    /// <summary>Mensajes seguidos a fallidos, sin ninguno bueno en medio, para detener la entrega.</summary>
    public int FrenoFallidos { get; init; } = 5;
    /// <summary>Con la entrega detenida, cada cuánto se prueba con un mensaje.</summary>
    public int FrenoSegundos { get; init; } = 60;

    public void Validar()
    {
        if (!Uri.TryCreate(Destino, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.PathAndQuery != "/" || u.UserInfo != "")
            throw new InvalidOperationException("Entrega:Destino tiene que ser una dirección http o https sin ruta, p. ej. http://echo:8080");
        if (!Salud.StartsWith('/')) throw new InvalidOperationException("Entrega:Salud empieza con /");
        if (TiempoMs is < 100 or > 120_000) throw new InvalidOperationException("Entrega:TiempoMs va de 100 a 120000");
        // RabbitMQ corta al consumidor que tarda más de 30 minutos en confirmar.
        if (SoltarSegundos is < 1 or > 900) throw new InvalidOperationException("Entrega:SoltarSegundos va de 1 a 900");
        if (FrenoFallidos < 1 || FrenoSegundos < 1) throw new InvalidOperationException("Entrega:FrenoFallidos y Entrega:FrenoSegundos van de 1 en adelante");
    }
}

/// <summary>Un webhook sacado de la cola. Encabezados: solo los que se reenvían a FCC.</summary>
public sealed record MensajeCola(string Id, string Ruta, string? ContentType, IReadOnlyDictionary<string, string> Encabezados, byte[] Cuerpo);
