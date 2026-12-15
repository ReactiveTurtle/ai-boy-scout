using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Endpoints;

public sealed record CreateProcessRequest(string Name, string InitialStageInstructions);
public sealed record RenameProcessRequest(string Name);
public sealed record SetProcessOpenCodeProfileRequest(string Model, string Prompt, string? Variant);
public sealed record AddProcessBlockRequest(string InitialStageInstructions);
public sealed record ProcessInstructionsRequest(string Title, string Instructions);
public sealed record SetStageOpenCodeProfileOverrideRequest(string? Model, string? Variant);
public sealed record ReorderProcessBlocksRequest(IReadOnlyList<Guid> BlockIds);
public sealed record ReorderProcessStagesRequest(IReadOnlyList<Guid> StageIds);
public sealed record SetProcessStageBackwardLinkRequest(Guid TargetStageId, int MaxRepeats);
public sealed record StageWorkflowRequest(IReadOnlyList<StageTransition> Transitions, IReadOnlyList<StageInputField> Fields,
    IReadOnlyList<StageUserAction> Actions, bool? RequiresApproval)
{
    public StageRouting? Routing { get; init; }
    public StageRouteSelection? Selection { get; init; }
}
public sealed record SetStageBehaviorRequest(string? CompletionCriteria, StageWorkflowRequest? Workflow);
public sealed record ApplyProcessTextRequest(int ExpectedRevision, string SourceText, string Summary);
public sealed record ValidateProcessTextRequest(int ExpectedRevision, string SourceText);

public static class ProcessEndpoints
{
    public static IEndpointRouteBuilder MapProcessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/processes/{processId:guid}/source/validate", async Task<IResult> (
            Guid processId, ValidateProcessTextRequest request, ProcessCatalogHandler handler, CancellationToken cancellationToken) =>
        {
            try
            {
                return await handler.ValidateTextAsync(processId, request.ExpectedRevision, request.SourceText, cancellationToken)
                    ? Results.NoContent() : Results.NotFound();
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = exception.Message }); }
        });

        endpoints.MapDelete("/api/processes/{processId:guid}", async Task<IResult> (
            Guid processId, ProcessCatalogHandler handler, CancellationToken cancellationToken) =>
        {
            try
            {
                return await handler.DeleteAsync(processId, cancellationToken) ? Results.NoContent() : Results.NotFound();
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        endpoints.MapPut("/api/processes/{processId:guid}/source", (Guid processId, ApplyProcessTextRequest request,
            ProcessCatalogHandler handler, CancellationToken cancellationToken) => MutateAsync(() =>
                handler.ApplyTextAsync(processId, request.ExpectedRevision, request.SourceText,
                    "text", request.Summary, null, cancellationToken)));
        endpoints.MapGet("/api/processes/{processId:guid}/versions", async (Guid processId,
            ProcessCatalogHandler handler, CancellationToken cancellationToken) =>
                Results.Ok(await handler.ListVersionsAsync(processId, cancellationToken)));
        endpoints.MapGet("/api/processes/{processId:guid}/versions/{revision:int}", async Task<IResult> (Guid processId, int revision,
            ProcessCatalogHandler handler, CancellationToken cancellationToken) =>
                await handler.GetVersionAsync(processId, revision, cancellationToken) is { } version ? Results.Ok(version) : Results.NotFound());
        endpoints.MapPost("/api/processes/from-template", (ProcessCatalogHandler handler, CancellationToken cancellationToken) =>
            MutateAsync(async () => await handler.AddTemplateAsync(ProcessTemplateLoader.CreateEditable(), cancellationToken)));
        endpoints.MapPut("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}/behavior", (
            Guid processId, Guid blockId, Guid stageId, SetStageBehaviorRequest request,
            ProcessCatalogHandler handler, CancellationToken cancellationToken) => MutateAsync(() =>
                handler.SetStageBehaviorAsync(processId, blockId, stageId, request.CompletionCriteria,
                    request.Workflow is null ? null : new ProcessStageWorkflow(request.Workflow.Transitions,
                        request.Workflow.Fields, request.Workflow.Actions, request.Workflow.RequiresApproval, request.Workflow.Routing, request.Workflow.Selection), cancellationToken)));
        endpoints.MapGet("/api/processes", async (
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            Results.Ok(await handler.ListAsync(cancellationToken)));


        endpoints.MapGet("/api/processes/{processId:guid}", async (
            Guid processId,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
        {
            var process = await handler.GetAsync(processId, cancellationToken);
            return process is null ? Results.NotFound() : Results.Ok(process);
        });

        endpoints.MapPost("/api/processes", async Task<IResult> (
            CreateProcessRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var process = await handler.CreateAsync(request.Name, request.InitialStageInstructions, cancellationToken);
                return Results.Created($"/api/processes/{process.Id}", process);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        endpoints.MapPut("/api/processes/{processId:guid}", (
            Guid processId,
            RenameProcessRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.RenameAsync(processId, request.Name, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/opencode-profile", (
            Guid processId,
            SetProcessOpenCodeProfileRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.SetOpenCodeProfileAsync(processId, request.Model, request.Prompt, request.Variant, cancellationToken)));

        endpoints.MapPost("/api/processes/{processId:guid}/blocks", (
            Guid processId,
            AddProcessBlockRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.AddBlockAsync(processId, request.InitialStageInstructions, cancellationToken)));

        endpoints.MapDelete("/api/processes/{processId:guid}/blocks/{blockId:guid}", (
            Guid processId,
            Guid blockId,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.RemoveBlockAsync(processId, blockId, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/blocks/order", (
            Guid processId,
            ReorderProcessBlocksRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.ReorderBlocksAsync(processId, request.BlockIds, cancellationToken)));

        endpoints.MapPost("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages", (
            Guid processId,
            Guid blockId,
            ProcessInstructionsRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.AddStageAsync(processId, blockId, request.Title, request.Instructions, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/order", (
            Guid processId,
            Guid blockId,
            ReorderProcessStagesRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.ReorderStagesAsync(processId, blockId, request.StageIds, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}", (
            Guid processId,
            Guid blockId,
            Guid stageId,
            ProcessInstructionsRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.UpdateStageInstructionsAsync(processId, blockId, stageId, request.Title, request.Instructions, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}/opencode-profile", (
            Guid processId,
            Guid blockId,
            Guid stageId,
            SetStageOpenCodeProfileOverrideRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.SetStageOpenCodeProfileOverrideAsync(
                processId,
                blockId,
                stageId,
                request.Model,
                request.Variant,
                cancellationToken)));

        endpoints.MapDelete("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}", (
            Guid processId,
            Guid blockId,
            Guid stageId,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.RemoveStageAsync(processId, blockId, stageId, cancellationToken)));

        endpoints.MapPut("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}/backward-link", (
            Guid processId,
            Guid blockId,
            Guid stageId,
            SetProcessStageBackwardLinkRequest request,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.SetBackwardLinkAsync(
                processId,
                blockId,
                stageId,
                request.TargetStageId,
                request.MaxRepeats,
                cancellationToken)));

        endpoints.MapDelete("/api/processes/{processId:guid}/blocks/{blockId:guid}/stages/{stageId:guid}/backward-link", (
            Guid processId,
            Guid blockId,
            Guid stageId,
            ProcessCatalogHandler handler,
            CancellationToken cancellationToken) =>
            MutateAsync(() => handler.RemoveBackwardLinkAsync(processId, blockId, stageId, cancellationToken)));

        return endpoints;
    }

    private static async Task<IResult> MutateAsync(Func<Task<ProcessDto?>> mutation)
    {
        try
        {
            var process = await mutation();
            return process is null ? Results.NotFound() : Results.Ok(process);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }
    }
}
