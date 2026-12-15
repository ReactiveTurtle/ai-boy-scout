using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using Microsoft.AspNetCore.Mvc;

namespace TodoGraph.DevelopmentChatPlugin;

public sealed class DevelopmentChatPlugin : ITodoGraphPlugin, IDevelopmentChatFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ChatConnectionStore>();
        services.AddSingleton<IDevelopmentChatFeature>(this);
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ExternalChatJson.Default));
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/projects/{projectId:guid}");
        ExternalChatEndpoints.Map(group);
        group.MapPost("/coordinator/connection", async (Guid projectId, [FromBody] DevelopmentCoordinatorInput request, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Json(await dialog.ConnectCoordinatorAsync(projectId, request, token)));
        group.MapPost("/coordinator/connection/check", async (Guid projectId, [FromBody] DevelopmentCoordinatorDecision request, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Json(await dialog.CheckCoordinatorAsync(projectId, request, token)));
        group.MapGet("/coordinator/history", async (Guid projectId, Guid? ownerId, string? directory, string? cursor, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Json(await dialog.CoordinatorHistoryAsync(projectId, ownerId, directory, cursor, token)));
        group.MapGet("/dialog", async (Guid projectId, Guid? ownerId, string? directory, long? before, Guid? requestId, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Json(await dialog.ReadAsync(projectId, ownerId, directory, before, requestId, token)));
        group.MapPost("/dialog", async (Guid projectId, HttpRequest request, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Accepted(value: await dialog.SendAsync(projectId, request, token)));
        group.MapPost("/assignments/control", async (Guid projectId, [FromBody] DevelopmentDialogControl request, [FromServices] IDevelopmentDialog dialog, CancellationToken token) =>
            Results.Json(await dialog.ControlAsync(projectId, request, token)));
    }
}
