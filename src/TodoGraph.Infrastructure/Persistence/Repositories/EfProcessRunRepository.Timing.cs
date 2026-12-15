using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed partial class EfProcessRunRepository
{
    public async Task StartStageProcessingAsync(Guid projectTaskId, Guid executionId, CancellationToken cancellationToken)
    {
        await UpdateTimingAsync(projectTaskId, executionId, null, true, null, cancellationToken);
    }

    public async Task SetOpenCodeWaitingAsync(Guid projectTaskId, string sessionId, bool waiting, CancellationToken cancellationToken)
    {
        var executionId = await context.ProcessRunStageExecutions.AsNoTracking()
            .Where(item => item.OpenCodeSessionId == sessionId && context.ProcessRuns.Any(run =>
                run.Id == item.ProcessRunId && (run.ProjectTaskId == projectTaskId || run.WorkspaceId == projectTaskId) && run.CurrentStageExecutionId == item.Id &&
                run.Status != ProcessRunStatus.Superseded))
            .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken);
        if (executionId is { } id)
            await UpdateTimingAsync(projectTaskId, id, sessionId, false, waiting, cancellationToken);
    }

    private async Task ReconcileTimingAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await context.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == runId, cancellationToken);
        var ids = await context.ProcessRunStageExecutions.AsNoTracking()
            .Where(item => item.ProcessRunId == runId && item.StartedAt != null &&
                (item.TimingState != ProcessStageTimingState.Finished || item.Id == run.CurrentStageExecutionId))
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        foreach (var id in ids)
            await UpdateTimingAsync(run.WorkOwnerId, id, null, false, null, cancellationToken);
    }

    private async Task UpdateTimingAsync(Guid projectTaskId, Guid executionId, string? sessionId, bool startProcessing,
        bool? openCodeWaiting, CancellationToken cancellationToken)
    {
        while (true)
        {
            var snapshot = await (from execution in context.ProcessRunStageExecutions.AsNoTracking()
                                  join run in context.ProcessRuns.AsNoTracking() on execution.ProcessRunId equals run.Id
                                  where execution.Id == executionId && (run.ProjectTaskId == projectTaskId || run.WorkspaceId == projectTaskId)
                                  select new { Execution = execution, run.Status, run.CurrentStageExecutionId })
                .SingleOrDefaultAsync(cancellationToken);
            if (snapshot is null) return;
            var row = snapshot.Execution;
            var current = snapshot.CurrentStageExecutionId == executionId;
            var running = current && snapshot.Status == ProcessRunStatus.Running;
            var finished = !current || snapshot.Status is ProcessRunStatus.Completed or ProcessRunStatus.Stopped or ProcessRunStatus.Superseded;
            if (row.StartedAt is not null && row.TimingState == ProcessStageTimingState.Finished && finished) return;
            if (sessionId is not null && row.OpenCodeSessionId != sessionId) return;
            var processing = running && (startProcessing || row.ProcessingRequested);
            var waiting = current && (openCodeWaiting ?? row.OpenCodeWaiting);
            // Old unmeasured executions stay unknown until the worker actually picks them up.
            if (row.StartedAt is null && !(startProcessing && running))
            {
                if (row.OpenCodeWaiting == waiting) return;
            }
            var state = finished ? ProcessStageTimingState.Finished
                : current && (snapshot.Status == ProcessRunStatus.WaitingForUser || (running && waiting)) ? ProcessStageTimingState.Waiting
                : processing ? ProcessStageTimingState.Processing : ProcessStageTimingState.Paused;
            var now = DateTimeOffset.UtcNow;
            if (row.TimingUpdatedAt is { } previous && now < previous) now = previous;
            var startedAt = row.StartedAt ?? (startProcessing && running ? now : (DateTimeOffset?)null);
            if (startedAt == row.StartedAt && state == row.TimingState && processing == row.ProcessingRequested && waiting == row.OpenCodeWaiting)
                return;
            var elapsed = row.TimingUpdatedAt is { } updated ? Math.Max(0, (long)(now - updated).TotalMilliseconds) : 0;
            var processingMs = row.ProcessingMilliseconds + (row.TimingState == ProcessStageTimingState.Processing ? elapsed : 0);
            var waitingMs = row.WaitingMilliseconds + (row.TimingState == ProcessStageTimingState.Waiting ? elapsed : 0);
            var changed = await context.ProcessRunStageExecutions
                .Where(item => item.Id == executionId && item.TimingVersion == row.TimingVersion &&
                    context.ProcessRuns.Any(run => run.Id == item.ProcessRunId && run.Status == snapshot.Status &&
                        run.CurrentStageExecutionId == snapshot.CurrentStageExecutionId))
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.StartedAt, startedAt)
                    .SetProperty(item => item.TimingUpdatedAt, startedAt == null ? null : (DateTimeOffset?)now)
                    .SetProperty(item => item.ProcessingMilliseconds, processingMs)
                    .SetProperty(item => item.WaitingMilliseconds, waitingMs)
                    .SetProperty(item => item.TimingState, state)
                    .SetProperty(item => item.ProcessingRequested, processing)
                    .SetProperty(item => item.OpenCodeWaiting, waiting)
                    .SetProperty(item => item.TimingVersion, row.TimingVersion + 1), cancellationToken);
            if (changed == 1)
            {
                if (row.StartedAt != startedAt || row.TimingState != state || row.OpenCodeWaiting != waiting)
                    await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET UpdatedAt = {now} WHERE Id = {projectTaskId}", cancellationToken);
                return;
            }
        }
    }
}
