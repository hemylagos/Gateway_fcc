namespace Fcc.Gateway.Entrega;

/// <summary>
/// Si varios mensajes seguidos terminan en fallidos, el problema no son los mensajes (p. ej., FCC con otro secreto de
/// Meta los rechaza todos). Detiene la entrega y prueba con uno cada cierto tiempo hasta que FCC acepte alguno.
/// </summary>
public sealed class Freno(int fallidosSeguidos, TimeSpan entrePruebas, Func<DateTimeOffset> ahora)
{
    private readonly Lock _candado = new();
    private int _seguidos;
    private bool _probando;
    private DateTimeOffset _proxima;

    public bool Detenida { get; private set; }

    /// <summary>true: se puede enviar. Detenida, solo pasa uno a la vez, y cada tanto.</summary>
    public bool Pasar()
    {
        lock (_candado)
        {
            if (!Detenida) return true;
            if (_probando || ahora() < _proxima) return false;
            return _probando = true;
        }
    }

    /// <summary>FCC aceptó un mensaje. Devuelve true si con eso se reanuda la entrega.</summary>
    public bool Aceptado()
    {
        lock (_candado)
        {
            var reanuda = Detenida;
            (_seguidos, _probando, Detenida) = (0, false, false);
            return reanuda;
        }
    }

    /// <summary>Un mensaje va a fallidos. Devuelve true si con ese se detiene la entrega.</summary>
    public bool Fallido()
    {
        lock (_candado)
        {
            Reprogramar();
            if (++_seguidos < fallidosSeguidos || Detenida) return false;
            return Detenida = true;
        }
    }

    /// <summary>El intento no dijo nada del mensaje (FCC caído, o se va a repetir).</summary>
    public void SinVeredicto()
    {
        lock (_candado) Reprogramar();
    }

    private void Reprogramar() => (_probando, _proxima) = (false, ahora() + entrePruebas);
}
