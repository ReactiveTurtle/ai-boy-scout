using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class RestartAdmissionScenario
{
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var root = Path.GetFullPath(Path.Combine(binaries, "restart-" + Guid.NewGuid().ToString("N")));
        var plugins = Path.Combine(root, "plugins"); var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "intent.txt"), "durable-history", token);
        foreach (var (folder, id, exports, dependencies) in new[]
        {
            ("engine-v1", "engine-proof", new[] { "application-launch-engine" }, Array.Empty<string>()),
            ("provider", "provider-proof", new[] { "application-launch-provider" }, new[] { "engine-proof" }),
        })
        {
            var destination = Path.Combine(plugins, id); Copy(Path.Combine(binaries, folder), destination);
            await File.WriteAllTextAsync(Path.Combine(destination, "plugin.json"), JsonSerializer.Serialize(new
            {
                id, name = "Owned restart fixture", version = "1.0.0", apiVersion = 1,
                assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", exports, dependencies, contributions = Array.Empty<object>(),
            }), token);
            await File.WriteAllTextAsync(Path.Combine(destination, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = Project }), token);
        }
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddSingleton<IPluginProjectContext>(new Context(data)); builder.Services.AddSingleton<IPluginProjectSettings>(new Settings());
        builder.Services.AddSingleton<IPluginRestartApplicationAdmission, NoApplicationsRestartAdmission>();
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var catalog = PluginCatalog.Discover(builder.Services, plugins, logger.CreateLogger("Plugins"));
        var scripts = Path.Combine(root, "workspace", "scripts"); Directory.CreateDirectory(scripts);
        await File.WriteAllTextAsync(Path.Combine(scripts, "invoke-verify.ps1"), "# Owned path fixture only; never executed", token);
        await File.WriteAllTextAsync(Path.Combine(scripts, "workspace-lock.ps1"), "# Owned path fixture only; never executed", token);
        catalog.AddPluginMaintenance(builder.Services, Path.Combine(scripts, "invoke-verify.ps1"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        var targets = new Dictionary<string, string>(StringComparer.Ordinal) { ["engine-proof"] = "1.0.0", ["provider-proof"] = "1.0.0" };
        foreach (var id in targets.Keys) Check(runtime.Read(id)?.State == "Running", "Fixture did not start: " + id + " " + runtime.Read(id)?.Message);
        async Task Refused(Func<Task> action)
        {
            try { await action(); } catch (Exception error) when (error is InvalidOperationException or ArgumentException or OperationCanceledException) { return; }
            throw new Exception("Expected restart refusal was not observed.");
        }
        void Running() { foreach (var id in targets.Keys) Check(runtime.Read(id)?.State == "Running", "Partial preparation left a package unavailable: " + id); }
        await Refused(() => runtime.PrepareRestartAsync(Guid.NewGuid(), new Dictionary<string, string>(targets) { ["provider-proof"] = "9.0.0" }, TimeSpan.FromSeconds(2), token)); Running();
        var disabled = Path.Combine(plugins, "provider-proof", "disabled"); await File.WriteAllTextAsync(disabled, "", token);
        await Refused(() => runtime.PrepareRestartAsync(Guid.NewGuid(), targets, TimeSpan.FromSeconds(2), token)); Running(); File.Delete(disabled);

        var request = new ApplicationProcessRequest(Project, Guid.NewGuid(), data, ".", "fixture", []);
        using (var handle = await app.Services.GetRequiredService<IApplicationLaunchEngine>().StartAsync(request, token))
        {
            var pid = handle.Read().Pid;
            using var owned = Process.GetProcessById(pid);
            await Refused(() => runtime.PrepareRestartAsync(Guid.NewGuid(), targets, TimeSpan.FromSeconds(2), token)); Running();
            Check(!owned.HasExited && handle.Read().ProcessIds.Contains(pid), "Refused restart terminated its live process handle.");
            handle.Stop(); // Только собственный powershell fixture, не SM.
        }
        var held = http.GetAsync($"/api/plugins/engine-proof/projects/{Project}/hold", token);
        await Until(() => Directory.GetFiles(data, "*.request.entered").Length == 1, token);
        var entered = Directory.GetFiles(data, "*.request.entered").Single();
        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var preparing = runtime.PrepareRestartAsync(Guid.NewGuid(), targets, TimeSpan.FromSeconds(10), cancel.Token);
            await Until(() => runtime.Read("engine-proof")?.State == "Draining", token);
            using (var unavailable = await http.GetAsync($"/api/plugins/engine-proof/projects/{Project}/version", token))
                Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable, "New request bypassed restart drain.");
            cancel.Cancel(); await Refused(() => preparing); Running();
            await File.WriteAllTextAsync(entered[..^"entered".Length] + "release", "release", token);
            using var response = await held; Check(response.IsSuccessStatusCode, "Cancellation killed an already admitted request.");
        }
        var operation = Guid.NewGuid(); await runtime.PrepareRestartAsync(operation, targets, TimeSpan.FromSeconds(3), token);
        foreach (var id in targets.Keys) Check(runtime.Read(id)?.State == "RestartPrepared", "Pair not quiesced.");
        await runtime.PrepareRestartAsync(operation, targets, TimeSpan.FromSeconds(3), token); // Exact replay is read-only.
        await Refused(() => runtime.PrepareRestartAsync(operation, new Dictionary<string, string> { ["engine-proof"] = "1.0.0" }, TimeSpan.FromSeconds(3), token));
        await Refused(() => runtime.CancelRestartAsync(Guid.NewGuid(), targets, token));
        await Refused(() => runtime.CancelRestartAsync(operation, new Dictionary<string, string> { ["engine-proof"] = "1.0.0" }, token));
        foreach (var id in targets.Keys) Check(runtime.Read(id)?.State == "RestartPrepared", "Invalid replay/cancel changed original admission.");
        await Refused(() => app.Services.GetRequiredService<IApplicationLaunchEngine>().StartAsync(request, token));
        await runtime.CancelRestartAsync(operation, targets, token); Running();
        await RestartPipeScenario.RunAsync(plugins, Path.Combine(root, "workspace", "artifacts"), runtime, token); Running();
        await runtime.PrepareRestartAsync(Guid.NewGuid(), targets, TimeSpan.FromSeconds(3), token);
        await app.StopAsync(token); // Must not deadlock on the preparation maintenance semaphore.
        Check(File.ReadAllText(Path.Combine(data, "intent.txt")) == "durable-history", "Restart preparation modified durable history.");
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, internalSeamOnly = true, pairAdmission = true, liveHandleRefusedWithoutTermination = true,
            requestsDrainWithoutCancellation = true, cancellationResumes = true, partialFailureResumes = true,
            versionDisabledGuards = true, exactReplayAndCancel = true, noPublication = true, realServiceManagementStarted = false,
        }), token);
        Console.WriteLine("PASS host-internal restart admission: live handle preserved, pair/version/disabled, drain/cancel/exact replay, no publication: " + root);
    }
    private static async Task Until(Func<bool> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private static void Copy(string source, string destination)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        { var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
    }
    private static void Check(bool value, string error) { if (!value) throw new Exception(error); }
    private sealed class Context(string directory) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(project == Project ? directory : throw new UnauthorizedAccessException());
        public Task DemandIdleAsync(Guid project, string path, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Settings : IPluginProjectSettings
    {
        public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task SetEnabledAsync(Guid project, string id, bool enabled, CancellationToken token) => Task.CompletedTask;
    }
}
