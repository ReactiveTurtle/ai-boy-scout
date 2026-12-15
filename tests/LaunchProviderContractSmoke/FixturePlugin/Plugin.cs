using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace LaunchProviderContract.Plugin;

public sealed class Plugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.AddSingleton<IApplicationLaunchProvider, Provider>();
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

// Deliberately test policy, not ServiceManagement source and not a second configuration/instance store.
internal sealed class Provider(IApplicationLaunchEngine engine, IServiceScopeFactory scopes) : IApplicationLaunchProvider
{
    public string PluginId => "launch-contract-proof";
    public async Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!scope.ServiceProvider.GetRequiredService<IPluginProjectScope>().Allows(PluginId, request.ProjectId) ||
            (await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().DisabledAsync(request.ProjectId, token)).Contains(PluginId))
            throw new InvalidOperationException("Fixture provider unavailable for this project.");
        if (request.ServiceName != "coordinator-proof" || request.Ports.Count != 1 || request.SelectedComponents is not { Count: 2 } ||
            !request.SelectedComponents.SequenceEqual(["Api", "Web"], StringComparer.Ordinal))
            throw new ArgumentException("The fixture only accepts the captured coordinator and canonical Api/Web composition.");
        return await engine.StartAsync(new(request.ProjectId, request.OwnerId, request.WorktreePath, request.Directory, request.ScriptPath,
            request.Ports.ToArray(), new Dictionary<string, string>
            {
                ["FIXTURE_PORT"] = request.Ports.Single().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["TODOGRAPH_TASK_TITLE"] = request.OwnerLabel,
                ["TODOGRAPH_APPLICATION_COMPONENTS"] = JsonSerializer.Serialize(request.SelectedComponents),
            }), token);
    }
}
