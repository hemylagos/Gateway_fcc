// Backend de prueba: hace de receptor de ingesta y de API, y de ERP en la demo de la salida.
// Devuelve lo que el gateway le entregó para que la demo pueda comprobar tenant, encabezados y correlación.
// De la credencial solo devuelve su hash: así la demo comprueba que llegó sin que la clave salga en la respuesta.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var name = builder.Configuration["Echo:Name"] ?? "echo";

app.Map("/{**path}", async (HttpContext ctx) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync();
    return Results.Ok(new
    {
        backend = name,
        method = ctx.Request.Method,
        path = ctx.Request.Path.Value,
        bodyLength = body.Length,
        stored = true,
        query = ctx.Request.QueryString.Value,
        traceparent = ctx.Request.Headers["traceparent"].ToString(),
        headers = ctx.Request.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
        apiKeySha256 = ctx.Request.Headers["X-Api-Key"].ToString() is { Length: > 0 } k
            ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(k)))
            : null,
        authorizationSha256 = ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } a
            ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a)))
            : null,
        fcc = ctx.Request.Headers
            .Where(h => h.Key.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => h.Value.ToString()),
    });
});

app.Run();
