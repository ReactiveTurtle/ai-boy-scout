using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--retirement-evidence"]) { RetirementEvidenceScenario.Run(); return; }
if (args is ["--retirement-artifacts", var retirementArtifacts]) { RetirementEvidenceScenario.VerifyUpdaterArtifacts(retirementArtifacts); return; }
if (args is ["--retirement-startup", var retirementRoot]) { await DurableRuntimeScenario.RunRetirementFenceAsync(retirementRoot); return; }
if (args is ["--maintenance", var maintenanceRoot]) { await MaintenanceScenario.RunAsync(maintenanceRoot); return; }
if (args is ["--maintenance-host", var hostRoot]) { await MaintenanceScenario.ServeAsync(hostRoot); return; }
if (args is ["--maintenance-client", var clientCatalog, .. var clientArguments]) { Environment.ExitCode = await PluginMaintenanceClient.RunAsync(clientCatalog, clientArguments); return; }
if (args is ["--transaction", var transactionRoot]) { await DurableRuntimeScenario.RunAsync(transactionRoot); return; }
if (args is ["--guards", var guardRoot]) { await AssignmentGuardScenario.RunAsync(guardRoot); return; }
if (args is ["--engines", var engineRoot]) { await LaunchEngineScenario.RunAsync(engineRoot); return; }
if (args is ["--restart-admission", var restartRoot]) { await RestartAdmissionScenario.RunAsync(restartRoot); return; }
if (args is ["--retirement-recovery-restart", var retirementRecoveryRoot]) { await RetirementRecoveryRestartScenario.RunAsync(retirementRecoveryRoot); return; }
if (args is ["--imports", var importsRoot]) { await HostImportScenario.RunAsync(importsRoot); return; }
if (args is ["--membership-imports", var membershipRoot]) { await HostImportScenario.RunMembershipAsync(membershipRoot); return; }
if (args is ["--mutation-guards", var mutationRoot]) { await WorktreeMutationScenario.RunAsync(mutationRoot); return; }
if (args is ["--consumer-mutation", var consumerMutationRoot]) { await ConsumerMutationScenario.RunAsync(consumerMutationRoot); return; }
if (args is ["--providers", var providersRoot]) { await LaunchProviderScenario.RunAsync(providersRoot); return; }
if (args is ["--transaction-child", var childRoot]) { await DurableRuntimeScenario.RunInterruptedChildAsync(childRoot); return; }
if (args is not [var fixtureRoot]) throw new Exception("Pass the owned fixture root.");
var root = Path.GetFullPath(fixtureRoot); var packages = Path.Combine(root, "plugins"); var data = Path.Combine(root, "data");
Directory.CreateDirectory(packages); Directory.CreateDirectory(data);
await File.WriteAllTextAsync(Path.Combine(data, "intent.txt"), "durable-intent");
var project = Guid.Parse("11111111-1111-1111-1111-111111111111"); var foreign = Guid.NewGuid();
var settings = new Settings(); var coreId = Guid.NewGuid();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
string Install(string source, string id, string? mode)
{
    var destination = Path.Combine(packages, id); Copy(source, destination);
    WriteManifest(destination, id, "1.0.0", mode);
    return destination;
}
var main = Install(Path.Combine(root, "v1"), "isolated-proof", "isolated-v1");
await File.WriteAllTextAsync(Path.Combine(main, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project, "Fixture project"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
Install(Path.Combine(root, "legacy"), "legacy-proof", null);
Install(Path.Combine(root, "legacy"), "startup-proof", "startup");
var uiOnly = Path.Combine(packages, "ui-only-proof"); Directory.CreateDirectory(uiOnly);
await File.WriteAllTextAsync(Path.Combine(uiOnly, "main.js"), "// owned UI-only asset", token);
await File.WriteAllTextAsync(Path.Combine(uiOnly, "plugin.json"), """{"id":"ui-only-proof","name":"Owned UI-only package","version":"1.0.0","apiVersion":1,"contributions":[{"slot":"page","entry":"main.js","element":"ui-only-proof"}]}""", token);
Install(Path.Combine(root, "worker"), "worker-proof", "isolated-v1");
Install(Path.Combine(root, "export"), "export-proof", "isolated-v1");
Install(Path.Combine(root, "unsafe"), "unsafe-proof", "isolated-v1");
Install(Path.Combine(root, "v1"), "unknown-proof", "isolated-v99");

await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    try
    {
        var beforeCore = await http.GetStringAsync("/api/health", token);
        var initial = await Read(http, "isolated-proof");
        Check(initial.DllVersion == "1.0.0.0" && initial.PersistentState == "durable-intent", "Initial private DLL/host bridge failed");
        Check((await Read(http, "isolated-proof")).ScopeId != initial.ScopeId, "Private request scope was reused");
        Check(app.Services.GetServices<IHostedService>().All(item => item.GetType().FullName != "IsolatedRuntimeFixture.FixtureWorker"), "Backend private worker leaked into root IHostedService registry");
        var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
        foreach (var id in new[] { "legacy-proof", "startup-proof" })
        {
            Check(catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == id && item.GetProperty("code").GetString() == "PluginBackendLifecycleRequired"), "Backend startup was not explicitly refused before execution: " + id);
            Check((await http.GetAsync($"/api/plugins/{id}/projects/{project}/version", token)).StatusCode == HttpStatusCode.NotFound, "Retired backend router remains active: " + id);
        }
        Check(catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "ui-only-proof") &&
            await http.GetStringAsync("/api/plugins/ui-only-proof/assets/main.js", token) == "// owned UI-only asset", "Removing backend startup also removed UI-only packages");
        Check(catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "export-proof") && runtime.Read("export-proof")?.State == "Failed", "Host capability export was not rejected");
        Check(catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == "unknown-proof"), "Unknown mode executed or was ignored");
        Check((await http.GetAsync($"/api/plugins/isolated-proof/projects/{foreign}/version", token)).StatusCode == HttpStatusCode.Forbidden &&
            (await http.GetAsync("/api/plugins/isolated-proof/unscoped", token)).StatusCode == HttpStatusCode.Forbidden, "Private router bypassed project ownership");
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/plugins/isolated-proof/projects/{project}/version"))
        { request.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(request, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Private router bypassed origin guard"); }
        await settings.SetEnabledAsync(project, "isolated-proof", false, token);
        Check((await http.GetAsync($"/api/plugins/isolated-proof/projects/{project}/version", token)).StatusCode == HttpStatusCode.Forbidden, "Private router bypassed disabled setting");
        await settings.SetEnabledAsync(project, "isolated-proof", true, token);

        var held = http.GetFromJsonAsync<VersionView>($"/api/plugins/isolated-proof/projects/{project}/hold", token);
        await WaitFile(initial.SingletonId + ".request.entered");
        var published = false;
        await ExpectCancellation(runtime.ReloadAsync("isolated-proof", "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token));
        Check(!published && runtime.Read("isolated-proof")?.State == "Running", "Busy request caused publication or stopped the old package");
        await Release(initial.SingletonId + ".request.release"); Check((await held)!.SingletonId == initial.SingletonId, "Old request crossed generations");
        var completed = await http.GetFromJsonAsync<VersionView>($"/api/plugins/isolated-proof/projects/{project}/completed", token);
        await WaitFile(initial.SingletonId + ".completed.entered");
        await ExpectCancellation(runtime.ReloadAsync("isolated-proof", "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token));
        Check(!published && completed!.SingletonId == initial.SingletonId, "Response callback escaped the generation lease");
        await Release(initial.SingletonId + ".completed.release");

        var expected = "1.0.0";
        for (var round = 1; round <= 6; round++)
        {
            var version = "1." + round + ".0";
            var result = await runtime.ReloadAsync("isolated-proof", expected, _ =>
            {
                Copy(Path.Combine(root, "v2"), main); WriteManifest(main, "isolated-proof", version, "isolated-v1"); return Task.CompletedTask;
            }, TimeSpan.FromSeconds(10), token);
            var fresh = await Read(http, "isolated-proof");
            Check(result.State == "Running" && result.RetiredGenerations == round && fresh.DllVersion == "1.1.0.0" && fresh.SingletonId != initial.SingletonId && fresh.PersistentState == "durable-intent", "Real PluginCatalog generation was not collected/replaced");
            Check(await http.GetStringAsync("/api/health", token) == beforeCore && await http.GetStringAsync("/api/plugins/ui-only-proof/assets/main.js", token) == "// owned UI-only asset", "Private reload restarted core or broke UI-only package");
            Check((await http.GetFromJsonAsync<JsonElement>("/api/plugins", token)).GetProperty("plugins").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "isolated-proof").GetProperty("version").GetString() == version, "Catalog retained old manifest version");
            expected = version;
        }

        var worker = await Read(http, "worker-proof"); await WaitFile(worker.SingletonId + ".worker.started");
        await Release(worker.SingletonId + ".worker.pause");
        await ExpectCancellation(runtime.ReloadAsync("worker-proof", "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token));
        Check(runtime.Read("worker-proof")?.State == "Blocked", "Unfinished worker was mistaken for a stopped generation");
        Check((await http.GetAsync($"/api/plugins/worker-proof/projects/{project}/version", token)).StatusCode == HttpStatusCode.ServiceUnavailable, "Blocked worker admitted requests");
        await Release(worker.SingletonId + ".worker.release"); await WaitFile(worker.SingletonId + ".worker.stopped");

        await Read(http, "unsafe-proof"); var unsafePublished = false;
        try { await runtime.ReloadAsync("unsafe-proof", "1.0.0", _ => { unsafePublished = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(10), token); throw new Exception("Unsafe plugin unexpectedly reloaded"); }
        catch (InvalidOperationException error) { Check(error.Message.Contains("памяти"), "Unsafe plugin failed for an unrelated reason: " + error.Message); }
        Check(!unsafePublished && runtime.Read("unsafe-proof")?.State == "Blocked", "Failed unload executed new code or accumulated generations");
        Check((await Read(http, "isolated-proof")).PersistentState == "durable-intent", "Unsafe package failure blocked unrelated plugin");
    }
    finally
    {
        foreach (var file in Directory.EnumerateFiles(data, "*.worker.pause")) await File.WriteAllTextAsync(file.Replace(".pause", ".release"), "owned cleanup");
        foreach (var file in Directory.EnumerateFiles(data, "*.entered")) await File.WriteAllTextAsync(file.Replace(".entered", ".release"), "owned cleanup");
        http.CancelPendingRequests(); await app.StopAsync(token);
    }
}
await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    Check((await Read(http, "isolated-proof")).DllVersion == "1.1.0.0", "Normal host startup lost the installed updated package");
    await app.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, retiredGenerations = 6, realPluginCatalog = true, guards = true,
    requestAndResponseCallbackLeases = true, workerTimeoutBlocks = true, failedCollectionBlocksPublication = true, backendStartupRefused = true, uiOnlyPreserved = true, installed = false }), token);
Console.WriteLine("PASS real PluginCatalog isolated-v1: private host/DI/routes/workers, ownership/disabled/origin, response callback leases, 6 collected generations, blocked worker/unsafe code, retired backend startup refused/UI-only preserved. " + root);

WebApplication Build()
{
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    using var logs = LoggerFactory.Create(options => options.ClearProviders());
    var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build(); app.MapGet("/api/health", () => Results.Json(new { coreId, processId = Environment.ProcessId })); plugins.Map(app); return app;
}
async Task<VersionView> Read(HttpClient http, string id) => await http.GetFromJsonAsync<VersionView>($"/api/plugins/{id}/projects/{project}/version", token) ?? throw new Exception("Empty response");
async Task WaitFile(string name)
{
    var until = DateTime.UtcNow.AddSeconds(10);
    while (!File.Exists(Path.Combine(data, name))) { if (DateTime.UtcNow > until) throw new Exception("Missing fixture marker: " + name); await Task.Delay(20, token); }
}
Task Release(string name) => File.WriteAllTextAsync(Path.Combine(data, name), "owned fixture release", token);
static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var file in Directory.EnumerateFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true); }
static void WriteManifest(string directory, string id, string version, string? mode)
{
    var manifest = new Dictionary<string, object?> { ["id"] = id, ["name"] = "Runtime fixture " + id, ["version"] = version, ["apiVersion"] = 1, ["assembly"] = "RuntimeFixture.dll", ["contributions"] = Array.Empty<object>() };
    if (mode is not null) manifest["runtimeMode"] = mode;
    File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(manifest));
}
static async Task ExpectCancellation(Task operation) { try { await operation; throw new Exception("Expected deadline refusal"); } catch (OperationCanceledException) { } }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed record VersionView(string DllVersion, string SingletonId, string ScopeId, string PersistentState);
sealed class Projects(Guid project, string directory) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == project ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => projectId == project ? Task.CompletedTask : throw new KeyNotFoundException();
}
sealed class Settings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid Project, string Plugin), bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Project == projectId && item.Value).Select(item => item.Key.Plugin).ToHashSet(StringComparer.Ordinal));
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
