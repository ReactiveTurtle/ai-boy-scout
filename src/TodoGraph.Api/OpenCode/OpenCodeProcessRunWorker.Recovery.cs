using System.Text.Json;
using Microsoft.Extensions.Logging;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace TodoGraph.Api.OpenCode;

public sealed partial class OpenCodeProcessRunWorker
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> nextLateResultCheck = new();
    private bool IsLateResultCheckDue(Guid taskId) => !nextLateResultCheck.TryGetValue(taskId, out var next) || DateTimeOffset.UtcNow >= next;

    private async Task<ProcessRun?> CollectLateResultAsync(IProcessWorkContext task, string projectDirectory, ProcessRun run,
        IProcessRunRepository runs, CancellationToken cancellationToken)
    {
        nextLateResultCheck[task.Id] = DateTimeOffset.UtcNow.AddSeconds(5);
        var execution = run.CurrentStageExecution!;
        var sessionId = execution.OpenCodeChat!.SessionId;
        var resumeSequence = run.CurrentStageResumeLogSequence;
        ProcessStageResult? result = null;
        Exception? invalidResult = null;
        var isWaiting = false;
        var resultOnly = false;
        string? connectionFailure = null;
        try
        {
            try
            {
                result = await openCode.TryReadCompletedStageResultAsync(sessionId,
                    run.DirectoryForExecution(execution.Id, projectDirectory), execution.Id, resumeSequence, cancellationToken);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException) { invalidResult = exception; }
            if (result is null)
            {
                isWaiting = await openCode.IsSessionWaitingAsync(sessionId,
                    run.DirectoryForExecution(execution.Id, projectDirectory), cancellationToken);
                // A completed work response already rejected by the domain must be corrected,
                // not repeatedly revived as "work completed" and applied unchanged.
                if (!isWaiting && invalidResult is null &&
                    run.Error?.StartsWith(ProcessRun.OpenCodeStageInvalidResultError, StringComparison.Ordinal) != true)
                {
                    try
                    {
                        isWaiting = await openCode.IsStageWorkCompletedAsync(sessionId,
                            run.DirectoryForExecution(execution.Id, projectDirectory), execution.Id, resumeSequence, cancellationToken);
                    }
                    catch (Exception exception) when (exception is JsonException or InvalidOperationException) { invalidResult = exception; }
                }
                if (!isWaiting && run.CanAutomaticallyContinueIdleStage)
                    resultOnly = invalidResult is not null and not OpenCodeStagePromptIncompleteException ||
                        run.Error?.StartsWith(ProcessRun.OpenCodeStageInvalidResultError, StringComparison.Ordinal) == true ||
                        run.TaskLog.LastOrDefault(entry => entry.Sequence == resumeSequence)?.Kind is
                        ProcessRunLogEntryKind.StageResultRequested or ProcessRunLogEntryKind.UserPromptReformulationRequested ||
                        await openCode.HasStageResultRequestAsync(sessionId, run.DirectoryForExecution(execution.Id, projectDirectory),
                            execution.Id, resumeSequence, cancellationToken);
                if (isWaiting) invalidResult = null; // A human/active session must never be treated as an idle failed answer.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            logger.LogDebug(exception, "Late Stage result is temporarily unavailable for execution {ExecutionId}.", execution.Id);
            connectionFailure = ProcessRun.OpenCodeStageConnectionUnavailableError;
        }
        // Re-read after HTTP: stop/retry/switch or a newer authorized continuation must invalidate the old response.
        var current = await runs.GetForProjectTaskAsync(task.Id, cancellationToken);
        if (current is null || current.Id != run.Id || current.CurrentStageResumeLogSequence != resumeSequence ||
            current.CurrentStageExecutionId != execution.Id || current.CurrentStageExecution?.OpenCodeChat?.SessionId != sessionId ||
            !current.CanCollectLateStageResult) return null;
        task.RestoreProcessRun(current);
        if (result is null && !isWaiting && connectionFailure is null && current.CanAutomaticallyContinueIdleStage)
        {
            if (invalidResult is not null)
            {
                current.ResumeRecoverableStageWait(execution.Id, sessionId);
                current.BlockCurrentStage(BlockReason(invalidResult));
            }
            current.AutomaticallyContinueIdleStage(resultOnly);
            await runs.SaveAsync(task.Id, current, cancellationToken);
            nextLateResultCheck.TryRemove(task.Id, out _);
            logger.LogInformation("Automatically continuing confirmed idle execution {ExecutionId} in its original chat; resultOnly={ResultOnly}.", execution.Id, resultOnly);
            return current;
        }
        var automaticRecoverySent = !current.CanAutomaticallyContinueIdleStage;
        if (!current.ResumeRecoverableStageWait(execution.Id, sessionId)) return null;
        if (result is null && invalidResult is null && !isWaiting)
        {
            // Refresh the diagnosis as connectivity changes, retaining bounded original-chat polling.
            var error = connectionFailure ?? (automaticRecoverySent ? ProcessRun.OpenCodeStageAutoContinuationIdleError : ProcessRun.OpenCodeStageIdleWithoutResultError);
            if (run.Error != error) await BlockRunAsync(task.Id, current, runs, error, cancellationToken);
            return null;
        }
        if (invalidResult is not null)
        {
            var error = BlockReason(invalidResult);
            if (run.Error != error) await BlockRunAsync(task.Id, current, runs, error, cancellationToken);
            return null; // Retain the polling throttle after the automatic attempt is exhausted.
        }
        if (isWaiting)
        {
            nextLateResultCheck.TryRemove(task.Id, out _);
            await runs.SaveAsync(task.Id, current, cancellationToken);
            logger.LogInformation("Resumed waiting for active execution {ExecutionId} in its original chat, without resending the Stage prompt.", execution.Id);
            return current;
        }
        if (await ApplyStageResultAsync(projectDirectory, task, current, runs, execution.Id, result!, cancellationToken))
        {
            nextLateResultCheck.TryRemove(task.Id, out _);
            logger.LogInformation("Collected completed result for interrupted execution {ExecutionId} in its original chat, without rerunning the Stage.", execution.Id);
        }
        else if (current.CanAutomaticallyContinueIdleStage &&
            !await openCode.IsSessionWaitingAsync(sessionId, run.DirectoryForExecution(execution.Id, projectDirectory), cancellationToken))
        {
            // A ready result can fail domain validation. Correct its formatting once, without rerunning work.
            var latest = await runs.GetForProjectTaskAsync(task.Id, cancellationToken);
            if (latest?.Id == run.Id && latest.CurrentStageExecutionId == execution.Id &&
                latest.CurrentStageExecution?.OpenCodeChat?.SessionId == sessionId && latest.CurrentStageResumeLogSequence == resumeSequence &&
                latest.Error == current.Error && latest.CanAutomaticallyContinueIdleStage)
            {
                latest.AutomaticallyContinueIdleStage(true);
                await runs.SaveAsync(task.Id, latest, cancellationToken);
                nextLateResultCheck.TryRemove(task.Id, out _);
                return latest;
            }
        }
        return current;
    }

    private async Task<ProcessRun?> FinalizeAfterInstructionsAsync(string projectDirectory, IProcessWorkContext task, ProcessRun run,
        IProcessRunRepository runs, CancellationToken token)
    {
        var executionId = run.CurrentStageExecutionId!.Value;
        try
        {
            var original = await runs.GetForProjectTaskAsync(task.Id, token);
            if (original?.Id != run.Id || original.CurrentStageExecutionId != executionId || !original.AfterInstructionsCompleted ||
                original.Status != ProcessRunStatus.Running) return null;
            var candidate = await runs.GetForProjectTaskAsync(task.Id, token);
            if (candidate?.Id != run.Id || candidate.CurrentStageExecutionId != executionId || !candidate.AfterInstructionsCompleted ||
                candidate.Status != ProcessRunStatus.Running) return null;
            if (!candidate.FinalizeAfterInstructions()) // Fresh exact approval/current editions/review before any external effect.
            {
                await runs.SaveAsync(task.Id, candidate, token);
                return null; // Host asks for fresh approval without replaying completed agent work.
            }
            await using var scope = scopeFactory.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<TodoGraph.Api.StageAutomation.StageAutomationRunner>() is { } automation)
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraph.Infrastructure.Persistence.TodoGraphDbContext>();
                var projectId = await TodoGraph.Infrastructure.Persistence.WorkContextQueries.ProjectIdAsync(db, task.Id, token);
                if (!await automation.EnsureAsync(projectId, task.Id, original, "After", token)) return null;
            }
            await runs.SaveAsync(task.Id, candidate, token);
            await UpdateStageSessionTitlesAsync(projectDirectory, task, candidate, token);
            return candidate;
        }
        catch (TodoGraph.Domain.RuleReviews.RuleReviewPendingException exception)
        {
            logger.LogInformation("Rule review holds saved After execution {ExecutionId}: {Reason}", executionId, exception.Message);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            var current = await runs.GetForProjectTaskAsync(task.Id, token);
            if (current?.Id == run.Id && current.CurrentStageExecutionId == executionId && current.Status == ProcessRunStatus.Running)
                await BlockRunAsync(task.Id, current, runs, "Переход после сохранённых инструкций удержан: " + exception.Message, token);
            return null;
        }
    }

    private async Task<bool> ApplyStageResultAsync(string projectDirectory, IProcessWorkContext task, ProcessRun run,
        IProcessRunRepository runs, Guid executionId, ProcessStageResult result, CancellationToken cancellationToken)
    {
        try
        {
            // Keep the original execution for host hooks. The candidate is validated by Domain first,
            // but no transition is saved until all after scripts have durable successful receipts.
            var original = await runs.GetForProjectTaskAsync(task.Id, cancellationToken);
            result = result.WithoutUnchangedWorkingDirectory(run.DirectoryForExecution(executionId, projectDirectory));
            if (result.WorkingDirectory is { } directory && (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)))
                throw new ArgumentException("The Stage returned a working directory that does not exist or is not absolute.");
            task.CompleteCurrentProcessStage(result);
            if (original is not null && original.Id == run.Id && original.CurrentStageExecutionId == executionId &&
                (run.CurrentStageExecutionId != executionId || run.Status == ProcessRunStatus.Completed))
            {
                await using var automationScope = scopeFactory.CreateAsyncScope();
                var services = automationScope.ServiceProvider;
                if (services.GetService<TodoGraph.Api.StageAutomation.StageAutomationRunner>() is { } automation)
                {
                    // Late-result recovery can hold Running only in memory. Persist that existing,
                    // guarded resumption before an external effect; a manual Stop never qualifies.
                    if (original.Status != ProcessRunStatus.Running)
                    {
                        if (!original.CanCollectLateStageResult || original.CurrentStageExecution?.OpenCodeChat is not { } chat ||
                            !original.ResumeRecoverableStageWait(executionId, chat.SessionId)) return false;
                        await runs.SaveAsync(task.Id, original, cancellationToken);
                    }
                    var db = services.GetRequiredService<TodoGraph.Infrastructure.Persistence.TodoGraphDbContext>();
                    var projectId = await TodoGraph.Infrastructure.Persistence.WorkContextQueries.ProjectIdAsync(db, task.Id, cancellationToken);
                    if (!await automation.EnsureAsync(projectId, task.Id, original, "After", cancellationToken)) return false;
                }
            }
        }
        catch (TodoGraph.Domain.RuleReviews.RuleReviewPendingException exception)
        {
            logger.LogInformation("Rule review holds execution {ExecutionId}: {Reason}", executionId, exception.Message);
            return false; // Expected gate wait, not malformed model JSON or an implicit retry of work.
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            logger.LogError(exception, "OpenCode returned an invalid Stage result for ProcessRun {ProcessRunId}, execution {ExecutionId}: {FailureType}",
                run.Id, executionId, exception.GetType().Name);
            await BlockRunAsync(task.Id, run, runs, $"{ProcessRun.OpenCodeStageInvalidResultError} {exception.Message}", cancellationToken);
            return false;
        }
        await runs.SaveAsync(task.Id, run, cancellationToken);
        await UpdateStageSessionTitlesAsync(projectDirectory, task, run, cancellationToken);
        return true;
    }
}
