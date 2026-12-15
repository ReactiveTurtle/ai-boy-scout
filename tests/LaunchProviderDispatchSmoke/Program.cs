using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--component-actions", var actionPackage]) { await ComponentActionDispatchChecks.RunAsync(actionPackage); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-provider-dispatch", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
const string id = "launch-dispatch-proof";
var owner = Guid.NewGuid(); var foreign = Guid.NewGuid(); var checks = new List<string>();
var request = new ApplicationServiceLaunchRequest(owner, Guid.NewGuid(), "Fixture owner", output, "fixture-version", "coordinator", ".", ".todograph/launch/fixture.ps1", [], null);
var source = Path.GetFullPath("artifacts/launch-provider-dispatch-package"); var folder = Path.Combine(packages, id); Directory.CreateDirectory(folder);
foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
await File.WriteAllTextAsync(Path.Combine(folder, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = owner }), token);
await Manifest("engine-support", []); await Manifest("application-launch", ["engine-support"]); await Manifest("unrelated-plugin", []);

foreach (var registration in new[] { "scoped", "factory", "transient" })
{
    var settings = new Settings(); var journal = Path.Combine(output, registration + ".log");
    await using var app = Build(settings, journal, registration);
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    var list = await providers.ReadAsync(owner, token);
    Check(list is [{ PluginId: id, Enabled: true }], "Catalog included a non-provider or lost the valid provider: " + registration);
    Check(!Lines(journal).Contains("callback"), "Listing started an application");
    Check((await providers.ReadAsync(foreign, token)).Count == 0, "Foreign provider listed");
    var before = Lines(journal).Length;
    await Refuses(() => providers.StartAsync(id, request with { ProjectId = foreign }, token), "foreign project");
    await Refuses(() => providers.StartAsync("unrelated-plugin", request, token), "non-provider package");
    await Refuses(() => providers.StartAsync("missing-plugin", request, token), "missing package");
    Check(Lines(journal).Length == before, "Denied scope invoked provider activation");
    Check(!list.Single().SupportsIndependentComponents, "Old/default provider falsely advertised independent components");
    await Refuses(() => providers.StartAsync(id, request with { ServiceName = "Api", SelectedComponents = ["Api"], ComponentName = "Api" }, token), "default provider must not receive component callback");
    foreach (var disabled in new[] { id, "application-launch", "engine-support" })
    {
        settings.Disabled.Add(disabled);
        Check((await providers.ReadAsync(owner, token)).Single() is { Enabled: false, Reason: not null }, "Disabled dependency advertised as enabled");
        await Refuses(() => providers.StartAsync(id, request, token), "disabled: " + disabled);
        settings.Disabled.Clear();
    }
    Check(!Lines(journal).Contains("callback"), "A refusal reached the unchecked callback");
    using var canceled = new CancellationTokenSource(); canceled.Cancel();
    try { using var unexpected = await providers.StartAsync(id, request, canceled.Token); throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
    settings.Fail = true;
    await FailsIo(() => providers.ReadAsync(owner, token));
    await FailsIo(() => providers.StartAsync(id, request, token)); settings.Fail = false;
    settings.DisableOnRead = settings.ReadCount + 2;
    await Refuses(() => providers.StartAsync(id, request, token), "availability changed during activation");
    Check(!Lines(journal).Contains("callback"), "Second availability read was not enforced"); settings.Disabled.Clear(); settings.DisableOnRead = 0;
    var handle = await providers.StartAsync(id, request, token);
    Check(handle.Read().OwnerId == request.OwnerId && Lines(journal).Count(line => line == "callback") == 1, "Dispatch lost the exact owner/callback count");
    var liveLength = Lines(journal).Length;
    settings.Disabled.Add(id); handle.Stop(); handle.Dispose(); handle.Dispose();
    Check(Lines(journal).Skip(liveLength).SequenceEqual(["stop", "handle-disposed", "provider-disposed", "scope-disposed"]), "Scope lifetime/Stop/Dispose incorrect: " + registration);
    checks.Add(registration + ": actual capability only; ownership; direct/transitive enablement; cancellation/settings failure; pre-callback recheck; scope lives through handle; cleanup after disable");
}

foreach (var (registration, mode) in new[] { ("scoped", "mismatch"), ("duplicate", "normal"), ("keyed", "normal"), ("scoped", "throw"), ("scoped", "null") })
{
    var journal = Path.Combine(output, registration + "-" + mode + ".log");
    await using var app = Build(new Settings(), journal, registration, mode);
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    var metadata = (await providers.ReadAsync(owner, token)).Single();
    if (mode is "mismatch" || registration is "duplicate" or "keyed") Check(!metadata.Enabled && metadata.Reason is not null, "Invalid provider advertised enabled");
    await Refuses(() => providers.StartAsync(id, request, token), registration + "/" + mode);
    Check(Lines(journal).Count(line => line == "callback") == (mode is "throw" or "null" ? 1 : 0), "Invalid registration invoked callback");
    if (mode is "mismatch" or "throw" or "null")
        Check(Lines(journal).Count(line => line == "scope-disposed") == 2 && Lines(journal).Count(line => line == "provider-disposed") == 2,
            "Failed list/start leaked a provider scope: " + mode);
    checks.Add(registration + "/" + mode + ": refused without fallback; scope cleaned");
}

// Existing instance registration and unkeyed SDK remain resolvable. No new provider ABI is imposed.
await using (var app = Build(new Settings(), Path.Combine(output, "components.log"), mode: "components"))
{
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check((await providers.ReadAsync(owner, token)).Single().SupportsIndependentComponents, "Opt-in component capability was lost");
    var component = request with { ServiceName = "Api", SelectedComponents = ["Api"], ComponentName = "Api" };
    await Refuses(() => providers.StartAsync(id, component with { ServiceName = "Different" }, token), "component/service identity mismatch");
    await Refuses(() => providers.StartAsync(id, component with { SelectedComponents = ["Api", "Web"] }, token), "component callback cannot silently launch a composition");
    Check(!Lines(Path.Combine(output, "components.log")).Contains("callback"), "Malformed component request reached callback");
    using var handle = await providers.StartAsync(id, component, token);
    Check(handle.Read().OwnerId == component.OwnerId, "Component dispatch lost owner identity");
}
await using (var app = Build(new Settings(), Path.Combine(output, "instance.log"), "instance"))
{
    Check(app.Services.GetServices<IApplicationLaunchProvider>().Single().PluginId == id, "Unkeyed SDK broken");
    Check(!app.Services.GetServices<IApplicationLaunchProvider>().Single().SupportsIndependentComponents, "Default interface capability broke a provider that did not implement the new property");
    Check((await app.Services.GetRequiredService<IApplicationLaunchProviders>().ReadAsync(owner, token)).Single().Enabled, "Instance registration lost");
}

// The singleton implementation in this fixture uses a scoped lease: reject it under scope validation, not as an enabled launch option.
await using (var app = Build(new Settings(), Path.Combine(output, "singleton-invalid.log"), "singleton"))
{
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check(!(await providers.ReadAsync(owner, token)).Single().Enabled, "Invalid singleton lifetime advertised enabled");
    await Refuses(() => providers.StartAsync(id, request, token), "invalid singleton lifetime");
}

// The same DLL registered under a different manifest must not impersonate the selected ID.
var originalManifest = await File.ReadAllTextAsync(Path.Combine(folder, "plugin.json"), token);
foreach (var mode in new[] { "normal", "components" })
{
    var manifest = System.Text.Json.Nodes.JsonNode.Parse(originalManifest)!;
    manifest["runtimeMode"] = "isolated-v1";
    manifest["exports"] = new System.Text.Json.Nodes.JsonArray("application-launch-provider");
    await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), manifest.ToJsonString(), token);
    var journal = Path.Combine(output, "isolated-" + mode + ".log");
    try
    {
        await using var app = Build(new Settings(), journal, mode: mode);
        await app.StartAsync(token);
        var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
        var metadata = (await providers.ReadAsync(owner, token)).Single();
        Check(metadata.Enabled && metadata.SupportsIndependentComponents == (mode == "components"), "Isolated capability copy incorrect: " + mode + " " + JsonSerializer.Serialize(metadata));
        var component = request with { ServiceName = "Api", SelectedComponents = ["Api"], ComponentName = "Api" };
        if (mode == "normal")
        {
            await Refuses(() => providers.StartAsync(id, component, token), "isolated default provider");
            Check(!Lines(journal).Contains("callback"), "Isolated default provider received a component callback");
        }
        else
        {
            using var handle = await providers.StartAsync(id, component, token);
            Check(handle.Read().OwnerId == component.OwnerId, "Isolated component lost owner identity");
        }
        await app.StopAsync(token);
    }
    finally { await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), originalManifest, token); }
}
checks.Add("component capability default-false and opt-in, including actual isolated lifecycle/metadata forwarding; invalid component identity/composition rejected before callback");
await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), originalManifest.Replace(id, "renamed-provider", StringComparison.Ordinal), token);
await using (var app = Build(new Settings(), Path.Combine(output, "renamed.log")))
{
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check((await providers.ReadAsync(owner, token)).Single() is { PluginId: "renamed-provider", Enabled: false }, "Manifest/registration identity not enforced");
    await Refuses(() => providers.StartAsync(id, request, token), "forged provider ID");
    await Refuses(() => providers.StartAsync("renamed-provider", request, token), "renamed manifest");
}
await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), originalManifest.Replace("[\"application-launch\"]", "[]", StringComparison.Ordinal), token);
await using (var app = Build(new Settings(), Path.Combine(output, "no-dependency.log")))
{
    var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check(!(await providers.ReadAsync(owner, token)).Single().Enabled, "Missing required engine declaration accepted");
    await Refuses(() => providers.StartAsync(id, request, token), "missing declared engine");
}
await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), originalManifest, token);
checks.Add("renamed manifest cannot impersonate registration; mandatory application-launch dependency enforced; unkeyed/instance SDK preserved; invalid DI lifetime rejected");

foreach (var state in new[] { "global-disabled", "dependency-disabled", "malformed", "missing" })
{
    var disabledFile = Path.Combine(state == "dependency-disabled" ? Path.Combine(packages, "engine-support") : folder, "disabled");
    if (state is "global-disabled" or "dependency-disabled") await File.WriteAllTextAsync(disabledFile, "Owned fixture", token);
    if (state == "malformed") await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), "broken", token);
    if (state == "missing") Directory.Move(folder, Path.Combine(output, "offline-package"));
    try
    {
        var journal = Path.Combine(output, state + ".log");
        await using var app = Build(new Settings(), journal);
        var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
        Check((await providers.ReadAsync(owner, token)).Count == 0, "Offline package falsely listed as capability");
        await Refuses(() => providers.StartAsync(id, request, token), state);
        Check(!Lines(journal).Contains("callback"), "Offline callback executed");
    }
    finally
    {
        if (File.Exists(disabledFile)) File.Delete(disabledFile);
        if (state == "malformed") await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), originalManifest, token);
        if (state == "missing") Directory.Move(Path.Combine(output, "offline-package"), folder);
    }
}
checks.Add("host reconstruction: global/dependency disabled, malformed/missing DLL registration fail closed");

await using (var app = Build(new Settings(), Path.Combine(output, "empty.log"), packageDirectory: Path.Combine(output, "absent")))
    Check((await app.Services.GetRequiredService<IApplicationLaunchProviders>().ReadAsync(owner, token)).Count == 0, "Absent directory omitted the host capability");

var waitJournal = Path.Combine(output, "wait.log");
await using (var app = Build(new Settings(), waitJournal, mode: "wait"))
{
    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
    var pending = app.Services.GetRequiredService<IApplicationLaunchProviders>().StartAsync(id, request, cancellation.Token);
    while (!Lines(waitJournal).Contains("callback")) await Task.Delay(10, token);
    cancellation.Cancel();
    try { using var unexpected = await pending; throw new Exception("Callback cancellation ignored"); } catch (OperationCanceledException) { }
    Check(Lines(waitJournal).SequenceEqual(["callback", "provider-disposed", "scope-disposed"]), "Canceled callback leaked scope or repeated input");
}
checks.Add("empty directory exports an empty host capability; in-flight cancellation cleans scope without retry");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, productionPackagesInstalled = false, runtimeSwitched = false }), token);
Console.WriteLine("PASS guarded host launch provider dispatch: " + output);

WebApplication Build(Settings settings, string journal, string registration = "scoped", string mode = "normal", string? packageDirectory = null)
{
    var builder = WebApplication.CreateBuilder(); builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Host.UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = false; });
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["DispatchFixture:Journal"] = journal, ["DispatchFixture:Mode"] = mode });
    builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var old = Environment.GetEnvironmentVariable("TODOGRAPH_DISPATCH_FIXTURE_REGISTRATION");
    PluginCatalog catalog;
    try
    {
        Environment.SetEnvironmentVariable("TODOGRAPH_DISPATCH_FIXTURE_REGISTRATION", registration);
        catalog = PluginCatalog.Discover(builder.Services, packageDirectory ?? packages, logger.CreateLogger("Plugins"));
    }
    finally { Environment.SetEnvironmentVariable("TODOGRAPH_DISPATCH_FIXTURE_REGISTRATION", old); }
    var app = builder.Build(); catalog.Map(app); return app;
}
async Task Manifest(string pluginId, string[] dependencies)
{
    var path = Path.Combine(packages, pluginId); Directory.CreateDirectory(path);
    await File.WriteAllTextAsync(Path.Combine(path, "plugin.json"), JsonSerializer.Serialize(new { id = pluginId, name = pluginId, version = "1.0.0", apiVersion = 1, dependencies, contributions = Array.Empty<object>() }), token);
}
static string[] Lines(string file) => File.Exists(file) ? File.ReadAllLines(file) : [];
static async Task Refuses(Func<Task<IManagedApplicationProcess>> action, string label)
{
    try { using var process = await action(); } catch (InvalidOperationException) { return; }
    throw new Exception("Accepted " + label);
}
static async Task FailsIo<T>(Func<Task<T>> action) { try { _ = await action(); } catch (IOException) { return; } throw new Exception("Settings storage failure was hidden"); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class Settings : IPluginProjectSettings
{
    internal HashSet<string> Disabled { get; } = [];
    internal bool Fail { get; set; }
    internal int ReadCount { get; private set; }
    internal int DisableOnRead { get; set; }
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Fail) throw new IOException("Owned fixture settings unavailable");
        ReadCount++; if (ReadCount == DisableOnRead) Disabled.Add("launch-dispatch-proof");
        return Task.FromResult<IReadOnlySet<string>>(Disabled.ToHashSet());
    }
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { if (enabled) Disabled.Remove(pluginId); else Disabled.Add(pluginId); return Task.CompletedTask; }
}
