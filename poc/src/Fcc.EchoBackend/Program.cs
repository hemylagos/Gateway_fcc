// Backend de prueba: hace de receptor de ingesta y de API, y de ERP en la demo de la salida.
// Devuelve lo que el gateway le entregó para que la demo pueda comprobar tenant, encabezados y correlación.
// De la credencial solo devuelve su hash: así la demo comprueba que llegó sin que la clave salga en la respuesta.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var name = builder.Configuration["Echo:Name"] ?? "echo";

// Para probar la entrega desde la cola (CAMBIOS-GATEWAY-12): POST /_prueba cambia lo que responde a /webhooks y a /health,
// y GET /_prueba/recibidos dice qué webhooks aceptó (solo el hash del cuerpo); con ?traza=, los de esa traza. El gateway no tiene ninguna ruta hacia aquí.
var prueba = new Prueba();
var recibidos = new System.Collections.Concurrent.ConcurrentQueue<Recibido>();
app.MapPost("/_prueba", (Prueba p) => { prueba = p; return Results.Ok(p); });
app.MapGet("/_prueba/recibidos", (string? traza) => recibidos.Where(r => traza is null || r.Traceparent.Contains(traza)));
app.MapGet("/_prueba/cantidad", () => recibidos.Count);
app.MapDelete("/_prueba/recibidos", () => recibidos.Clear());
app.MapGet("/health", () => Results.StatusCode(prueba.Salud));

app.Map("/{**path}", async (HttpContext ctx) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync();
    if (ctx.Request.Path.StartsWithSegments("/webhooks"))
    {
        var p = prueba;
        if (p.DemoraMs > 0) await Task.Delay(p.DemoraMs, ctx.RequestAborted);
        var codigo = p.SiContiene is { Length: > 0 } t && !body.Contains(t) ? 200 : p.Codigo;
        if (codigo != 200) return Results.StatusCode(codigo);
        if (recibidos.Count < 20_000)
            recibidos.Enqueue(new Recibido(name, ctx.Request.Path,
                Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))),
                ctx.Request.Headers["X-Hub-Signature-256"].ToString(),
                ctx.Request.Headers["traceparent"].ToString(),
                ctx.Request.Headers.Where(h => h.Key.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key, h => h.Value.ToString())));
    }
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

/// <summary>Qué responder a /webhooks. Con SiContiene, solo a los que traen ese texto; los demás, 200.</summary>
internal sealed record Prueba(int Codigo = 200, int Salud = 200, int DemoraMs = 0, string? SiContiene = null);

internal sealed record Recibido(string Backend, string? Path, string Sha256, string Firma, string Traceparent, Dictionary<string, string> Fcc);
