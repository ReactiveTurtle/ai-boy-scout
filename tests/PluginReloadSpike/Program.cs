using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PluginReloadProbe;
using PluginReloadSpike;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--diagnose-unload", var diagnosisRoot]) { await UnloadDiagnosis.RunAsync(Path.GetFullPath(diagnosisRoot)); return; }
var requireUnload = args is ["--require-unload", _];
var packageRoot = args switch { [var path] => path, ["--require-unload", var path] => path, _ => throw new ArgumentException("Pass the owned isolated fixture directory.") };
var root = Path.GetFullPath(packageRoot);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = timeout.Token;
var coreId = Guid.NewGuid().ToString("N");
var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
await File.WriteAllTextAsync(Path.Combine(data, "user-state.txt"), "pending-intent-preserved", token);
var host = new ProbeHost(coreId, data);
var otherHost = new ProbeHost(coreId, data);
await using var slot = new ReloadSlot(host);
await using var other = new ReloadSlot(otherHost);
await slot.StartAsync(Path.Combine(root, "v1"), token);
await other.StartAsync(Path.Combine(root, "v1"), token);
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
await using var app = builder.Build();
app.MapGet("/core", () => new { coreId, processId = Environment.ProcessId });
app.Map("/plugins/proof", branch => branch.Run(slot.InvokeAsync));
app.Map("/plugins/other", branch => branch.Run(other.InvokeAsync));
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
try
{
var coreBefore = await http.GetStringAsync("/core", token);
var old = await Read("proof"); var stable = await Read("other");
Check(old.Version == "1.0.0.0", "Old DLL did not execute");
var again = await Read("proof");
Check(old.SingletonId == again.SingletonId && old.ScopeId != again.ScopeId, "Singleton/scoped lifetimes not preserved");
Check((await http.GetAsync("/plugins/proof/old-only", token)).StatusCode == HttpStatusCode.OK, "Old route absent");

var invalid = await slot.TryReloadAsync(Path.Combine(root, "missing-package"), TimeSpan.FromSeconds(1), token);
Check(invalid.State == "invalid-package" && (await Read("proof")).SingletonId == old.SingletonId, "Invalid package affected old generation");

// Prove HTTP and host-to-plugin callback leases independently, not one hiding the other.
var calls = host.Block("call:1.0.0.0");
var holdingHttp = http.GetFromJsonAsync<ProbeReply>("/plugins/proof/hold", token);
await calls.Entered.Task.WaitAsync(token);
var busy = await slot.TryReloadAsync(Path.Combine(root, "v2"), TimeSpan.FromMilliseconds(150), token);
Check(busy.State == "busy-calls" && slot.State == "running", "Busy calls were not deferred safely");
Check(host.Count("worker-stopped", "1.0.0.0") == 0 && host.Count("singleton-disposed", "1.0.0.0") == 0, "Busy generation was stopped/disposed");
calls.Released.SetResult();
Check((await holdingHttp)!.SingletonId == old.SingletonId, "Old HTTP call crossed into new generation");
var callback = host.Block("call:1.0.0.0");
var holdingCallback = slot.CapabilityAsync(true, token);
await callback.Entered.Task.WaitAsync(token);
busy = await slot.TryReloadAsync(Path.Combine(root, "v2"), TimeSpan.FromMilliseconds(150), token);
Check(busy.State == "busy-calls" && host.Count("worker-stopped", "1.0.0.0") == 0, "Host callback did not retain the generation");
callback.Released.SetResult();
Check((await holdingCallback).SingletonId == old.SingletonId, "Old callback crossed into new generation");

// A blocked old worker must not overlap with a newly started worker.
var worker = host.Block("worker-stop:1.0.0.0");
var replacing = slot.TryReloadAsync(Path.Combine(root, "v2"), TimeSpan.FromMilliseconds(300), token);
await worker.Entered.Task.WaitAsync(token);
Check((await http.GetAsync("/plugins/proof/version", token)).StatusCode == HttpStatusCode.ServiceUnavailable, "Draining slot admitted a new request");
Check((await Read("other")).SingletonId == stable.SingletonId && await http.GetStringAsync("/core", token) == coreBefore, "Plugin reload blocked/restarted unrelated core/plugin");
var blocked = await replacing;
Check(blocked.State == "busy-worker" && slot.State == "blocked-worker", "Incomplete worker shutdown was mistaken for success");
Check(host.Count("worker-started", "1.1.0.0") == 0 && host.Count("singleton-disposed", "1.0.0.0") == 0, "Started new writer/disposed old services before worker exit");
worker.Released.SetResult();
var replaced = await slot.TryReloadAsync(Path.Combine(root, "v2"), TimeSpan.FromSeconds(5), token);
Check(replaced.State == "reloaded", "Reload after release failed");
var fresh = await Read("proof");
Check(fresh.Version == "1.1.0.0" && fresh.SingletonId != old.SingletonId && fresh.CoreId == old.CoreId, "New DLL/DI/host bridge not confirmed");
Check(fresh.DurableState == "pending-intent-preserved", "Reload lost durable intent");
Check(host.Count("worker-stopped", "1.0.0.0") == 1 && host.Count("worker-disposed", "1.0.0.0") == 1 && host.Count("singleton-disposed", "1.0.0.0") == 1, "Old worker/singleton lifecycle not completed exactly once");
Check((await http.GetAsync("/plugins/proof/old-only", token)).StatusCode == HttpStatusCode.NotFound && (await http.GetAsync("/plugins/proof/new-only", token)).StatusCode == HttpStatusCode.OK, "Stale route or missing new route");
Check((await slot.CapabilityAsync(false, token)).Version == "1.1.0.0", "Host capability proxy retained old implementation");
Check((await Read("other")).SingletonId == stable.SingletonId && await http.GetStringAsync("/core", token) == coreBefore, "Unrelated core/plugin changed");

// Collection is evidence, not an assumption: ASP.NET/DI can hold dynamic types in caches.
var weak = replaced.PreviousContext!;
for (var attempt = 0; attempt < 20 && weak.IsAlive; attempt++) Collect();
var collectibleUnloaded = !weak.IsAlive;
var retired = new List<WeakReference> { weak };
if (requireUnload)
{
    Check(collectibleUnloaded, "Fixed generation still retains the original code in memory");
    for (var round = 0; round < 5; round++)
    {
        var folder = round % 2 == 0 ? "v1" : "v2";
        var expected = folder == "v1" ? "1.0.0.0" : "1.1.0.0";
        var replacement = await slot.TryReloadAsync(Path.Combine(root, folder), TimeSpan.FromSeconds(5), token);
        Check(replacement.State == "reloaded", "Repeated reload failed");
        retired.Add(replacement.PreviousContext!);
        var current = await Read("proof");
        Check(current.Version == expected && current.DurableState == "pending-intent-preserved", "Repeated reload lost DLL version/data");
        Check((await Read("other")).SingletonId == stable.SingletonId && await http.GetStringAsync("/core", token) == coreBefore, "Repeated reload affected another plugin/core");
        for (var attempt = 0; attempt < 20 && retired.Any(item => item.IsAlive); attempt++) Collect();
        Check(retired.All(item => !item.IsAlive), "Retired plugin contexts accumulated after reload " + (round + 2));
    }
}
var result = new
{
    passed = true, processId = Environment.ProcessId, coreId, oldDll = old.Version, newDll = fresh.Version,
    httpAndCallbackDrain = true, workerTimeoutBlocksReplacement = true, isolatedOtherPlugin = true,
    durableIntentPreserved = true, routesReplaced = true, collectibleUnloaded,
    unloadRequired = requireUnload, retiredGenerations = retired.Count, collectedGenerations = retired.Count(item => !item.IsAlive),
    scope = "Test fixture only; no installed plugin, production lifecycle or deploy queues changed"
};
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS isolated DLL/HTTP/DI/worker generation replacement without host restart. Collectible unloaded: " + collectibleUnloaded);
Console.WriteLine(Path.Combine(root, "result.json"));
}
finally
{
    host.ReleaseAll(); otherHost.ReleaseAll();
    http.CancelPendingRequests();
    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await app.StopAsync(shutdown.Token);
}

async Task<ProbeReply> Read(string id) => await http.GetFromJsonAsync<ProbeReply>("/plugins/" + id + "/version", token) ?? throw new Exception("Empty reply");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
[MethodImpl(MethodImplOptions.NoInlining)]
static void Collect() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
