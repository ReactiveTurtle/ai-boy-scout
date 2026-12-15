using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;
using ApplicationLaunch.Runtime;

namespace ApplicationLaunch.Plugin;

public sealed class ApplicationLaunchPlugin : ITodoGraphPlugin
{
    internal const string Id = "application-launch";
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IApplicationLaunchEngine>(provider => new ApplicationLaunchEngine(Id, provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<TimeProvider>()));
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/capability",
        ([FromServices] IApplicationLaunchEngine engine) => new JsonObject { ["supported"] = engine.Supported, ["packageScriptsSupported"] = engine.SupportsPackageScripts });
}
