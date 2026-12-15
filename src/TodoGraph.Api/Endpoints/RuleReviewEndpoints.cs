using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Api.Endpoints;

public sealed record RuleReviewDecisionRequest(int ExpectedRevision, RuleReviewDecision Decision);
public sealed record RetryRuleCheckRequest(int ExpectedRevision, string RuleId);
public sealed record AdoptTaskRuleSetRequest(int ExpectedRevision, Guid RuleSetId, Guid EntryStageId, IReadOnlyList<string> InputPaths, string Model, string? Variant)
{
    public IReadOnlyList<Guid>? ProtectedStageIds { get; init; }
}
public sealed record ReconcileRuleCheckRequest(Guid AttemptId, Guid ChatId, int ExpectedRevision);

public static class RuleReviewEndpoints
{
    public static IEndpointRouteBuilder MapRuleReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidOperationException or DbUpdateException) { return Results.Conflict(new { error = error.Message }); }
            catch (IOException error) { return Results.Conflict(new { error = error.Message }); }
        });
        group.MapGet("/rule-review", async (Guid projectId, RuleReviewService service, CancellationToken token) =>
            await service.ProjectAsync(projectId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/rule-review/sources", (Guid projectId, PreviewRuleSources request, RuleReviewService service, CancellationToken token) => service.SourcesAsync(projectId, request, token));
        group.MapPost("/rule-review/rule-sets", (Guid projectId, ApproveProjectRules request, RuleReviewService service, CancellationToken token) => service.ApproveAsync(projectId, request, token));
        group.MapPut("/rule-review/policy", async (Guid projectId, SetProjectReviewPolicy request, RuleReviewService service, CancellationToken token) =>
        { await service.SetPolicyAsync(projectId, request, token); return Results.NoContent(); });
        MapOwnerRoutes(group.MapGroup("/tasks/{taskId:guid}/rule-review"));
        MapOwnerRoutes(group.MapGroup("/workspaces/{taskId:guid}/rule-review"));
        return endpoints;
    }
    private static void MapOwnerRoutes(RouteGroupBuilder group)
    {
        group.MapGet("", async (Guid projectId, Guid taskId, RuleReviewService service, CancellationToken token) =>
            await service.TaskAsync(projectId, taskId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/refresh", async (Guid projectId, Guid taskId, RuleReviewService service, CancellationToken token) =>
            Results.Ok(new { ready = await service.PrepareAsync(projectId, taskId, token) }));
        group.MapPost("/generations/{generationId:guid}/decisions", async (Guid projectId, Guid taskId, Guid generationId,
            RuleReviewDecisionRequest request, RuleReviewService service, CancellationToken token) =>
        { await service.DecideAsync(projectId, taskId, generationId, request.ExpectedRevision, request.Decision, token); return Results.NoContent(); });
        group.MapPost("/generations/{generationId:guid}/retry", async (Guid projectId, Guid taskId, Guid generationId,
            RetryRuleCheckRequest request, RuleReviewService service, CancellationToken token) =>
        { await service.RetryAsync(projectId, taskId, generationId, request.ExpectedRevision, request.RuleId, token); return Results.NoContent(); });
        group.MapPost("/adopt", async (Guid projectId, Guid taskId, AdoptTaskRuleSetRequest request, RuleReviewService service, CancellationToken token) =>
        { await service.AdoptAsync(projectId, taskId, request.ExpectedRevision, request.RuleSetId, request.EntryStageId, request.InputPaths, request.Model, request.Variant, token, request.ProtectedStageIds); return Results.NoContent(); });
        group.MapGet("/generations/{generationId:guid}/material", (Guid projectId, Guid taskId, Guid generationId,
            string path, int offset, int length, RuleReviewService service, CancellationToken token) => service.ReadMaterialAsync(projectId, taskId, generationId, path, offset, length, token));
        group.MapPost("/request-fix", async (Guid projectId, Guid taskId, RequestRuleFindingFix request,
            RuleReviewService service, TodoGraph.Application.Processes.IArtifactCommentRepository comments, CancellationToken token) =>
        { await service.RequestFixAsync(projectId, taskId, request, comments, token); return Results.NoContent(); });
        group.MapPost("/reconcile", async (Guid projectId, Guid taskId, ReconcileRuleCheckRequest request,
            RuleReviewService service, ModuleContracts.Sessions.IChatSessions chats, CancellationToken token) =>
        { await service.ReconcileAsync(projectId, taskId, request.AttemptId, request.ChatId, request.ExpectedRevision, chats, token); return Results.NoContent(); });
    }
}
