using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace DispatchFixture;

public sealed class Plugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<Lease>();
        switch (Environment.GetEnvironmentVariable("TODOGRAPH_DISPATCH_FIXTURE_REGISTRATION"))
        {
            case "factory": services.AddScoped<IApplicationLaunchProvider>(provider => ActivatorUtilities.CreateInstance<UncheckedProvider>(provider)); break;
            case "singleton": services.AddSingleton<IApplicationLaunchProvider, UncheckedProvider>(); break;
            case "transient": services.AddTransient<IApplicationLaunchProvider, UncheckedProvider>(); break;
            case "instance": services.AddSingleton<IApplicationLaunchProvider>(new InstanceProvider()); break;
            case "keyed": services.AddKeyedScoped<IApplicationLaunchProvider, UncheckedProvider>("author-key"); break;
            default:
                services.AddScoped<IApplicationLaunchProvider, UncheckedProvider>();
                if (Environment.GetEnvironmentVariable("TODOGRAPH_DISPATCH_FIXTURE_REGISTRATION") == "duplicate")
                    services.AddScoped<IApplicationLaunchProvider, UncheckedProvider>();
                break;
        }
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

internal sealed class Lease(IConfiguration configuration) : IAsyncDisposable
{
    internal bool Disposed { get; private set; }
    internal void Write(string text) => File.AppendAllText(configuration["DispatchFixture:Journal"]!, text + "\n");
    public ValueTask DisposeAsync()
    {
        if (Disposed) throw new Exception("Provider scope disposed twice");
        Disposed = true; Write("scope-disposed"); return ValueTask.CompletedTask;
    }
}

// Deliberately does not check ownership, enabled state or dependencies: only the HOST may protect this callback.
internal sealed class UncheckedProvider(Lease lease, IConfiguration configuration) : IApplicationLaunchProvider, IAsyncDisposable
{
    public string PluginId => configuration["DispatchFixture:Mode"] == "mismatch" ? "other-package" : "launch-dispatch-proof";
    public bool SupportsIndependentComponents => configuration["DispatchFixture:Mode"] == "components" || configuration["DispatchFixture:Mode"]?.StartsWith("actions", StringComparison.Ordinal) == true;
    public IReadOnlyList<ApplicationComponentAction> ComponentActions => configuration["DispatchFixture:Mode"] == "actions-too-many"
        ? Enumerable.Repeat(new ApplicationComponentAction("build-assets", "Web", "Собрать", "Только сборка", "fixture-v1"), 17).ToArray()
        : configuration["DispatchFixture:Mode"] == "actions-invalid"
        ? [new("../command", "Web", "Собрать", "Только сборка", "fixture-v1")]
        : configuration["DispatchFixture:Mode"]?.StartsWith("actions", StringComparison.Ordinal) == true
        ? [new("build-assets", "Web", "Пересобрать UI", "Только сборка ресурсов, без запуска и перезапуска компонентов.",
            File.Exists(configuration["DispatchFixture:ContractFile"]) ? File.ReadAllText(configuration["DispatchFixture:ContractFile"]!) : "fixture-assets-v1")] : [];
    public async Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        lease.Write("callback");
        if (configuration["DispatchFixture:Mode"] == "throw") throw new InvalidOperationException("Fixture callback failed");
        if (configuration["DispatchFixture:Mode"] == "wait") await Task.Delay(Timeout.Infinite, token);
        if (configuration["DispatchFixture:Mode"] == "null") return null!;
        return new Handle(lease, request);
    }
    public async Task<IManagedApplicationProcess> StartActionAsync(ApplicationComponentActionRequest request, CancellationToken token)
    {
        // Намеренно нет добровольных scope/enablement/contract проверок: их обеспечивает host.
        lease.Write("action");
        if (configuration["DispatchFixture:Mode"] == "actions-wait") await Task.Delay(Timeout.Infinite, token);
        if (configuration["DispatchFixture:Mode"] == "actions-release")
            while (!File.Exists(configuration["DispatchFixture:ReleaseFile"])) await Task.Delay(10, token);
        return new Handle(lease, request.Service);
    }
    public ValueTask DisposeAsync() { lease.Write("provider-disposed"); return ValueTask.CompletedTask; }
}

internal sealed class InstanceProvider : IApplicationLaunchProvider
{
    public string PluginId => "launch-dispatch-proof";
    public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token) =>
        throw new InvalidOperationException("Instance registration callback reached");
}

internal sealed class Handle(Lease lease, ApplicationServiceLaunchRequest request) : IManagedApplicationProcess
{
    public ApplicationProcessSnapshot Read()
    {
        if (lease.Disposed) throw new Exception("Provider scope released before its handle");
        return new(Guid.NewGuid(), request.ProjectId, request.OwnerId, request.WorktreePath, 0, [], null, "Exited", [], ["ports:" + string.Join(',', request.Ports)]);
    }
    public Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token) => throw new NotSupportedException();
    public void Stop() { _ = Read(); lease.Write("stop"); }
    public void Dispose() { _ = Read(); lease.Write("handle-disposed"); }
}
