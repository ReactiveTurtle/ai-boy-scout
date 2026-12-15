using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class LaunchEngineScenario
{
    private const string Id = "engine-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        var root = Path.GetFullPath(Path.Combine(binaries, "engines-" + Guid.NewGuid().ToString("N")));
        var package = Path.Combine(root, "plugins", Id); var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "intent.txt"), "durable"); Copy(Path.Combine(binaries, "engine-v1"), package); Manifest(package, "1.0.0");
        File.WriteAllText(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Owned fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var settings = new Settings(); var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, Path.Combine(root, "plugins"), logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var engine = app.Services.GetRequiredService<IApplicationLaunchEngine>();
        var handles = new List<IManagedApplicationProcess>(); var errors = new List<Exception>(); var tasks = new List<Task>();
        ApplicationProcessRequest Request(string script = "owned") => new(Project, Guid.NewGuid(), data, ".", script, []);
        try
        {
            Check(engine.GetType().Assembly == typeof(PluginCatalog).Assembly && engine.Supported && engine.SupportsPackageScripts, "Root kept private engine/incorrect capability flags");
            errors.Add(await Failure(() => engine.StartAsync(Request() with { ProjectId = Guid.NewGuid() }, token)));
            await settings.SetEnabledAsync(Project, Id, false, token); errors.Add(await Failure(() => engine.StartAsync(Request(), token)));
            await settings.SetEnabledAsync(Project, Id, true, token);
            var handle = await engine.StartAsync(Request(), token); handles.Add(handle); var pid = handle.Read().Pid;
            using var ownedProcess = Process.GetProcessById(pid); var published = false;
            Check(await Failure(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)) is OperationCanceledException &&
                !published && !ownedProcess.HasExited && runtime.Read(Id)?.State == "Running", "Reload stopped a live process or ignored its generation lease");
            var probe = handle.CheckHttpAsync(new(1, "/hold", 200, 1), token); tasks.Add(probe);
            await Wait(() => File.Exists(Path.Combine(data, "probe.entered")), token);
            var dispose = Task.Run(handle.Dispose, token); tasks.Add(dispose);
            Check(await Failure(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)) is OperationCanceledException &&
                !published && !dispose.IsCompleted && !ownedProcess.HasExited, "Async probe/disposal escaped the process lease");
            await File.WriteAllTextAsync(Path.Combine(data, "probe.release"), "release", token); await probe; await dispose;
            Check(ownedProcess.HasExited, "Dispose did not terminate the exact owned process"); handle.Dispose();

            var expected = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                var failedStart = engine.StartAsync(Request("throw"), token); tasks.Add(failedStart); errors.Add(await Failure(() => failedStart));
                var process = await engine.StartPackageScriptAsync(Id, Request(round % 2 == 0 ? "dispose-failure" : "owned"), token); handles.Add(process);
                Check(process.Read().Output.Single() == (round == 1 ? "1.0.0.0" : "1.1.0.0"), "Root engine dispatched to stale generation");
                var failedProbe = process.CheckHttpAsync(new(1, "/throw", 200, 1), token); tasks.Add(failedProbe); errors.Add(await Failure(() => failedProbe));
                if (round % 2 == 0) errors.Add(await Failure(() => Task.Run(process.Dispose, token))); else process.Dispose();
                var next = "1." + round + ".0";
                var state = await runtime.ReloadAsync(Id, expected, _ => { Copy(Path.Combine(binaries, "engine-v2"), package); Manifest(package, next); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                Check(state.RetiredGenerations == round, "Retained root engine/handle/Task/exception prevented collection"); expected = next;
            }
            Check(errors.All(error => error.GetType().Assembly == typeof(Exception).Assembly && error.InnerException is null &&
                !error.ToString().Contains("IsolatedRuntimeFixture", StringComparison.Ordinal)), "Private exception/stack escaped process boundary");
            var shutdownHandle = await engine.StartAsync(Request(), token); handles.Add(shutdownHandle);
            using var shutdownProcess = Process.GetProcessById(shutdownHandle.Read().Pid);
            await app.StopAsync(token);
            Check(shutdownProcess.HasExited, "Full host shutdown waited for an unowned client disposal instead of releasing its process handle");
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, retiredGenerations = 6, realOwnedOsProcess = true,
                heldHandleAndProbeBlockReload = true, disposedHandlesAndTasksRetained = true, projectGuards = true, fullHostShutdownReleasesOwnedHandle = true, installed = false }), token);
            Console.WriteLine("PASS isolated engine/handles: real OS process survives blocked reload, held probe/disposal lease, guards/errors, 6 collected generations. " + root);
        }
        finally
        {
            File.WriteAllText(Path.Combine(data, "probe.release"), "cleanup");
            foreach (var handle in handles) try { handle.Dispose(); } catch { }
            await app.StopAsync(token); GC.KeepAlive(handles); GC.KeepAlive(tasks); GC.KeepAlive(errors); GC.KeepAlive(engine);
        }
    }
    private static async Task<Exception> Failure(Func<Task> action) { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected refusal did not happen"); }
    private static async Task Wait(Func<bool> condition, CancellationToken token) { var until = DateTime.UtcNow.AddSeconds(10); while (!condition()) { if (DateTime.UtcNow > until) throw new Exception("Owned fixture timed out"); await Task.Delay(20, token); } }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Copy(string source, string target) { Directory.CreateDirectory(target); foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true); }
    private static void Manifest(string directory, string version) => File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new
    { id = Id, name = "Owned engine fixture", version, apiVersion = 1, assembly = "RuntimeFixture.dll", contributions = Array.Empty<object>(), runtimeMode = "isolated-v1", exports = new[] { IsolatedExports.LaunchEngine } }));
}
