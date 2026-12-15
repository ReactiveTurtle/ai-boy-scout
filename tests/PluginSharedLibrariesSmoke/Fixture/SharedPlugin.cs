using System.Runtime.Loader;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using Owned.Common;
using Owned.Unlisted;

public sealed class SharedPlugin : ITodoGraphPlugin
{
    public SharedPlugin()
    {
        if (Environment.GetEnvironmentVariable("PLUGIN_SHARED_CONSTRUCTOR_MARKER") is { } path)
            File.AppendAllText(path, "author constructor executed\n");
    }
    public void ConfigureServices(IServiceCollection services) { services.AddSingleton<PrivateState>(); services.AddScoped<RequestState>(); }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/identity", ([FromServices] PrivateState state, [FromServices] RequestState request) =>
        Results.Text(new JsonObject { ["commonDefault"] = AssemblyLoadContext.GetLoadContext(typeof(CommonAnchor).Assembly) == AssemblyLoadContext.Default,
            ["frameworkDefault"] = AssemblyLoadContext.GetLoadContext(CommonAnchor.FrameworkType.Assembly) == AssemblyLoadContext.Default,
            ["commonIdentity"] = CommonAnchor.Identity.ToString(), ["commonVersion"] = typeof(CommonAnchor).Assembly.GetName().Version!.ToString(),
            ["unlistedDefault"] = AssemblyLoadContext.GetLoadContext(typeof(UnlistedAnchor).Assembly) == AssemblyLoadContext.Default,
            ["unlistedVersion"] = typeof(UnlistedAnchor).Assembly.GetName().Version!.ToString(),
            ["unlistedIdentity"] = UnlistedAnchor.Identity.ToString(), ["privateState"] = state.Id.ToString(), ["requestState"] = request.Id.ToString() }.ToJsonString(), "application/json"));
}
public sealed class PrivateState { public Guid Id { get; } = Guid.NewGuid(); }
public sealed class RequestState { public Guid Id { get; } = Guid.NewGuid(); }
