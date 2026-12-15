using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Api.Endpoints;

public sealed record RuleCollectionRevisionRequest(int ExpectedRevision);
public sealed record ReconcileRuleCollectionRequest(int ExpectedRevision, Guid ChatId);

public static class RuleCollectionEndpoints
{
    public static IEndpointRouteBuilder MapRuleCollectionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/rule-collections");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidOperationException or DbUpdateException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            { return Results.Conflict(new { error = error.Message }); }
        });
        group.MapPost("/", async (Guid projectId, RequestRuleCollection request, RuleCollectionService service, CancellationToken token) =>
            Results.Ok(await service.RequestAsync(projectId, request, token)));
        group.MapGet("/", (Guid projectId, RuleCollectionService service, CancellationToken token) => service.ListAsync(projectId, token));
        group.MapGet("/{id:guid}", async (Guid projectId, Guid id, RuleCollectionService service, CancellationToken token) =>
            await service.GetAsync(projectId, id, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/{id:guid}/approve", async (Guid projectId, Guid id, RuleCollectionApproval request, RuleCollectionService service, CancellationToken token) =>
            Results.Ok(await service.ApproveAsync(projectId, id, request, token)));
        group.MapGet("/bindings/{processId:guid}", (Guid projectId, Guid processId, RuleCollectionService service, CancellationToken token) => service.BindingAsync(projectId, processId, token));
        group.MapGet("/versions/{versionId:guid}", async (Guid projectId, Guid versionId, RuleCollectionService service, CancellationToken token) =>
            await service.VersionAsync(projectId, versionId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/{id:guid}/source", async (Guid projectId, Guid id, string path, int offset, int length, RuleCollectionService service, CancellationToken token) =>
            await service.ReadSourceAsync(projectId, id, path, offset, length, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/{id:guid}/cancel", async (Guid projectId, Guid id, RuleCollectionRevisionRequest request, RuleCollectionService service, CancellationToken token) =>
        { await service.CancelAsync(projectId, id, request.ExpectedRevision, token); return Results.NoContent(); });
        group.MapPost("/{id:guid}/reconcile", async (Guid projectId, Guid id, ReconcileRuleCollectionRequest request, RuleCollectionService service,
            ModuleContracts.Sessions.IChatSessions chats, CancellationToken token) =>
        { await service.ReconcileAsync(projectId, id, request.ExpectedRevision, request.ChatId, chats, token); return Results.NoContent(); });
        return endpoints;
    }
}
