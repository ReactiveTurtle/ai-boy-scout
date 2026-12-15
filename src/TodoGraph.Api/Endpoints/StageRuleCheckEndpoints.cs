using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.RuleReviews;

namespace TodoGraph.Api.Endpoints;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateStageRuleChecksRequest([property: JsonRequired] string ExpectedPlanHash);

public static class StageRuleCheckEndpoints
{
    public static IEndpointRouteBuilder MapStageRuleCheckEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapRoutes(endpoints, "/api/projects/{projectId:guid}/tasks/{taskId:guid}");
        MapRoutes(endpoints, "/api/projects/{projectId:guid}/workspaces/{taskId:guid}");
        return endpoints;
    }
    private static IEndpointRouteBuilder MapRoutes(IEndpointRouteBuilder endpoints, string root)
    {
        var group = endpoints.MapGroup(root + "/process-runs/{runId:guid}/stage-executions/{executionId:guid}/rule-checks");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
            { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return Results.Conflict(new { error = "Не удалось закрепить выбранные файлы; пакет не создан." }); }
        });
        group.MapPost("/", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, CreateStageRuleChecksRequest request, StageRuleCheckService service, CancellationToken token) =>
            await service.CreateAsync(projectId, taskId, runId, executionId, request.ExpectedPlanHash, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, StageRuleCheckService service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/assessment", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, StageRuleAssessmentService service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/findings/{findingId:guid}/fix-claims", async (
            Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId,
            RecordStageRuleFixClaim request, StageRuleFixClaimService service, CancellationToken token) =>
            await service.RecordAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, request, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/findings/{findingId:guid}/fix-claims", async (
            Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId,
            StageRuleFixClaimService service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        var recheck = group.MapGroup("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/findings/{findingId:guid}/fix-claims/{claimId:guid}/recheck");
        recheck.MapPost("/", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId, Guid claimId,
            PrepareStageRuleFindingRecheck request, StageRuleFindingRecheckJobs service, CancellationToken token) =>
            await service.PrepareAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, claimId, request, token) is { } view ? Results.Ok(view) : Results.NotFound());
        recheck.MapGet("/", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId, Guid claimId,
            StageRuleFindingRecheckJobs service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, claimId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        recheck.MapGet("/input-state", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId, Guid claimId,
            StageRuleFindingRecheckJobs service, CancellationToken token) =>
            await service.ReadInputStateAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, claimId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        recheck.MapPost("/dispatch", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId, Guid claimId,
            DispatchStageRuleFindingRecheck request, StageRuleFindingRecheckDispatch service, CancellationToken token) =>
            await service.QueueAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, claimId, request, token) is { } view ? Results.Ok(view) : Results.NotFound());
        recheck.MapGet("/dispatch", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, Guid findingId, Guid claimId,
            StageRuleFindingRecheckDispatch service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, findingId, claimId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/input-state", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, StageRuleCheckAttempts service, CancellationToken token) =>
            await service.StateAsync(projectId, taskId, runId, executionId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/attempts", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, CreateStageRuleAttempts request, StageRuleCheckAttempts service, CancellationToken token) =>
            await service.CreateAsync(projectId, taskId, runId, executionId, request, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/attempts/{roundId:guid}", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, StageRuleCheckAttempts service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/attempts/{roundId:guid}/dispatch", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, DispatchStageRules request, StageRuleDispatch service, CancellationToken token) =>
            await service.QueueAsync(projectId, taskId, runId, executionId, roundId, request.ExpectedInputsSha256, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/attempts/{roundId:guid}/dispatch", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, StageRuleDispatch service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/validation", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId,
            ValidateStageRuleReport request, StageRuleReportValidations service, CancellationToken token) =>
            await service.ValidateAsync(projectId, taskId, runId, executionId, roundId, attemptId, request.ExpectedAnswerSha256, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/validation", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId,
            StageRuleReportValidations service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/decisions", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId,
            DecideStageRuleReport request, StageRuleDecisionService service, CancellationToken token) =>
            await service.DecideAsync(projectId, taskId, runId, executionId, roundId, attemptId, request, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapGet("/attempts/{roundId:guid}/dispatch/{attemptId:guid}/decisions", async (Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId,
            StageRuleDecisionService service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        return endpoints;
    }
}
