using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace ProjectOwnedPlugin;

public sealed class ProjectOwnedPlugin : ITodoGraphPlugin
{
    private int calls;
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/state", (Guid projectId) => State(projectId, calls));
        endpoints.MapPost("/projects/{projectId:guid}/action", (Guid projectId) => State(projectId, ++calls));
        endpoints.MapGet("/unscoped", () => State(null, ++calls));
    }
    private static IResult State(Guid? projectId, int calls) => Results.Json(new System.Text.Json.Nodes.JsonObject
    { ["projectId"] = projectId?.ToString(), ["calls"] = calls });
}
