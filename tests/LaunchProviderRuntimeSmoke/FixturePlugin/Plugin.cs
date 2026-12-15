using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace LaunchProviderRuntime.Plugin;

public sealed class Plugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.AddSingleton<IApplicationLaunchProvider, Provider>();
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

// Intentionally no voluntary scope/settings guards: the host dispatcher must enforce them.
internal sealed class Provider(IApplicationLaunchEngine engine) : IApplicationLaunchProvider
{
    public string PluginId => "launch-runtime-proof";
    public bool SupportsIndependentComponents => true;
    public IReadOnlyList<ApplicationComponentAction> ComponentActions => [new("build-assets", "Web", "Пересобрать UI", "Только сборка ресурсов. UI, API и nginx не запускаются и не перезапускаются.", "fixture-assets-v1")];
    public async Task<IManagedApplicationProcess> StartActionAsync(ApplicationComponentActionRequest request, CancellationToken token)
    {
        var service = request.Service;
        await File.AppendAllTextAsync(Path.Combine(service.WorktreePath, "build.callbacks"), "action\n", CancellationToken.None);
        if (File.Exists(Path.Combine(service.WorktreePath, "build.mode")) && await File.ReadAllTextAsync(Path.Combine(service.WorktreePath, "build.mode"), token) == "hold-throw")
        {
            while (!File.Exists(Path.Combine(service.WorktreePath, "build.throw-release"))) await Task.Delay(20, token);
            throw new IOException("Owned action fixture failed after controlled callback release.");
        }
        if (File.Exists(Path.Combine(service.WorktreePath, "build.mode")) && await File.ReadAllTextAsync(Path.Combine(service.WorktreePath, "build.mode"), token) == "throw")
            throw new IOException("Owned action fixture failed before acknowledgement.");
        return await engine.StartAsync(new(service.ProjectId, service.OwnerId, service.WorktreePath, service.Directory, service.ScriptPath, [],
            new Dictionary<string, string> { ["FIXTURE_ACTION"] = request.ActionId }), token);
    }
    public async Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        var path = Path.Combine(request.WorktreePath, "recovery.fixture");
        var evidence = File.Exists(path) ? await File.ReadAllTextAsync(path, token) : "blocked";
        return new(evidence.StartsWith("clear", StringComparison.Ordinal), evidence, "Owned recovery fixture: " + evidence);
    }
    public async Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        var prefix = Path.Combine(request.WorktreePath, request.ServiceName);
        await File.AppendAllTextAsync(prefix + ".callbacks", "callback\n", CancellationToken.None);
        var mode = File.Exists(prefix + ".mode") ? await File.ReadAllTextAsync(prefix + ".mode", token) : "normal";
        if (mode is "wait" or "late")
        {
            await File.WriteAllTextAsync(prefix + ".waiting", "waiting", CancellationToken.None);
            while (!File.Exists(prefix + ".release")) await Task.Delay(20, mode == "late" ? CancellationToken.None : token);
        }
        if (mode == "throw") throw new InvalidOperationException("Fixture callback failed without returning a handle.");
        var handle = await engine.StartAsync(new(request.ProjectId, request.OwnerId, request.WorktreePath, request.Directory, request.ScriptPath,
            request.Ports.ToArray(), new Dictionary<string, string> { ["FIXTURE_PORT"] = request.Ports[0].ToString(),
                ["TODOGRAPH_APPLICATION_COMPONENTS"] = JsonSerializer.Serialize(request.SelectedComponents) }), mode == "late" ? CancellationToken.None : token);
        await File.WriteAllTextAsync(prefix + ".created", handle.Read().Pid.ToString(), CancellationToken.None);
        return mode is "bad-owner" or "cleanup-throw" or "cleanup-wait" or "quiescent-cleanup-throw" ? new Handle(handle, mode, prefix) : handle;
    }
}
internal sealed class Handle(IManagedApplicationProcess inner, string mode, string prefix) : IManagedApplicationProcess
{
    public ApplicationProcessSnapshot Read() => mode == "bad-owner" ? inner.Read() with { OwnerId = Guid.Empty } : inner.Read();
    public Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token) => inner.CheckHttpAsync(probe, token);
    public void Stop()
    {
        if (mode == "quiescent-cleanup-throw")
        {
            File.AppendAllText(prefix + ".stop-count", "stop\n");
            throw new IOException("Owned fixture Stop outcome is unconfirmed.");
        }
        inner.Stop();
    }
    public void Dispose()
    {
        if (mode == "cleanup-wait")
        {
            File.WriteAllText(prefix + ".cleanup-waiting", "waiting");
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (!File.Exists(prefix + ".cleanup-release"))
            {
                if (DateTime.UtcNow > deadline) throw new IOException("Owned cleanup fixture timed out");
                Thread.Sleep(20);
            }
        }
        inner.Dispose(); File.AppendAllText(prefix + ".disposed", "disposed\n");
        if (mode is "cleanup-throw" or "quiescent-cleanup-throw") throw new IOException("Fixture threw after disposing its own job.");
    }
}
