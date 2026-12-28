using System.Text;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using BadHttpRequestException = Microsoft.AspNetCore.Http.BadHttpRequestException;

namespace Fcc.Gateway.Pipeline;

public static class Errores
{
    /// <summary>
    /// Código y error de una excepción que nadie atendió. Hay que ponerlos antes de escribir el registro: el servidor
    /// cambia el código a 500 después, y la llamada quedaba guardada como 200 (AV-20).
    /// </summary>
    public static (int Status, string Error) Clasificar(HttpContext ctx, Exception ex) =>
        ctx.RequestAborted.IsCancellationRequested || ClienteCorto(ex) ? (StatusCodes.Status499ClientClosedRequest, "client_closed")
        : ex is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } ? (StatusCodes.Status413PayloadTooLarge, "body_too_large")
        : ex is BadHttpRequestException mala ? (mala.StatusCode, "bad_request")
        : (StatusCodes.Status500InternalServerError, "internal_error");

    /// <summary>
    /// Kestrel avisa el corte de dos formas, y la excepción puede llegar antes que RequestAborted. El cierre a mitad del cuerpo
    /// solo se distingue de otra petición mal formada por su texto; si cambiara, quedaría como bad_request.
    /// </summary>
    private static bool ClienteCorto(Exception ex) =>
        ex is ConnectionResetException or ConnectionAbortedException
        || ex is BadHttpRequestException { Message: "Unexpected end of request content." };

    /// <summary>
    /// Los encabezados de respuesta salen con los mismos bytes con que llegaron de atrás (HttpClient los lee en Latin-1).
    /// Por defecto Kestrel solo acepta ASCII: una tilde en un encabezado del ERP o de FCC terminaba en 500.
    /// </summary>
    public static IServiceCollection AddEncabezadosLatin1(this IServiceCollection services) =>
        services.Configure<KestrelServerOptions>(o => o.ResponseHeaderEncodingSelector = _ => Encoding.Latin1);
}
