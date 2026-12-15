using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.OpenCode;

if (args.Contains("--client-mcp-probe", StringComparer.Ordinal))
{
    await ClientMcpProbe.RunAsync();
    return;
}
if (args.Contains("--refresh-live", StringComparer.Ordinal))
{
    await RefreshContextLive.RunAsync(args[Array.IndexOf(args, "--refresh-live") + 1]);
    return;
}
if (args.Contains("--refresh-fixture", StringComparer.Ordinal))
{
    await RefreshContextSmoke.RunAsync();
    return;
}
if (args.Contains("--protocol-live", StringComparer.Ordinal))
{
    await ProtocolLive.RunAsync();
    return;
}

if (args.Contains("--live", StringComparer.Ordinal))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var connection = await OpenCodeSharedServiceConnection.ConnectAsync(
        OpenCodeSharedServiceConnection.RegistrationPath, timeout.Token);
    using var response = await connection.Client.GetAsync("api/info", timeout.Token);
    response.EnsureSuccessStatusCode();
    using var info = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token));
    Check(info.RootElement.GetProperty("pid").GetInt32() == connection.ProcessId, "Live identity changed.");
    Console.WriteLine($"PASS: C# discovers/authenticates native OpenCode {connection.Version}, PID {connection.ProcessId}; no service lifecycle or business requests issued.");
    return;
}

var root = Path.Combine(Path.GetTempPath(), "opencode", "shared-service-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var registration = Path.Combine(root, "service.json");
const int expectedPid = 4242;
const string password = "fixture-only-not-a-real-credential";
var expectedAuth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
var serverVersion = "2.2.7";
var serverPid = expectedPid;
var status = 200;
var malformed = false;
var rotate = false;
var probes = 0;
var wrongAuth = false;
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
await using var app = builder.Build();
app.MapGet("/api/info", async (HttpContext context) =>
{
    probes++;
    if (context.Request.Headers.Authorization != expectedAuth) wrongAuth = true;
    if (rotate) await File.WriteAllTextAsync(registration,
        JsonSerializer.Serialize(new { id = "replacement", version = "2.2.7", url = "http://127.0.0.1:1", pid = 4343, password }));
    context.Response.StatusCode = status;
    if (status == 302) context.Response.Headers.Location = "/redirect-target";
    if (malformed) await context.Response.WriteAsync("not-json");
    else await context.Response.WriteAsJsonAsync(new { version = serverVersion, pid = serverPid });
});
var redirected = false;
app.MapGet("/redirect-target", () => { redirected = true; return Results.Ok(); });
await app.StartAsync();
var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
try
{
    async Task Save(object value) => await File.WriteAllTextAsync(registration, JsonSerializer.Serialize(value));
    async Task Restore() => await Save(new { id = "fixture", version = "2.2.7", url, pid = expectedPid, password });
    async Task Reject(string scenario)
    {
        try
        {
            using var unexpected = await OpenCodeSharedServiceConnection.ConnectAsync(registration, CancellationToken.None);
        }
        catch (InvalidOperationException error)
        {
            Check(!error.ToString().Contains(password, StringComparison.Ordinal), "Credential leaked in failure.");
            Console.WriteLine("PASS: rejects " + scenario);
            return;
        }
        throw new Exception("Accepted " + scenario);
    }

    await Reject("missing registration");
    await File.WriteAllTextAsync(registration, "invalid JSON " + password);
    await Reject("malformed registration without leaking its contents");
    await Restore();
    using (var connection = await OpenCodeSharedServiceConnection.ConnectAsync(registration, CancellationToken.None))
        Check(connection.Version == "2.2.7" && connection.ProcessId == expectedPid, "Wrong discovered identity.");
    Check(!wrongAuth, "Basic authentication was missing or wrong.");
    Console.WriteLine("PASS: authenticated readiness check on discovered ephemeral port");

    foreach (var invalidUrl in new[] { "https://example.com", "http://example.com", "http://user:password@127.0.0.1", url + "/other", url + "?query=1", url + "#fragment" })
    {
        var before = probes;
        await Save(new { version = "2.2.7", url = invalidUrl, pid = expectedPid, password });
        await Reject("untrusted/invalid endpoint");
        Check(probes == before, "Invalid endpoint received a probe.");
    }
    await Save(new { version = "1.19.3", url, pid = expectedPid, password });
    await Reject("v1 registration");
    await Save(new { version = "2.2.7", url, pid = 0, password });
    await Reject("invalid PID");
    await Save(new { url, pid = expectedPid, password });
    using (var connection = await OpenCodeSharedServiceConnection.ConnectAsync(registration, CancellationToken.None))
        Check(connection.Version == "2.2.7", "Absent optional registration version was rejected.");

    await Restore();
    foreach (var failedStatus in new[] { 401, 503, 302 })
    {
        status = failedStatus;
        await Reject("HTTP " + status);
    }
    Check(!redirected, "Followed redirect with service credentials.");
    status = 200;
    malformed = true;
    await Reject("malformed server info");
    malformed = false;
    serverPid++;
    await Reject("mismatched PID");
    serverPid = expectedPid;
    serverVersion = "1.19.3";
    await Reject("v1 server info");
    serverVersion = "2.2.8";
    await Reject("mismatched version");
    serverVersion = "2.2.7";
    rotate = true;
    await Reject("registration replacement during readiness check");
    rotate = false;
    await Restore();
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    try
    {
        using var unexpected = await OpenCodeSharedServiceConnection.ConnectAsync(registration, cancellation.Token);
        throw new Exception("Cancellation ignored.");
    }
    catch (OperationCanceledException) { Console.WriteLine("PASS: cancellation respected"); }
}
finally
{
    await app.StopAsync();
    Directory.Delete(root, recursive: true); // Only this test's unique fixture directory.
}

await ProtocolFixtures.RunAsync();
await RefreshContextSmoke.RunAsync();

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
