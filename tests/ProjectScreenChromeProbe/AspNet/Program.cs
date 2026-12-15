using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
if (args.Length != 2) throw new Exception("Pass the owned output and identical HTML file.");
var output = Path.GetFullPath(args[0]);
var document = await File.ReadAllBytesAsync(Path.GetFullPath(args[1]));
var requests = new ConcurrentQueue<object>();
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
await using var app = builder.Build();
app.MapGet("/probe", (HttpContext http) =>
{
    requests.Enqueue(new { at = DateTimeOffset.UtcNow, path = http.Request.Path.Value, leg = http.Request.Query["leg"].ToString(), method = http.Request.Method, userAgent = http.Request.Headers.UserAgent.ToString() });
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers.Connection = "close";
    return Results.Bytes(document, "text/html; charset=utf-8");
});
app.MapGet("/_probe/requests", () => requests.ToArray());
await app.StartAsync();
Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, "aspnet-server.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), processId = Environment.ProcessId, sha256 = Convert.ToHexString(SHA256.HashData(document)) }));
await app.WaitForShutdownAsync();
