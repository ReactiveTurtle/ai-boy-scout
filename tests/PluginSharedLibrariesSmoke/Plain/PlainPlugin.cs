using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
public sealed class PlainPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/identity", () => Results.Text("{\"plain\":true}", "application/json"));
}
