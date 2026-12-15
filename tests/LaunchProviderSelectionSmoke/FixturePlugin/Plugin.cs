using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace SelectionProof;

public sealed class Plugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IApplicationLaunchProvider, Provider>();
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}
internal sealed class Provider : IApplicationLaunchProvider
{
    public string PluginId => typeof(Provider).Assembly.GetName().Name!;
    public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        File.WriteAllText(Path.Combine(request.WorktreePath, "provider-called.marker"), PluginId);
        throw new InvalidOperationException("Selection must never invoke the launch callback.");
    }
}
