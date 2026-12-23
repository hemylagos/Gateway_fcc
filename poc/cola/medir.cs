// Mide la cola de entrada contra echo (CAMBIOS-GATEWAY-12, etapa 4). Compara versiones en una misma máquina; no es la
// capacidad de producción. Necesita la cola encendida: docker compose --profile cola up -d
// Uso, desde la carpeta poc:
//   dotnet run cola/medir.cs                          60 s a 50 por segundo
//   dotnet run cola/medir.cs -- --caido               igual, con FCC caído, y cuánto tarda en vaciarse la cola al volver
//   dotnet run cola/medir.cs -- --demora 500 --segundos 20     FCC tarda 500 ms: cuántos por segundo entrega
#:property PublishAot=false
using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

int Arg(string n, int d) => Array.IndexOf(args, n) is >= 0 and var i ? int.Parse(args[i + 1]) : d;
var segundos = Arg("--segundos", 60);
var ritmo = Arg("--ritmo", 50);
var demora = Arg("--demora", 0);
var caido = args.Contains("--caido");
var mas = Arg("--puertos", 0);                       // se suma a cada puerto, para otra copia del stack
string Url(int puerto) => $"http://127.0.0.1:{puerto + mas}";

var secreto = File.ReadLines(".env").First(l => l.StartsWith("META_APP_SECRET=")).Split('=', 2)[1].Trim();
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
Task Eco(object o) => http.PostAsJsonAsync(Url(8090) + "/_prueba", o);
async Task<int> Llegaron() => int.Parse(await http.GetStringAsync(Url(8090) + "/_prueba/cantidad"));
async Task<JsonElement> Worker() => await http.GetFromJsonAsync<JsonElement>(Url(8084) + "/edge/status");

if (!(await http.GetFromJsonAsync<JsonElement>(Url(8081) + "/edge/status")).GetProperty("cola").GetProperty("conectada").GetBoolean())
{
    Console.WriteLine("La cola está apagada o RabbitMQ no responde.");
    return 1;
}
await http.DeleteAsync(Url(8090) + "/_prueba/recibidos");
try
{
    await Eco(caido ? new { Codigo = 503, Salud = 503, DemoraMs = 0 } : new { Codigo = 200, Salud = 200, DemoraMs = demora });
    var total = segundos * ritmo;
    var ms = new double[total];
    var malos = 0;
    async Task Enviar(int n)
    {
        var cuerpo = Encoding.UTF8.GetBytes($$$"""{"object":"whatsapp_business_account","entry":[{"id":"w","changes":[{"field":"messages","value":{"metadata":{"phone_number_id":"110000000000001"},"messages":[{"from":"{{{50400000000 + n % 500}}}","id":"medir-{{{n}}}","type":"text","text":{"body":"prueba"}}]}}]}]}""");
        using var req = new HttpRequestMessage(HttpMethod.Post, Url(8080) + "/webhooks/meta") { Content = new ByteArrayContent(cuerpo) };
        req.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secreto), cuerpo)));
        var t = Stopwatch.GetTimestamp();
        try { using var r = await http.SendAsync(req); if ((int)r.StatusCode != 200) Interlocked.Increment(ref malos); }
        catch (Exception) { Interlocked.Increment(ref malos); }
        ms[n] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }
    var envios = new Task[total];
    var reloj = Stopwatch.StartNew();
    for (var n = 0; n < total; n++)
    {
        // A ritmo fijo, sin esperar la respuesta del anterior: así un atasco se nota.
        var falta = TimeSpan.FromSeconds((double)n / ritmo) - reloj.Elapsed;
        if (falta > TimeSpan.Zero) await Task.Delay(falta);
        envios[n] = Enviar(n);
    }
    var entregados = await Llegaron();
    var duro = reloj.Elapsed.TotalSeconds;
    await Task.WhenAll(envios);
    Array.Sort(ms);
    Console.WriteLine($"Envíos: {total} en {duro:0} s ({total / duro:0}/s). Sin 200: {malos}");
    Console.WriteLine($"Respuesta a Meta: p50 {ms[total / 2]:0.0} ms, p99 {ms[(int)(total * 0.99)]:0.0} ms, máxima {ms[^1]:0.0} ms (meta: p99 <= 250)");
    Console.WriteLine($"Entregados a FCC en ese tiempo: {entregados} ({entregados / duro:0.0}/s)");

    if (caido || demora == 0)
    {
        await Eco(new { Codigo = 200, Salud = 200, DemoraMs = demora });
        var vuelve = Stopwatch.StartNew();
        double? primero = null;
        while (vuelve.Elapsed < TimeSpan.FromSeconds(150))
        {
            var n = await Llegaron();
            if (n > entregados) primero ??= vuelve.Elapsed.TotalSeconds;
            if (n >= total - malos) break;
            await Task.Delay(100);
        }
        Console.WriteLine($"Cola vacía {vuelve.Elapsed.TotalSeconds:0.0} s después{(caido ? $" de que FCC volvió (el primero, a los {primero:0.0} s)" : "")}. Llegaron {await Llegaron()} de {total - malos}");
    }
    Console.WriteLine($"Fallidos: {(await Worker()).GetProperty("fallidos")}");
}
finally
{
    await Eco(new { Codigo = 200, Salud = 200, DemoraMs = 0 });
}
return 0;
