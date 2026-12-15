using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

// Проверка actual isolated DLL/guards/lifetime; native build и конечный UI проверяются следующим срезом.
internal static class ComponentActionDispatchChecks
{
    internal static async Task RunAsync(string fixturePackage)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "component-action-contract", Guid.NewGuid().ToString("N")));
        var packages = Path.Combine(output, "plugins"); var folder = Path.Combine(packages, "launch-dispatch-proof"); Directory.CreateDirectory(folder);
        foreach (var source in Directory.GetFiles(fixturePackage)) File.Copy(source, Path.Combine(folder, Path.GetFileName(source)));
        const string id = "launch-dispatch-proof"; var project = Guid.NewGuid(); var owner = Guid.NewGuid();
        var descriptor = new ApplicationComponentAction("build-assets", "Web", "Пересобрать UI", "Только сборка ресурсов, без запуска и перезапуска компонентов.", "fixture-assets-v1");
        var ports = new[] { 4567 }; var selected = new[] { "Web" };
        var service = new ApplicationServiceLaunchRequest(project, owner, "Own fixture", output, "profile-v1", "Web", ".", ".todograph/launch/own.ps1", ports, selected) { ComponentName = "Web" };
        var action = new ApplicationComponentActionRequest(Guid.NewGuid(), descriptor.Id, descriptor.Contract, service);
        await File.WriteAllTextAsync(Path.Combine(folder, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project }), token);
        await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new { id, name = id, version = "1.0.0", apiVersion = 1,
            runtimeMode = "isolated-v1", exports = new[] { "application-launch-provider" }, assembly = "LaunchProviderDispatch.Plugin.dll",
            dependencies = new[] { "application-launch" }, contributions = Array.Empty<object>() }), token);
        foreach (var dependency in new[] { "application-launch", "engine-support" })
        {
            var path = Path.Combine(packages, dependency); Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "plugin.json"), JsonSerializer.Serialize(new { id = dependency, name = dependency, version = "1.0.0", apiVersion = 1,
                dependencies = dependency == "application-launch" ? new[] { "engine-support" } : [], contributions = Array.Empty<object>() }), token);
        }
        var checks = new List<string>();
        await using (var app = Build("normal", new Settings(), "old"))
        {
            await app.StartAsync(token); var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            Check((await providers.ReadAsync(project, token)).Single().ComponentActions.Count == 0, "Old provider advertised actions");
            await Refuses(() => providers.StartActionAsync(id, action, token));
            Check(!Lines("old").Any(line => line is "callback" or "action"), "Old action fell back to Start");
            await app.StopAsync(token);
        }
        checks.Add("old/default provider has no actions; unsupported action never invokes Start");

        foreach (var mode in new[] { "actions-too-many", "actions-invalid" })
        {
            await using var app = Build(mode, new Settings(), mode); await app.StartAsync(token);
            var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            Check(!(await providers.ReadAsync(project, token)).Single().Enabled, "Malformed metadata advertised an enabled provider");
            await Refuses(() => providers.StartActionAsync(id, action, token));
            Check(!Lines(mode).Any(line => line is "callback" or "action"), "Malformed metadata reached action callback");
            await app.StopAsync(token);
        }
        checks.Add("oversized and unsafe declaration rejected before action execution");

        var settings = new Settings();
        await using (var app = Build("actions", settings, "guarded"))
        {
            await app.StartAsync(token); var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            var metadata = (await providers.ReadAsync(project, token)).Single();
            Check(metadata.Enabled && metadata.SupportsIndependentComponents && metadata.ComponentActions.SequenceEqual([descriptor]), "Actual isolated action metadata was lost");
            Check(metadata.ComponentActions is not ApplicationComponentAction[], "Mutable action metadata array escaped");
            await Refuses(() => providers.StartActionAsync(id, action with { OperationId = Guid.Empty }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { ActionId = "undeclared" }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { ExpectedContract = "changed" }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { Service = service with { ComponentName = "Api", ServiceName = "Api", SelectedComponents = ["Api"] } }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { Service = service with { ServiceName = "Different" } }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { Service = service with { Ports = [0] } }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { Service = service with { SelectedComponents = ["Web", "Api"] } }, token));
            await Refuses(() => providers.StartActionAsync(id, action with { Service = service with { ProjectId = Guid.NewGuid() } }, token));
            await Refuses(() => providers.StartActionAsync("missing-provider", action, token));
            foreach (var disabled in new[] { id, "application-launch", "engine-support" })
            {
                settings.Disabled.Add(disabled);
                Check(!(await providers.ReadAsync(project, token)).Single().Enabled, "Disabled action advertised enabled");
                await Refuses(() => providers.StartActionAsync(id, action, token)); settings.Disabled.Clear();
            }
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel(); await Cancels(() => providers.StartActionAsync(id, action, cancelled.Token));
            }
            settings.DisableOnRead = settings.ReadCount + 2;
            await Refuses(() => providers.StartActionAsync(id, action, token));
            settings.Disabled.Clear(); settings.DisableOnRead = 0;
            var contractFile = Path.Combine(output, "guarded.contract");
            await File.WriteAllTextAsync(contractFile, "fixture-assets-v2", token);
            await Refuses(() => providers.StartActionAsync(id, action, token));
            File.Delete(contractFile);
            Check(!Lines("guarded").Any(line => line is "action" or "callback"), "A refused action reached the unchecked callback");
            using var handle = await providers.StartActionAsync(id, action, token);
            Check(handle.Read().OwnerId == owner && Lines("guarded").Count(line => line == "action") == 1, "Exact action/owner lost");
            Check(!Lines("guarded").Contains("callback"), "Action called component Start");
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var published = false;
            var drain = runtime.ReloadAsync(id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token);
            Check(runtime.Read(id)?.State == "Draining", "Action handle did not keep its generation leased");
            await Refuses(() => providers.StartActionAsync(id, action, token));
            await Cancels(async () => { await drain; });
            Check(!published && runtime.Read(id)?.State == "Running", "Scoped maintenance bypassed the live action handle");
            var before = Lines("guarded").Length; settings.Disabled.Add(id);
            handle.Stop(); handle.Dispose();
            Check(Lines("guarded").Skip(before).SequenceEqual(["stop", "handle-disposed", "provider-disposed", "scope-disposed"]), "Action scope/lease was not disposed exactly once after disable");
            settings.Disabled.Clear(); await app.StopAsync(token);
        }
        checks.Add("actual isolated declarations and repeated contract validation; undeclared/stale/foreign/disabled/transitive/cancelled actions never reach unchecked callback");
        checks.Add("action handle pins generation through drain deadline; Stop/Dispose still work after disable; no component Start fallback");

        await using (var app = Build("actions-release", new Settings(), "snapshot"))
        {
            await app.StartAsync(token); var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            var pending = providers.StartActionAsync(id, action, token);
            while (!Lines("snapshot").Contains("action")) await Task.Delay(10, token);
            ports[0] = 9999; selected[0] = "Different";
            await File.WriteAllTextAsync(Path.Combine(output, "snapshot.release"), "own fixture release", token);
            using var handle = await pending;
            Check(handle.Read().Output.SequenceEqual(["ports:4567"]), "Caller mutation changed the admitted action snapshot");
            handle.Dispose(); await app.StopAsync(token);
        }
        await using (var app = Build("actions-wait", new Settings(), "cancelled"))
        {
            await app.StartAsync(token); var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pending = providers.StartActionAsync(id, action with { Service = service with { Ports = [], SelectedComponents = ["Web"] } }, cancel.Token);
            while (!Lines("cancelled").Contains("action")) await Task.Delay(10, token);
            cancel.Cancel(); await Cancels(() => pending);
            Check(Lines("cancelled").TakeLast(3).SequenceEqual(["action", "provider-disposed", "scope-disposed"]), "Cancelled action leaked its private scope");
            await app.StopAsync(token);
        }
        checks.Add("input collections captured before await; in-flight cancellation disposes private scope without replay");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualIsolatedDll = true,
            productionPackagesInstalled = false, realServiceManagementStarted = false, uiImplemented = false, nativeBuildExecuted = false, checks }), token);
        Console.WriteLine("PASS guarded isolated component action contract: " + output);

        string[] Lines(string name) => File.Exists(Path.Combine(output, name + ".log")) ? File.ReadAllLines(Path.Combine(output, name + ".log")) : [];
        WebApplication Build(string mode, Settings preferences, string name)
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.SetMinimumLevel(LogLevel.Critical); builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["DispatchFixture:Mode"] = mode,
                ["DispatchFixture:Journal"] = Path.Combine(output, name + ".log"), ["DispatchFixture:ContractFile"] = Path.Combine(output, name + ".contract"),
                ["DispatchFixture:ReleaseFile"] = Path.Combine(output, name + ".release") });
            builder.Services.AddSingleton<IPluginProjectSettings>(preferences);
            using var logging = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
            var catalog = PluginCatalog.Discover(builder.Services, packages, logging.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Refuses(Func<Task<IManagedApplicationProcess>> action)
    {
        try { using var unexpected = await action(); }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or NotSupportedException) { return; }
        throw new Exception("Host admitted an unavailable action.");
    }
    private static async Task Cancels(Func<Task> action)
    {
        try { await action(); } catch (OperationCanceledException) { return; }
        throw new Exception("Action cancellation was ignored.");
    }
    private sealed class Settings : IPluginProjectSettings
    {
        internal HashSet<string> Disabled { get; } = [];
        internal int ReadCount { get; private set; }
        internal int DisableOnRead { get; set; }
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); ReadCount++;
            if (ReadCount == DisableOnRead) Disabled.Add("launch-dispatch-proof");
            return Task.FromResult<IReadOnlySet<string>>(Disabled.ToHashSet());
        }
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
}
