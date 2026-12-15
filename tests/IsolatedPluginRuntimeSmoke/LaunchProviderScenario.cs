using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class LaunchProviderScenario
{
    private const string Id = "provider-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        var root = Path.GetFullPath(Path.Combine(binaries, "providers-" + Guid.NewGuid().ToString("N")));
        var data = Path.Combine(root, "data"); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "intent.txt"), "durable");
        var packages = Path.Combine(root, "plugins"); var enginePackage = Path.Combine(packages, "application-launch"); var providerPackage = Path.Combine(packages, Id);
        Copy(Path.Combine(binaries, "engine-v1"), enginePackage); Manifest(enginePackage, "application-launch", "1.0.0", IsolatedExports.LaunchEngine, []);
        Copy(Path.Combine(binaries, "provider"), providerPackage); Manifest(providerPackage, Id, "1.0.0", IsolatedExports.LaunchProvider, ["application-launch"]);
        File.WriteAllText(Path.Combine(providerPackage, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Owned provider fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var settings = new Settings(); var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
        var handles = new List<IManagedApplicationProcess>(); var tasks = new List<Task>(); var errors = new List<Exception>();
        ApplicationServiceLaunchRequest Request() => new(Project, Guid.NewGuid(), "Owned", data, "fixture", "api", ".", "owned", [], []);
        try
        {
            Check((await providers.ReadAsync(Project, token)).Single() is { Enabled: true, PluginId: Id }, "Isolated provider not available via existing guarded registry");
            Check((await providers.ReadAsync(Guid.NewGuid(), token)).Count == 0, "Provider leaked to another project");
            errors.Add(await Failure(() => providers.StartAsync(Id, Request() with { ProjectId = Guid.NewGuid() }, token)));
            await settings.SetEnabledAsync(Project, Id, false, token); errors.Add(await Failure(() => providers.StartAsync(Id, Request(), token)));
            await settings.SetEnabledAsync(Project, Id, true, token);
            var expected = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                var start = providers.StartAsync(Id, Request(), token); tasks.Add(start); var handle = await start; handles.Add(handle);
                using var process = Process.GetProcessById(handle.Read().Pid); var published = false;
                foreach (var target in new[] { Id, "application-launch" })
                    Check(await Failure(() => runtime.ReloadAsync(target, expected, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(100), token)) is OperationCanceledException &&
                        !published && !process.HasExited && runtime.Read(target)?.State == "Running", "Provider/engine reload broke process lease");
                handle.Dispose(); Check(process.HasExited, "Explicit provider disposal did not release engine process");
                var next = "1." + round + ".0";
                var providerState = await runtime.ReloadAsync(Id, expected, _ => { Manifest(providerPackage, Id, next, IsolatedExports.LaunchProvider, ["application-launch"]); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                var engineState = await runtime.ReloadAsync("application-launch", expected, _ => { Copy(Path.Combine(binaries, "engine-v2"), enginePackage); Manifest(enginePackage, "application-launch", next, IsolatedExports.LaunchEngine, []); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                Check(providerState.RetiredGenerations == round && engineState.RetiredGenerations == round, "Proxy-safe dependency/retained disposed handles prevented collection");
                expected = next;
            }
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, providerCollections = 6, engineCollections = 6,
                guardedRegistry = true, heldProcessBlocksBothReloads = true, retainedHandlesAndTasks = true, installed = false }), token);
            Console.WriteLine("PASS isolated provider/engine dependency: guarded registry, real processes survive blocked reloads, 6+6 collections with retained handles/tasks. " + root);
        }
        finally { foreach (var handle in handles) handle.Dispose(); await app.StopAsync(token); GC.KeepAlive(handles); GC.KeepAlive(tasks); GC.KeepAlive(errors); }
    }
    private static async Task<Exception> Failure(Func<Task> action) { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected refusal"); }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Copy(string source, string target) { Directory.CreateDirectory(target); foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true); }
    private static void Manifest(string directory, string id, string version, string export, string[] dependencies) => File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new
    { id, name = "Owned provider/engine fixture", version, apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", exports = new[] { export }, dependencies, contributions = Array.Empty<object>() }));
}
