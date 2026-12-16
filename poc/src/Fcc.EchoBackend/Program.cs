// Backend de prueba: hace de receptor de ingesta y de API.
// Devuelve lo que el gateway le entregó para que la demo pueda comprobar tenant, encabezados y correlación.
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
        traceparent = ctx.Request.Headers["traceparent"].ToString(),
        fcc = ctx.Request.Headers
            .Where(h => h.Key.StartsWith("X-Fcc-", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => h.Value.ToString()),
    });
});

app.Run();
