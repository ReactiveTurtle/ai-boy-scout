using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace PluginUpdateFixture;

public sealed class UpdatablePlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/version", () =>
        Results.Json(new System.Text.Json.Nodes.JsonObject { ["version"] = typeof(UpdatablePlugin).Assembly.GetName().Version!.ToString() }));
}
