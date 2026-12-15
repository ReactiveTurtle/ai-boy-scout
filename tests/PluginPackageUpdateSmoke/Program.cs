using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--serve", var fixtureRoot, var stopFile])
{
    await using var app = Build(fixtureRoot);
    await app.StartAsync(); Console.WriteLine(app.Urls.Single());
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    while (!File.Exists(stopFile)) await Task.Delay(50, deadline.Token);
    await app.StopAsync(); return;
}
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = timeout.Token;
var root = Path.GetFullPath(Path.Combine("artifacts", "plugin-update-host", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
var installed = Path.Combine(root, "plugins", "updatable-proof");
async Task Action(string action)
{
    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false };
    foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "tests/PluginPackageUpdateSmoke/package-action.ps1", "-Action", action, "-Root", root }) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Package action failed: " + action);
}
static WebApplication Build(string fixtureDirectory)
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddSingleton<IPluginProjectSettings, NoProjects>();
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning));
    var plugins = PluginCatalog.Discover(builder.Services, Path.Combine(fixtureDirectory, "plugins"), logs.CreateLogger("Plugins"));
    var app = builder.Build(); plugins.Map(app); return app;
}
async Task<FixtureHost> StartHost()
{
    var stop = Path.Combine(root, Guid.NewGuid().ToString("N") + ".stop");
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var argument in new[] { typeof(FixtureHost).Assembly.Location, "--serve", root, stop }) start.ArgumentList.Add(argument);
    var process = Process.Start(start)!;
    var url = await process.StandardOutput.ReadLineAsync(token) ?? throw new Exception("Fixture host exited without a ready URL");
    return new(process, new Uri(url), stop);
}
async Task AssertVersion(FixtureHost host, string manifestVersion, string assemblyVersion)
{
    using var http = new HttpClient { BaseAddress = host.Url };
    var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
    Check(catalog.GetProperty("plugins").GetArrayLength() == 1, "Plugin not loaded: " + catalog.GetRawText());
    var plugin = catalog.GetProperty("plugins").EnumerateArray().Single();
    Check(plugin.GetProperty("id").GetString() == "updatable-proof" && plugin.GetProperty("version").GetString() == manifestVersion && plugin.GetProperty("ownerProjectId").ValueKind == JsonValueKind.Null, "Loaded version/identity/ownership not confirmed");
    var response = await http.GetFromJsonAsync<JsonElement>("/api/plugins/updatable-proof/version", token);
    Check(response.GetProperty("version").GetString() == assemblyVersion, "Actually executing DLL is " + response.GetProperty("version").GetString() + ", expected " + assemblyVersion);
}
await Action("install");
await File.WriteAllTextAsync(Path.Combine(installed, "user-state.json"), "Original durable request", token);
await using (var host = await StartHost())
{
    await AssertVersion(host, "1.0.0", "1.0.0.0");
    await Action("prepare"); // Immutable staging while old DLL is still running, no swap.
    await AssertVersion(host, "1.0.0", "1.0.0.0");
}
await Action("apply");
await Action("mark-started");
Check(await File.ReadAllTextAsync(Path.Combine(installed, "user-state.json"), token) == "Original durable request", "Update changed durable data");
await using (var host = await StartHost())
{
    await AssertVersion(host, "1.1.0", "1.1.0.0");
}
await Action("restore");
await using (var host = await StartHost())
{
    await AssertVersion(host, "1.0.0", "1.0.0.0");
}
await File.WriteAllTextAsync(Path.Combine(installed, "disabled"), "Explicit owned fixture disable", token);
// A second independent transaction verifies disabled packages stay unavailable after an update.
var disabledRoot = Path.Combine(root, "disabled-case"); Directory.CreateDirectory(disabledRoot);
var startDisabled = new ProcessStartInfo("powershell.exe") { UseShellExecute = false };
foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "tests/PluginPackageUpdateSmoke/disabled-package.ps1", "-Root", root }) startDisabled.ArgumentList.Add(argument);
using (var process = Process.Start(startDisabled)!) { await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Disabled update failed"); }
await using (var host = await StartHost())
{
    using var http = new HttpClient { BaseAddress = host.Url };
    var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
    Check(catalog.GetProperty("plugins").GetArrayLength() == 0 && catalog.GetProperty("errors").EnumerateArray().Single().GetProperty("state").GetString() == "Disabled", "Update enabled disabled package");
    Check((await http.GetAsync("/api/plugins/updatable-proof/version", token)).StatusCode == HttpStatusCode.NotFound, "Disabled endpoint executed");
}
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, oldDll = "1.0.0.0", updatedDll = "1.1.0.0", recoveryDll = "1.0.0.0", disabledPreserved = true, dataPreserved = true }), token);
Console.WriteLine("PASS actual DLL/HTTP lifecycle: old running during prepare, versioned replacement, restart/read, journal restore, disabled remains unavailable. " + root);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class NoProjects : IPluginProjectSettings
{
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => throw new KeyNotFoundException();
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new KeyNotFoundException();
}
sealed record FixtureHost(Process Process, Uri Url, string StopFile) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!Process.HasExited)
            {
                await File.WriteAllTextAsync(StopFile, "Stop this owned isolated fixture only");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await Process.WaitForExitAsync(deadline.Token);
                if (Process.ExitCode != 0) throw new Exception("Owned fixture host failed to stop cleanly");
            }
        }
        finally { if (!Process.HasExited) Process.Kill(entireProcessTree: true); Process.Dispose(); }
    }
}
