using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using Owned.Common;
using Owned.Unlisted;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is not [var sharedBinaries, var plainBinaries, var output, var variants]) throw new Exception("Pass owned shared/plain binaries, a new output directory and private-helper variants.");
var root = Path.GetFullPath(output); if (Directory.Exists(root)) throw new Exception("Output must be new."); Directory.CreateDirectory(root);
var project = Guid.Parse("11111111-1111-1111-1111-111111111111"); using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
Check(PluginSharedLibraries.PackageVersion(typeof(CommonAnchor)) == "10.0.10" && typeof(CommonAnchor).Assembly.GetName().Version!.ToString() == "10.0.0.0", "Fixture must distinguish package patch from AssemblyVersion.");
var originalMarker = Environment.GetEnvironmentVariable("PLUGIN_SHARED_CONSTRUCTOR_MARKER");
try
{
    var services = new ServiceCollection(); services.AddPluginSharedLibrary(typeof(CommonAnchor), "Owned.Common", "10.0.10");
    Refuse(() => services.AddPluginSharedLibrary(typeof(CommonAnchor), "Owned.Common", "10.0.10"));
    Refuse(() => new ServiceCollection().AddPluginSharedLibrary(typeof(CommonAnchor), "Owned.Common", "10.0.0"));
    Refuse(() => new ServiceCollection().AddPluginSharedLibrary(typeof(ITodoGraphPlugin), "ModuleContracts", "1.0.0"));
    Refuse(() => new ServiceCollection().AddPluginSharedLibrary(typeof(List<CommonAnchor>), "Owned.Generic", "10.0.10"));
    var privateContext = new AssemblyLoadContext("owned-private-anchor", isCollectible: true);
    try
    {
        var privateAnchor = privateContext.LoadFromAssemblyPath(typeof(CommonAnchor).Assembly.Location).GetType("Owned.Common.CommonAnchor")!;
        Refuse(() => new ServiceCollection().AddPluginSharedLibrary(privateAnchor, "Owned.Common", "10.0.10"));
    }
    finally { privateContext.Unload(); }
    await Case("plain-no-policy", plain: true, policy: false);
    await Case("plain-with-policy", plain: true, policy: true);
    await Case("unregistered-private", policy: false);
    await Case("exact-shared", policy: true, reload: true);
    foreach (var (name, version) in new[] { ("forward", "3.4.6"), ("backward", "3.4.4"), ("minor", "3.5.0"), ("major", "4.0.0"), ("culture", "3.4.6"), ("signed", "3.4.6") })
        await Case("private-helper-" + name, mutate: directory =>
        {
            File.Copy(Path.Combine(variants, name, "Owned.Unlisted.dll"), Path.Combine(directory, "Owned.Unlisted.dll"), true);
            ChangeDeps(directory, deps =>
            {
                Rename(deps["libraries"]!.AsObject(), "Owned.Unlisted/3.4.5", "Owned.Unlisted/" + version);
                Rename(Active(deps), "Owned.Unlisted/3.4.5", "Owned.Unlisted/" + version);
                Active(deps)["Owned.Unlisted/" + version]!["runtime"]!.AsObject().First().Value!["assemblyVersion"] = version + ".0";
            });
        }, expectFailure: name != "forward", reload: name == "forward");
    await Case("unbundled-private-helper", mutate: directory => File.Delete(Path.Combine(directory, "Owned.Unlisted.dll")), expectFailure: true);
    await Case("undeclared-unbundled-helper", mutate: directory =>
    {
        File.Delete(Path.Combine(directory, "Owned.Unlisted.dll"));
        ChangeDeps(directory, deps => { deps["libraries"]!.AsObject().Remove("Owned.Unlisted/3.4.5"); Active(deps).Remove("Owned.Unlisted/3.4.5"); });
    }, expectFailure: true);
    await Case("private-helper-missing-runtime", mutate: directory => ChangeDeps(directory, deps => Active(deps)["Owned.Unlisted/3.4.5"]!.AsObject().Remove("runtime")), expectFailure: true);
    await Case("private-helper-wrong-version", mutate: directory => ChangeDeps(directory, deps =>
    {
        Rename(deps["libraries"]!.AsObject(), "Owned.Unlisted/3.4.5", "Owned.Unlisted/3.4.6");
        Rename(Active(deps), "Owned.Unlisted/3.4.5", "Owned.Unlisted/3.4.6");
    }), expectFailure: true);
    await Case("private-helper-ambiguous-copy", mutate: directory =>
    {
        var duplicate = Path.Combine(directory, "duplicate-helper"); Directory.CreateDirectory(duplicate);
        File.Copy(Path.Combine(directory, "Owned.Unlisted.dll"), Path.Combine(duplicate, "Owned.Unlisted.dll"));
    }, expectFailure: true);
    await Case("private-helper-nonflat-copy", mutate: directory =>
    {
        var nested = Path.Combine(directory, "nested-helper"); Directory.CreateDirectory(nested);
        File.Move(Path.Combine(directory, "Owned.Unlisted.dll"), Path.Combine(nested, "Owned.Unlisted.dll"));
    }, expectFailure: true);
    await Case("private-helper-external-localpath", mutate: directory => ChangeDeps(directory, deps =>
        Active(deps)["Owned.Unlisted/3.4.5"]!["runtime"]!.AsObject().First().Value!["localPath"] = "../Owned.Unlisted.dll"), expectFailure: true);
    await Case("missing-deps", mutate: directory => File.Delete(Path.Combine(directory, "SharedFixture.deps.json")), expectFailure: true);
    await Case("missing-package", mutate: directory => ChangeDeps(directory, deps =>
    {
        deps["libraries"]!.AsObject().Remove("Owned.Common/10.0.10");
        Active(deps).Remove("Owned.Common/10.0.10");
    }), expectFailure: true);
    await Case("wrong-patch", mutate: directory => ChangeDeps(directory, deps =>
    {
        Rename(deps["libraries"]!.AsObject(), "Owned.Common/10.0.10", "Owned.Common/10.0.11");
        Rename(Active(deps), "Owned.Common/10.0.10", "Owned.Common/10.0.11");
    }), expectFailure: true);
    await Case("ambiguous-package", mutate: directory => ChangeDeps(directory, deps =>
    {
        deps["libraries"]!["Owned.Common/10.0.11"] = deps["libraries"]!["Owned.Common/10.0.10"]!.DeepClone();
        Active(deps)["Owned.Common/10.0.11"] = Active(deps)["Owned.Common/10.0.10"]!.DeepClone();
    }), expectFailure: true);
    await Case("duplicate-json", mutate: directory =>
    {
        var path = Path.Combine(directory, "SharedFixture.deps.json"); var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Insert(1, "\"libraries\":{},"));
    }, expectFailure: true);
    await Case("missing-asset", mutate: directory => ChangeDeps(directory, deps => Active(deps)["Owned.Common/10.0.10"]!.AsObject().Remove("runtime")), expectFailure: true);
    await Case("wrong-assembly-version", mutate: directory => ChangeDeps(directory, deps =>
    {
        var runtime = Active(deps)["Owned.Common/10.0.10"]!["runtime"]!.AsObject();
        runtime.First().Value!["assemblyVersion"] = "10.0.11.0";
    }), expectFailure: true);
    await Case("ambiguous-assembly-copy", mutate: directory =>
    {
        var duplicate = Path.Combine(directory, "duplicate"); Directory.CreateDirectory(duplicate);
        File.Copy(Path.Combine(directory, "Owned.Common.dll"), Path.Combine(duplicate, "Owned.Common.dll"));
    }, expectFailure: true);
    await Case("oversized-deps", mutate: directory => File.WriteAllText(Path.Combine(directory, "SharedFixture.deps.json"), new string(' ', 2097153)), expectFailure: true);
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), new JsonObject { ["passed"] = true, ["realHttp"] = true, ["beforeConstructorGuards"] = true, ["sixCollections"] = true, ["installed"] = false }.ToJsonString(), token);
    Console.WriteLine("PASS generic shared-library policy: exact package patch/default identity, no implicit unrelated sharing, private services/state, pre-constructor metadata refusal and six collections. " + root);
}
finally { Environment.SetEnvironmentVariable("PLUGIN_SHARED_CONSTRUCTOR_MARKER", originalMarker); }

async Task Case(string name, bool plain = false, bool policy = true, Action<string>? mutate = null, bool expectFailure = false, bool reload = false)
{
    var directory = Path.Combine(root, name, "plugins", "owned-plugin"); Directory.CreateDirectory(directory);
    foreach (var file in Directory.GetFiles(plain ? plainBinaries : sharedBinaries)) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    if (!plain) ChangeDeps(directory, deps => deps["libraries"]!["Owned.Common/10.0.10"]!["type"] = "package"); // Owned fixed test library, not an arbitrary compiler grant.
    WriteManifest(directory, plain, "1.0.0"); mutate?.Invoke(directory);
    var marker = Path.Combine(root, name, "constructor.txt"); Environment.SetEnvironmentVariable("PLUGIN_SHARED_CONSTRUCTOR_MARKER", marker);
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddSingleton<IPluginProjectSettings>(new Settings()); builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(project, root));
    if (policy) builder.Services.AddPluginSharedLibrary(typeof(CommonAnchor), "Owned.Common", "10.0.10");
    using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, Path.GetDirectoryName(directory)!, logs.CreateLogger("Plugins"));
    await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
    using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) }; var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    try
    {
        if (expectFailure)
        {
            Check(runtime.Read("owned-plugin")?.State == "Failed" && runtime.Read("owned-plugin")?.Message?.Contains("PluginSharedLibraryCompatibility") == true, "Missing explicit compatibility error: " + name);
            Check(!File.Exists(marker), "Author constructor executed before compatibility refusal: " + name); return;
        }
        var before = await Read();
        if (plain) Check(before["plain"]!.GetValue<bool>(), "Original plain isolated host requires EF/common libraries.");
        else
        {
            Check(before["commonDefault"]!.GetValue<bool>() == policy, "Host policy did not exclusively control common identity: " + name);
            Check(before["frameworkDefault"]!.GetValue<bool>(), "A genuine shared-framework reference was made private or required as a package helper.");
            Check((before["commonIdentity"]!.GetValue<string>() == CommonAnchor.Identity.ToString()) == policy, "Common type/state identity differs from binding policy.");
            Check(!before["unlistedDefault"]!.GetValue<bool>() && before["unlistedIdentity"]!.GetValue<string>() != UnlistedAnchor.Identity.ToString(), "Unapproved transitive library was implicitly shared.");
            if (name == "private-helper-forward") Check(before["unlistedVersion"]!.GetValue<string>() == "3.4.6.0", "Forward binding did not use the exact admitted private asset.");
            var second = await Read(); Check(before["privateState"]!.GetValue<string>() == second["privateState"]!.GetValue<string>() && before["requestState"]!.GetValue<string>() != second["requestState"]!.GetValue<string>(), "Private service/request scopes were not preserved.");
            Check(builder.Services.All(item => AssemblyLoadContext.GetLoadContext(item.ServiceType.Assembly) == AssemblyLoadContext.Default), "A private service type escaped to root DI.");
        }
        if (reload)
        {
            var expected = "1.0.0"; var retained = new List<Task<JsonObject>>();
            for (var round = 1; round <= 6; round++)
            {
                var read = Read(); retained.Add(read); await read; var next = "1." + round + ".0";
                var result = await runtime.ReloadAsync("owned-plugin", expected, _ => { WriteManifest(directory, false, next); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                var current = await Read();
                Check(result.RetiredGenerations == round && current["commonIdentity"]!.GetValue<string>() == CommonAnchor.Identity.ToString() && current["privateState"]!.GetValue<string>() != before["privateState"]!.GetValue<string>(), "Shared common code retained old private state/generation."); expected = next;
            }
            GC.KeepAlive(retained);
        }
    }
    finally { http.CancelPendingRequests(); await app.StopAsync(token); }
    async Task<JsonObject> Read() => await http.GetFromJsonAsync<JsonObject>($"/api/plugins/owned-plugin/projects/{project}/identity", token) ?? throw new Exception("Missing owned response.");
}
static void WriteManifest(string directory, bool plain, string version) => File.WriteAllText(Path.Combine(directory, "plugin.json"), new JsonObject
{ ["id"] = "owned-plugin", ["name"] = "Owned shared library fixture", ["version"] = version, ["apiVersion"] = 1, ["runtimeMode"] = "isolated-v1", ["assembly"] = plain ? "PlainFixture.dll" : "SharedFixture.dll", ["contributions"] = new JsonArray() }.ToJsonString());
static void ChangeDeps(string directory, Action<JsonObject> change)
{ var path = Path.Combine(directory, "SharedFixture.deps.json"); var deps = JsonNode.Parse(File.ReadAllText(path))!.AsObject(); change(deps); File.WriteAllText(path, deps.ToJsonString()); }
static JsonObject Active(JsonObject deps) => deps["targets"]![deps["runtimeTarget"]!["name"]!.GetValue<string>()]!.AsObject();
static void Rename(JsonObject dictionary, string before, string after) { var value = dictionary[before]!.DeepClone(); dictionary.Remove(before); dictionary[after] = value; }
static void Refuse(Action action) { try { action(); } catch (InvalidOperationException error) when (error.Message.Contains("PluginSharedLibraryCompatibility")) { return; } throw new Exception("Expected host registration refusal."); }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed class Projects(Guid project, string directory) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == project ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings : IPluginProjectSettings
{
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => Task.CompletedTask;
}
