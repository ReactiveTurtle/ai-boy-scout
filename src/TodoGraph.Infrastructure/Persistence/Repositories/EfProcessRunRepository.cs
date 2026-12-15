using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed partial class EfProcessRunRepository(TodoGraphDbContext context) : IProcessRunRepository
{
    public async Task<IReadOnlyList<ProcessInboxEntry>> ListInboxEntriesAsync(CancellationToken cancellationToken) =>
        (await context.Database.SqlQueryRaw<ProcessInboxEntry>("""
            WITH owners AS (
                SELECT Id, ProjectId, Title, TaskNumber, IsArchived, WorktreePath FROM project_tasks
                UNION ALL SELECT Id, ProjectId, Title, TaskNumber, IsArchived, WorktreePath FROM repository_workspaces
            )
            SELECT run.Id AS ProcessRunId, run.WorkspaceId,
                   execution.Id AS StageExecutionId,
                   COALESCE((SELECT MAX(entry.Sequence) FROM process_run_log_entries AS entry
                             WHERE entry.ProcessRunId = run.Id), 0) AS LogSequence,
                   project.Id AS ProjectId,
                   task.Id AS ProjectTaskId,
                   task.Title AS TaskTitle,
                   task.TaskNumber AS TaskNumber,
                   run.ProcessName,
                    CASE WHEN run.WorkspaceId IS NULL THEN project.FullPath ELSE task.WorktreePath END AS ProjectDirectory,
                   execution.OpenCodeSessionId AS SessionId,
                   run.Status,
                   run.CurrentUserPrompt AS UserPrompt,
                   run.Error
            FROM process_runs AS run
            INNER JOIN owners AS task ON task.Id = COALESCE(run.WorkspaceId, run.ProjectTaskId)
            INNER JOIN projects AS project ON project.Id = task.ProjectId
            LEFT JOIN process_run_stage_executions AS execution ON execution.Id = COALESCE(run.CurrentStageExecutionId,
                (SELECT previous.Id FROM process_run_stage_executions AS previous
                 WHERE previous.ProcessRunId = run.Id ORDER BY previous.Sequence DESC LIMIT 1))
            WHERE run.Status NOT IN ('Running', 'Superseded') AND task.IsArchived = 0
            """)
            .ToArrayAsync(cancellationToken))
            .Select(entry => entry with { ProjectDirectory = Path.GetFullPath(entry.ProjectDirectory) })
            .ToArray();

    public async Task<IReadOnlyList<OpenCodeSessionTaskLink>> ListCurrentStageSessionTaskLinksAsync(CancellationToken cancellationToken) =>
        await context.Database.SqlQueryRaw<OpenCodeSessionTaskLink>("""
            WITH owners AS (
                SELECT Id, ProjectId, Title, TaskNumber FROM project_tasks
                UNION ALL SELECT Id, ProjectId, Title, TaskNumber FROM repository_workspaces
            )
            SELECT execution.OpenCodeSessionId AS SessionId, run.WorkspaceId,
                   run.Id AS ProcessRunId,
                   project.Id AS ProjectId,
                   task.Id AS ProjectTaskId,
                   task.Title AS TaskTitle,
                   task.TaskNumber AS TaskNumber
            FROM process_runs AS run
            INNER JOIN process_run_stage_executions AS execution
                ON execution.Id = run.CurrentStageExecutionId
            INNER JOIN owners AS task ON task.Id = COALESCE(run.WorkspaceId, run.ProjectTaskId)
            INNER JOIN projects AS project ON project.Id = task.ProjectId
            WHERE execution.OpenCodeSessionId IS NOT NULL AND run.Status NOT IN ('Stopping', 'Stopped', 'Superseded')
            """)
            .ToArrayAsync(cancellationToken);

    public async Task<bool> ResumeBlockedStageForOpenCodeWaitAsync(
        Guid projectTaskId,
        string sessionId,
        CancellationToken cancellationToken)
    {
        var run = await GetForProjectTaskAsync(projectTaskId, cancellationToken);
        if (run is null || !run.ResumeBlockedStageForOpenCodeWait(sessionId)) return false;
        await SaveAsync(projectTaskId, run, cancellationToken);
        return true;
    }

    public async Task<ProcessRun?> GetForProjectTaskAsync(Guid projectTaskId, CancellationToken cancellationToken)
    {
        var run = await context.ProcessRuns.AsNoTracking()
            .SingleOrDefaultAsync(item => (item.ProjectTaskId == projectTaskId || item.WorkspaceId == projectTaskId) && item.Status != ProcessRunStatus.Superseded, cancellationToken);
        if (run is null) return null;

        return await ReadAsync(run, cancellationToken);
    }

    public async Task<IReadOnlyList<ProcessRun>> ListSupersededAsync(Guid projectTaskId, CancellationToken cancellationToken)
    {
        var rows = await context.ProcessRuns.AsNoTracking()
            .Where(item => (item.ProjectTaskId == projectTaskId || item.WorkspaceId == projectTaskId) && item.Status == ProcessRunStatus.Superseded)
            .OrderBy(item => item.Id).ToArrayAsync(cancellationToken);
        var history = new List<ProcessRun>();
        foreach (var row in rows) history.Add(await ReadAsync(row, cancellationToken));
        return history;
    }

    public async Task ReplaceAsync(Guid projectTaskId, Guid expectedRunId, ProcessRun replacement, CancellationToken cancellationToken)
    {
        await using var transaction = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        if (await context.ToolWorkRuns.AnyAsync(item => item.RunId == expectedRunId, cancellationToken))
            throw new InvalidOperationException("Перенос определения tool-driven запуска пока не поддержан. Существующий запуск и его режим не будут молча заменены legacy-протоколом.");
        var previousProcessId = await context.ProcessRuns.AsNoTracking().Where(item => item.Id == expectedRunId)
            .Select(item => item.ProcessId).SingleAsync(cancellationToken);
        var changed = await context.ProcessRuns
            .Where(item => (item.ProjectTaskId == projectTaskId || item.WorkspaceId == projectTaskId) && item.Id == expectedRunId &&
                (item.Status == ProcessRunStatus.Stopped || item.Status == ProcessRunStatus.Completed))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, ProcessRunStatus.Superseded), cancellationToken);
        if (changed != 1)
            throw new InvalidOperationException("The current ProcessRun changed or has not finished stopping. Reload the task.");
        // The stopper may have tracked the old row in this request. Do not write its stale status back.
        foreach (var entry in context.ChangeTracker.Entries<ProcessRunRecord>().Where(entry => entry.Entity.Id == expectedRunId).ToArray())
            entry.State = EntityState.Detached;
        await SaveAsync(projectTaskId, replacement, cancellationToken);
        await context.ProcessRunHistory.Where(item => item.ProcessRunId == replacement.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.PreviousRunId, expectedRunId)
                .SetProperty(item => item.Kind, previousProcessId == replacement.Snapshot.ProcessId ? "ProcessUpdated" : "ProcessSwitched"), cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<ProcessRun> ReadAsync(ProcessRunRecord run, CancellationToken cancellationToken)
    {
        var blockRows = await context.ProcessRunBlocks.AsNoTracking()
            .Where(block => block.ProcessRunId == run.Id)
            .OrderBy(block => block.Position)
            .ToArrayAsync(cancellationToken);
        var stageRows = await context.ProcessRunStages.AsNoTracking()
            .Where(stage => stage.ProcessRunId == run.Id)
            .OrderBy(stage => stage.Position)
            .ToArrayAsync(cancellationToken);
        var stageHashes = stageRows.Select(stage => stage.StageHash).Distinct(StringComparer.Ordinal).ToArray();
        var stageSnapshotRows = await context.ProcessStageSnapshots.AsNoTracking()
            .Where(snapshot => stageHashes.Contains(snapshot.Hash))
            .ToArrayAsync(cancellationToken);
        if (stageSnapshotRows.Length != stageHashes.Length)
            throw new InvalidOperationException("A ProcessRun references a missing stage snapshot.");

        var stageSnapshots = stageSnapshotRows
            .OrderBy(snapshot => snapshot.Hash, StringComparer.Ordinal)
            .Select(snapshot => ProcessStageSnapshot.Rehydrate(
                snapshot.Hash,
                snapshot.Model,
                snapshot.BasePrompt,
                snapshot.Instructions,
                snapshot.BackwardTargetStageId is { } targetStageId && snapshot.BackwardMaxRepeats is { } repeats
                    ? new ProcessStageBackwardLink(targetStageId, repeats)
                    : null,
                snapshot.Role,
                snapshot.Variant,
                snapshot.Title,
                snapshot.CompletionCriteria,
                ProcessStageWorkflow.FromJson(snapshot.WorkflowJson), ProcessStageRules.FromJson(snapshot.RulesJson), snapshot.BeforeInstructions, snapshot.AfterInstructions))
            .ToArray();
        var blockSnapshots = blockRows.Select(block => ProcessBlockSnapshot.Rehydrate(
            block.BlockId,
            block.Position,
            stageRows
                .Where(stage => stage.BlockId == block.BlockId)
                .OrderBy(stage => stage.Position)
                .Select(stage => new ProcessStageSnapshotReference(stage.StageId, stage.StageHash, stage.Position))
                .ToArray())).ToArray();
        var processSnapshot = ProcessSnapshot.Rehydrate(run.ProcessId, run.ProcessName, blockSnapshots, stageSnapshots, run.DefinitionRevision, run.StartStageId);
        var repeatCounts = await context.ProcessRunLinkCounters.AsNoTracking()
            .Where(counter => counter.ProcessRunId == run.Id)
            .ToDictionaryAsync(counter => counter.SourceStageId, counter => counter.RepeatCount, cancellationToken);
        var executionRows = await context.ProcessRunStageExecutions.AsNoTracking()
            .Where(execution => execution.ProcessRunId == run.Id)
            .OrderBy(execution => execution.Sequence)
            .ToArrayAsync(cancellationToken);
        var stageExecutions = executionRows
            .Select(execution => new ProcessRunStageExecution(
                execution.Id,
                execution.BlockId,
                execution.StageId,
                execution.Sequence,
                execution.ExecutionNumber,
                execution.OpenCodeSessionId is not null || execution.OpenCodeChatUrl is not null
                    ? OpenCodeChatReference.Create(execution.OpenCodeSessionId!, execution.OpenCodeChatUrl!)
                    : null)
                { Timing = execution.StartedAt is { } startedAt && execution.TimingUpdatedAt is { } updatedAt
                    ? new ProcessStageTiming(startedAt, updatedAt, execution.ProcessingMilliseconds,
                        execution.WaitingMilliseconds, execution.TimingState) : null })
            .ToArray();
        var logRows = await context.ProcessRunLogEntries.AsNoTracking()
            .Where(entry => entry.ProcessRunId == run.Id)
            .OrderBy(entry => entry.Sequence)
            .ToArrayAsync(cancellationToken);
        var taskLog = logRows.Select(entry =>
        {
            if (!Enum.IsDefined(entry.Kind))
                throw new InvalidOperationException("A ProcessRun task log has an unknown entry kind.");
            return new ProcessRunLogEntry(
                entry.Sequence,
                entry.StageExecutionId,
                entry.StageId,
                entry.ExecutionNumber,
                entry.Kind,
                entry.Text);
        }).ToArray();
        if (run.DefinitionRevision is null && !taskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.StageModelChanged))
        {
            var revision = await ResolveLegacyDefinitionRevisionAsync(processSnapshot, cancellationToken);
            processSnapshot = ProcessSnapshot.Rehydrate(run.ProcessId, run.ProcessName, blockSnapshots, stageSnapshots, revision, run.StartStageId);
        }
        var artifactRows = await context.ProcessArtifacts.AsNoTracking()
            .Where(artifact => artifact.ProcessRunId == run.Id)
            .ToArrayAsync(cancellationToken);
        var artifacts = artifactRows
            .OrderBy(artifact => artifact.Kind)
            .ThenBy(artifact => artifact.CreatedAt)
            .Select(artifact => ProcessArtifact.Rehydrate(
            artifact.Id,
            artifact.Kind,
            artifact.Name,
            artifact.ContentType,
            artifact.Content,
            artifact.SourceSystem,
            artifact.SourceId,
            artifact.SourceGroupId,
            artifact.AuthorUserId,
            artifact.StageExecutionId,
            artifact.SourceArtifactId,
            artifact.Status,
            artifact.CreatedAt,
            artifact.CompletedAt,
            artifact.DocumentType,
            ReviewArtifactDetails.FromJson(artifact.ReviewDetailsJson), artifact.Role)).ToArray();

        var restored = ProcessRun.Rehydrate(
            run.Id,
            processSnapshot,
            run.Status,
            run.CurrentBlockId,
            run.CurrentStageId,
            run.CurrentUserPrompt,
            run.PendingUserResponse,
            run.Error,
            repeatCounts,
            taskLog,
            stageExecutions,
            run.CurrentStageExecutionId,
            run.CurrentGitLabDiscussionId,
            run.CurrentGitLabDiscussionThroughSequence,
            artifacts,
            run.CurrentArtifactId,
            run.PendingInteractionId,
            run.LastUserActionJson is null ? null : JsonSerializer.Deserialize<SubmittedStageAction>(run.LastUserActionJson));
        if (run.WorkspaceId is { } workspaceId)
            restored.BindWorkspaceDirectory((await context.RepositoryWorkspaces.AsNoTracking().SingleAsync(x => x.Id == workspaceId, cancellationToken)).WorktreePath!);
        await TodoGraph.Infrastructure.RuleReviews.RuleReviewRuntime.AttachConstraintAsync(context, run.WorkOwnerId, restored, cancellationToken);
        await TodoGraph.Infrastructure.RuleReviews.RunProjectStageRuleSnapshots.RestoreAsync(context, run.WorkOwnerId, restored, run.ProjectStageRulesSha256, cancellationToken);
        return restored;
    }

    public Task SaveAsync(Guid projectTaskId, ProcessRun processRun, CancellationToken cancellationToken) =>
        SaveCoreAsync(projectTaskId, processRun, null, cancellationToken);

    public Task SaveResumedAsync(Guid projectTaskId, ProcessRun processRun, int expectedStopLogSequence, CancellationToken cancellationToken) =>
        SaveCoreAsync(projectTaskId, processRun, expectedStopLogSequence, cancellationToken);

    private async Task SaveCoreAsync(Guid projectTaskId, ProcessRun processRun, int? expectedStopLogSequence, CancellationToken cancellationToken)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        var run = await context.ProcessRuns
            .SingleOrDefaultAsync(item => (item.ProjectTaskId == projectTaskId || item.WorkspaceId == projectTaskId) && item.Status != ProcessRunStatus.Superseded, cancellationToken);
        var isNew = run is null;
        await TodoGraph.Infrastructure.RuleReviews.RuleReviewRuntime.DemandSaveAsync(context, projectTaskId, run, processRun, cancellationToken);
        TodoGraph.Domain.RuleReviews.RuleCollectionInput? capturedRuleInput = null;
        if (run is null)
        {
            capturedRuleInput = await TodoGraph.Infrastructure.RuleReviews.RunProjectStageRuleSnapshots.CaptureAsync(context, projectTaskId, processRun, cancellationToken);
            var workspace = await context.RepositoryWorkspaces.AnyAsync(x => x.Id == projectTaskId, cancellationToken);
            run = new ProcessRunRecord { Id = processRun.Id, ProjectTaskId = workspace ? null : projectTaskId, WorkspaceId = workspace ? projectTaskId : null,
                ProjectStageRulesSha256 = TodoGraph.Infrastructure.RuleReviews.RuleReviewInputs.Hash(TodoGraph.Infrastructure.RuleReviews.RuleReviewJson.Write(processRun.ProjectStageRules)) };
            context.ProcessRuns.Add(run);
        }
        else if (run.Id != processRun.Id)
        {
            throw new ProcessRunStoppedException();
        }
        if (!isNew) await TodoGraph.Infrastructure.RuleReviews.RunProjectStageRuleSnapshots.DemandUnchangedAsync(context, projectTaskId, processRun, run.ProjectStageRulesSha256, cancellationToken);

        if (expectedStopLogSequence is { } stopSequence)
        {
            var savedSequence = await context.ProcessRunLogEntries.Where(entry => entry.ProcessRunId == processRun.Id)
                .MaxAsync(entry => (int?)entry.Sequence, cancellationToken) ?? 0;
            var manualResume = run.Status == ProcessRunStatus.Stopped && processRun.IsWaitingForRoute &&
                run.CurrentStageExecutionId == processRun.CurrentStageExecutionId &&
                processRun.TaskLog.LastOrDefault() is { Kind: ProcessRunLogEntryKind.ManualRouteRequested } routeWait && routeWait.Sequence == stopSequence + 2 &&
                processRun.TaskLog.Any(entry => entry.Sequence == stopSequence + 1 && entry.Kind == ProcessRunLogEntryKind.ProcessResumed);
            if (isNew || run.Status != ProcessRunStatus.Stopped || savedSequence != stopSequence ||
                !manualResume && (processRun.Status is not (ProcessRunStatus.Running or ProcessRunStatus.WaitingForGitLabReview) ||
                processRun.TaskLog.LastOrDefault() is not { Kind: ProcessRunLogEntryKind.ProcessResumed } resume || resume.Sequence != stopSequence + 1))
                throw new InvalidOperationException("Состояние процесса изменилось. Обновите задачу перед возобновлением.");
        }

        // A writer loaded before a user resume cannot erase its durable turn, even when the status is Running again.
        var savedResumeSequence = await context.ProcessRunLogEntries.Where(entry => entry.ProcessRunId == processRun.Id &&
            entry.Kind == ProcessRunLogEntryKind.ProcessResumed).MaxAsync(entry => (int?)entry.Sequence, cancellationToken);
        if (savedResumeSequence is { } resumeSequence && !processRun.TaskLog.Any(entry =>
                entry.Sequence == resumeSequence && entry.Kind == ProcessRunLogEntryKind.ProcessResumed))
            throw new ProcessRunStoppedException();


        var routeReceipt = await context.ProcessRunLogEntries.AsNoTracking().Where(entry => entry.ProcessRunId == processRun.Id &&
                (entry.Kind == ProcessRunLogEntryKind.ManualRouteRequested || entry.Kind == ProcessRunLogEntryKind.ManualRouteAuthorized || entry.Kind == ProcessRunLogEntryKind.ManualRouteSelected))
            .OrderByDescending(entry => entry.Sequence).FirstOrDefaultAsync(cancellationToken);
        if (routeReceipt is not null && !processRun.TaskLog.Any(entry => entry.Sequence == routeReceipt.Sequence && entry.Kind == routeReceipt.Kind && entry.Text == routeReceipt.Text))
            throw new ProcessRunStoppedException(); // A stale worker/approval cannot overwrite a completed result or its addressed choice.

        var supplement = await context.ProcessRunLogEntries.AsNoTracking().Where(entry => entry.ProcessRunId == processRun.Id &&
            (entry.Kind == ProcessRunLogEntryKind.TaskSupplementApplied || entry.Kind == ProcessRunLogEntryKind.TaskSupplementRecorded))
            .OrderByDescending(entry => entry.Sequence).FirstOrDefaultAsync(cancellationToken);
        if (supplement is not null && !processRun.TaskLog.Any(entry => entry.Sequence == supplement.Sequence && entry.Kind == supplement.Kind && entry.Text == supplement.Text))
            throw new ProcessRunStoppedException(); // A stale result cannot cross a task supplement turn.
        var heldSupplements = await context.TaskSupplements.AsNoTracking().Where(item => item.TaskId == projectTaskId && item.TargetRunId == processRun.Id && item.BlocksExecution)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        if (processRun.Status is not (ProcessRunStatus.Stopping or ProcessRunStatus.Stopped) && heldSupplements.Any(id =>
            !processRun.TaskLog.Any(entry => entry.Text.StartsWith($"Дополнение задачи #{id}\n", StringComparison.Ordinal) &&
                entry.Kind is ProcessRunLogEntryKind.TaskSupplementApplied or ProcessRunLogEntryKind.TaskSupplementRecorded)))
            throw new ProcessRunStoppedException();

        if ((run.Status == ProcessRunStatus.Stopped && processRun.Status != ProcessRunStatus.Stopped && expectedStopLogSequence is null) ||
            (run.Status == ProcessRunStatus.Stopping && processRun.Status is not (ProcessRunStatus.Stopping or ProcessRunStatus.Stopped)))
            throw new ProcessRunStoppedException();

        // Completed executions cannot acquire chats again after cleanup, including from a stale document save.
        var preserveStoredChats = !isNew && run.Status == ProcessRunStatus.Completed;
        if (!isNew && run.Status == ProcessRunStatus.Running && run.CurrentStageExecutionId is { } previousExecution &&
            (processRun.CurrentStageExecutionId != previousExecution || processRun.Status == ProcessRunStatus.Completed))
        {
            var through = await context.ProcessRunLogEntries.Where(item => item.ProcessRunId == run.Id).MaxAsync(item => (int?)item.Sequence, cancellationToken) ?? 0;
            var changes = processRun.TaskLog.Where(item => item.Sequence > through).ToArray();
            if (changes.Any(item => item.Kind is ProcessRunLogEntryKind.StageConclusion or ProcessRunLogEntryKind.StageAssessment or ProcessRunLogEntryKind.StageAfterCompleted) &&
                !changes.Any(item => item.Kind is ProcessRunLogEntryKind.TaskSupplementApplied or ProcessRunLogEntryKind.ProcessRefreshed or ProcessRunLogEntryKind.ProcessStopped))
            {
                var execution = processRun.StageExecutions.Single(item => item.Id == previousExecution);
                var reference = processRun.Snapshot.Blocks.SelectMany(item => item.Stages).Single(item => item.StageId == execution.StageId);
                context.DevelopmentStageEvents.Add(new() { RunId = run.Id, ExecutionId = previousExecution,
                    ThroughSequence = processRun.TaskLog.Select(item => item.Sequence).DefaultIfEmpty().Max(),
                    StageTitle = processRun.Snapshot.StageSnapshots.Single(item => item.Hash == reference.StageHash).Title ?? "Этап процесса", OccurredAt = DateTimeOffset.UtcNow });
            }
        }
        if (processRun.Status == ProcessRunStatus.Completed && run.CompletedAt is null)
        {
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.CompletionTimeSource = "persisted-transition";
        }
        run.ProcessId = processRun.Snapshot.ProcessId;
        run.ProcessName = processRun.Snapshot.Name;
        run.Status = processRun.Status;
        run.CurrentBlockId = processRun.CurrentBlockId;
        run.CurrentStageId = processRun.CurrentStageId;
        run.CurrentUserPrompt = processRun.CurrentUserPrompt;
        run.PendingUserResponse = processRun.PendingUserResponse;
        run.Error = processRun.Error;
        run.CurrentGitLabDiscussionId = processRun.CurrentGitLabDiscussionId;
        run.CurrentGitLabDiscussionThroughSequence = processRun.CurrentGitLabDiscussionThroughSequence;
        run.CurrentArtifactId = processRun.CurrentArtifactId;
        run.CurrentStageExecutionId = processRun.CurrentStageExecutionId;
        run.PendingInteractionId = processRun.PendingInteractionId;
        run.LastUserActionJson = processRun.LastUserAction is null ? null : JsonSerializer.Serialize(processRun.LastUserAction);

        if (isNew)
        {
            run.DefinitionRevision = processRun.Snapshot.DefinitionRevision;
            run.StartStageId = processRun.Snapshot.StartStageId;
            context.ProcessRunHistory.Add(new ProcessRunHistoryRecord
            {
                ProjectTaskId = run.ProjectTaskId, WorkspaceId = run.WorkspaceId, ProcessRunId = processRun.Id, OccurredAt = DateTimeOffset.UtcNow,
            });
            await AddSnapshotAsync(processRun, cancellationToken);
            AddSnapshotReferences(processRun);
            AddStageExecutions(processRun);
            AddTaskLogEntries(processRun);
            AddArtifacts(processRun);
        }
        else
        {
            await SyncStageProfilesAsync(processRun, cancellationToken);
            await SyncStageExecutionsAsync(processRun, preserveStoredChats, cancellationToken);
            await AppendTaskLogEntriesAsync(processRun, cancellationToken);
            await SyncArtifactsAsync(processRun, cancellationToken);
        }
        await UpdateRepeatCountsAsync(processRun, cancellationToken);
        var taskChanged = context.ChangeTracker.HasChanges();
        // Also protect task/log-only saves: their stale Run row must participate in the concurrency check.
        if (!isNew) context.Entry(run).Property(item => item.Status).IsModified = true;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            if (taskChanged)
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET UpdatedAt = {DateTimeOffset.UtcNow} WHERE Id = {projectTaskId}", cancellationToken);
                await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE repository_workspaces SET UpdatedAt = {DateTimeOffset.UtcNow} WHERE Id = {projectTaskId}", cancellationToken);
            }
            await ReconcileTimingAsync(processRun.Id, cancellationToken);
            var timings = await context.ProcessRunStageExecutions.AsNoTracking()
                .Where(item => item.ProcessRunId == processRun.Id).ToArrayAsync(cancellationToken);
            foreach (var item in timings)
                processRun.RestoreStageTiming(item.Id, item.StartedAt is { } startedAt && item.TimingUpdatedAt is { } updatedAt
                    ? new ProcessStageTiming(startedAt, updatedAt, item.ProcessingMilliseconds, item.WaitingMilliseconds, item.TimingState) : null);
        }
        catch (DbUpdateConcurrencyException)
        {
            var status = await context.ProcessRuns.AsNoTracking()
                .Where(item => item.Id == processRun.Id).Select(item => item.Status).SingleAsync(cancellationToken);
            context.ChangeTracker.Clear();
            if (status is ProcessRunStatus.Stopping or ProcessRunStatus.Stopped or ProcessRunStatus.Superseded)
                throw new ProcessRunStoppedException();
            throw;
        }
        if (capturedRuleInput is not null)
            await TodoGraph.Infrastructure.RuleReviews.RunProjectStageRuleSnapshots.DemandFreshAsync(context, processRun.ProjectStageRules!.ProjectId, capturedRuleInput, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task AddSnapshotAsync(ProcessRun processRun, CancellationToken cancellationToken)
    {
        foreach (var snapshot in processRun.Snapshot.StageSnapshots)
        {
            var existing = await context.ProcessStageSnapshots
                .SingleOrDefaultAsync(item => item.Hash == snapshot.Hash, cancellationToken);
            if (existing is not null)
            {
                if (existing.Instructions != snapshot.Instructions ||
                    existing.BeforeInstructions != snapshot.BeforeInstructions || existing.AfterInstructions != snapshot.AfterInstructions ||
                    existing.CompletionCriteria != snapshot.CompletionCriteria ||
                    existing.WorkflowJson != snapshot.Workflow?.ToJson() ||
                    !ProcessStageRules.FromJson(existing.RulesJson).SequenceEqual(snapshot.Rules) ||
                    existing.Model != snapshot.Model ||
                    existing.Variant != snapshot.Variant ||
                    existing.Title != snapshot.Title ||
                    existing.BasePrompt != snapshot.BasePrompt ||
                    existing.BackwardTargetStageId != snapshot.BackwardLink?.TargetStageId ||
                    existing.BackwardMaxRepeats != snapshot.BackwardLink?.MaxRepeats ||
                    existing.Role != snapshot.Role)
                    throw new InvalidOperationException("A stage snapshot hash collision was detected in storage.");
                continue;
            }

            context.ProcessStageSnapshots.Add(new ProcessStageSnapshotRecord
            {
                Hash = snapshot.Hash,
                Model = snapshot.Model,
                Variant = snapshot.Variant,
                Title = snapshot.Title,
                BasePrompt = snapshot.BasePrompt,
                Instructions = snapshot.Instructions,
                BeforeInstructions = snapshot.BeforeInstructions,
                AfterInstructions = snapshot.AfterInstructions,
                CompletionCriteria = snapshot.CompletionCriteria,
                WorkflowJson = snapshot.Workflow?.ToJson(),
                RulesJson = ProcessStageRules.ToJson(snapshot.Rules),
                Role = snapshot.Role,
                BackwardTargetStageId = snapshot.BackwardLink?.TargetStageId,
                BackwardMaxRepeats = snapshot.BackwardLink?.MaxRepeats,
            });
        }
    }

    private async Task SyncStageProfilesAsync(ProcessRun processRun, CancellationToken cancellationToken)
    {
        var stored = await context.ProcessRunStages.Where(stage => stage.ProcessRunId == processRun.Id).ToArrayAsync(cancellationToken);
        var incoming = processRun.Snapshot.Blocks.SelectMany(block => block.Stages.Select(stage => (block.BlockId, Stage: stage))).ToArray();
        if (stored.Length != incoming.Length || incoming.Any(item => !stored.Any(stage => stage.StageId == item.Stage.StageId &&
                stage.BlockId == item.BlockId && stage.Position == item.Stage.Position)))
            throw new InvalidOperationException("The saved ProcessRun Stage structure cannot change.");
        var changes = incoming.Where(item => stored.Single(stage => stage.StageId == item.Stage.StageId).StageHash != item.Stage.StageHash).ToArray();
        if (changes.Length == 0) return;
        var savedSequence = await context.ProcessRunLogEntries.Where(entry => entry.ProcessRunId == processRun.Id)
            .MaxAsync(entry => (int?)entry.Sequence, cancellationToken) ?? 0;
        foreach (var change in changes)
        {
            if (!processRun.TaskLog.Any(entry => entry.StageId == change.Stage.StageId && entry.Kind == ProcessRunLogEntryKind.StageModelChanged && entry.Sequence > savedSequence))
                throw new InvalidOperationException("A Stage profile change requires a new recorded model-selection action.");
            var row = stored.Single(stage => stage.StageId == change.Stage.StageId);
            var old = await context.ProcessStageSnapshots.SingleAsync(stage => stage.Hash == row.StageHash, cancellationToken);
            var replacement = processRun.Snapshot.StageSnapshots.Single(stage => stage.Hash == change.Stage.StageHash);
            if (old.Title != replacement.Title || old.BasePrompt != replacement.BasePrompt || old.Instructions != replacement.Instructions ||
                old.BeforeInstructions != replacement.BeforeInstructions || old.AfterInstructions != replacement.AfterInstructions ||
                old.CompletionCriteria != replacement.CompletionCriteria || old.WorkflowJson != replacement.Workflow?.ToJson() ||
                !ProcessStageRules.FromJson(old.RulesJson).SequenceEqual(replacement.Rules) ||
                old.Role != replacement.Role || old.BackwardTargetStageId != replacement.BackwardLink?.TargetStageId || old.BackwardMaxRepeats != replacement.BackwardLink?.MaxRepeats)
                throw new InvalidOperationException("Only the selected Stage model and variant may change in this snapshot.");
        }
        await AddSnapshotAsync(processRun, cancellationToken);
        foreach (var change in changes) stored.Single(stage => stage.StageId == change.Stage.StageId).StageHash = change.Stage.StageHash;
    }

    private void AddSnapshotReferences(ProcessRun processRun)
    {
        foreach (var block in processRun.Snapshot.Blocks)
        {
            context.ProcessRunBlocks.Add(new ProcessRunBlockRecord
            {
                ProcessRunId = processRun.Id,
                BlockId = block.BlockId,
                Position = block.Position,
            });

            foreach (var stage in block.Stages)
            {
                context.ProcessRunStages.Add(new ProcessRunStageRecord
                {
                    ProcessRunId = processRun.Id,
                    BlockId = block.BlockId,
                    StageId = stage.StageId,
                    StageHash = stage.StageHash,
                    Position = stage.Position,
                });
            }
        }
    }

    private void AddStageExecutions(ProcessRun processRun)
    {
        foreach (var execution in processRun.StageExecutions)
        {
            context.ProcessRunStageExecutions.Add(new ProcessRunStageExecutionRecord
            {
                Id = execution.Id,
                ProcessRunId = processRun.Id,
                BlockId = execution.BlockId,
                StageId = execution.StageId,
                Sequence = execution.Sequence,
                ExecutionNumber = execution.ExecutionNumber,
                OpenCodeSessionId = execution.OpenCodeChat?.SessionId,
                OpenCodeChatUrl = execution.OpenCodeChat?.ChatUrl,
            });
        }
    }

    private void AddTaskLogEntries(ProcessRun processRun)
    {
        foreach (var entry in processRun.TaskLog)
        {
            context.ProcessRunLogEntries.Add(new ProcessRunLogEntryRecord
            {
                ProcessRunId = processRun.Id,
                Sequence = entry.Sequence,
                StageExecutionId = entry.StageExecutionId,
                StageId = entry.StageId,
                ExecutionNumber = entry.ExecutionNumber,
                Kind = entry.Kind,
                Text = entry.Text,
            });
        }
    }

    private void AddArtifacts(ProcessRun processRun)
    {
        foreach (var artifact in processRun.Artifacts)
            context.ProcessArtifacts.Add(ToRecord(processRun.Id, artifact));
    }

    private async Task SyncArtifactsAsync(ProcessRun processRun, CancellationToken cancellationToken)
    {
        var rows = await context.ProcessArtifacts
            .Where(artifact => artifact.ProcessRunId == processRun.Id)
            .ToDictionaryAsync(artifact => artifact.Id, cancellationToken);
        if (rows.Count > processRun.Artifacts.Count)
            throw new InvalidOperationException("A persisted ProcessArtifact was removed from the ProcessRun.");

        foreach (var artifact in processRun.Artifacts)
        {
            if (!rows.TryGetValue(artifact.Id, out var row))
            {
                context.ProcessArtifacts.Add(ToRecord(processRun.Id, artifact));
                continue;
            }

            if (row.Kind != artifact.Kind || row.Name != artifact.Name || row.ContentType != artifact.ContentType ||
                row.Content != artifact.Content || row.SourceSystem != artifact.SourceSystem || row.SourceId != artifact.SourceId ||
                row.SourceGroupId != artifact.SourceGroupId || row.AuthorUserId != artifact.AuthorUserId ||
                row.CreatedAt != artifact.CreatedAt || row.SourceArtifactId != artifact.SourceArtifactId || row.DocumentType != artifact.DocumentType ||
                row.ReviewDetailsJson != artifact.ReviewDetails?.ToJson())
                throw new InvalidOperationException("A persisted ProcessArtifact's immutable data was modified.");

            row.StageExecutionId = artifact.StageExecutionId;
            // Role is mutable user metadata, updated with its own compare-and-set endpoint.
            // A long-running worker's older aggregate must not overwrite a more recent user classification.
            row.Status = artifact.Status;
            row.CompletedAt = artifact.CompletedAt;
        }
    }

    private static ProcessArtifactRecord ToRecord(Guid processRunId, ProcessArtifact artifact) => new()
    {
        Id = artifact.Id,
        ProcessRunId = processRunId,
        Kind = artifact.Kind,
        DocumentType = artifact.DocumentType,
        Role = artifact.Role,
        ReviewDetailsJson = artifact.ReviewDetails?.ToJson(),
        Name = artifact.Name,
        ContentType = artifact.ContentType,
        Content = artifact.Content,
        SourceSystem = artifact.SourceSystem,
        SourceId = artifact.SourceId,
        SourceGroupId = artifact.SourceGroupId,
        AuthorUserId = artifact.AuthorUserId,
        StageExecutionId = artifact.StageExecutionId,
        SourceArtifactId = artifact.SourceArtifactId,
        Status = artifact.Status,
        CreatedAt = artifact.CreatedAt,
        CompletedAt = artifact.CompletedAt,
    };

    private async Task SyncStageExecutionsAsync(ProcessRun processRun, bool preserveStoredChats, CancellationToken cancellationToken)
    {
        var rows = await context.ProcessRunStageExecutions
            .Where(execution => execution.ProcessRunId == processRun.Id)
            .ToDictionaryAsync(execution => execution.Id, cancellationToken);
        if (rows.Count > processRun.StageExecutions.Count)
            throw new InvalidOperationException("A persisted Stage execution was removed from the ProcessRun.");

        foreach (var execution in processRun.StageExecutions)
        {
            if (!rows.TryGetValue(execution.Id, out var row))
            {
                context.ProcessRunStageExecutions.Add(new ProcessRunStageExecutionRecord
                {
                    Id = execution.Id,
                    ProcessRunId = processRun.Id,
                    BlockId = execution.BlockId,
                    StageId = execution.StageId,
                    Sequence = execution.Sequence,
                    ExecutionNumber = execution.ExecutionNumber,
                    OpenCodeSessionId = execution.OpenCodeChat?.SessionId,
                    OpenCodeChatUrl = execution.OpenCodeChat?.ChatUrl,
                });
                continue;
            }

            if (row.BlockId != execution.BlockId || row.StageId != execution.StageId ||
                row.Sequence != execution.Sequence || row.ExecutionNumber != execution.ExecutionNumber)
                throw new InvalidOperationException("A persisted Stage execution was modified.");
            if (!preserveStoredChats)
            {
                row.OpenCodeSessionId = execution.OpenCodeChat?.SessionId;
                row.OpenCodeChatUrl = execution.OpenCodeChat?.ChatUrl;
            }
        }
    }

    private async Task AppendTaskLogEntriesAsync(ProcessRun processRun, CancellationToken cancellationToken)
    {
        var existing = await context.ProcessRunLogEntries
            .Where(entry => entry.ProcessRunId == processRun.Id)
            .OrderBy(entry => entry.Sequence)
            .ToArrayAsync(cancellationToken);
        if (existing.Length > processRun.TaskLog.Count)
            throw new InvalidOperationException("A persisted ProcessRun task-log entry was removed.");

        for (var index = 0; index < existing.Length; index++)
        {
            var row = existing[index];
            var entry = processRun.TaskLog[index];
            if (row.Sequence != entry.Sequence || row.StageExecutionId != entry.StageExecutionId ||
                row.StageId != entry.StageId || row.ExecutionNumber != entry.ExecutionNumber ||
                row.Kind != entry.Kind || row.Text != entry.Text)
                throw new InvalidOperationException("A persisted ProcessRun task-log entry was modified.");
        }

        foreach (var entry in processRun.TaskLog.Skip(existing.Length))
        {
            context.ProcessRunLogEntries.Add(new ProcessRunLogEntryRecord
            {
                ProcessRunId = processRun.Id,
                Sequence = entry.Sequence,
                StageExecutionId = entry.StageExecutionId,
                StageId = entry.StageId,
                ExecutionNumber = entry.ExecutionNumber,
                Kind = entry.Kind,
                Text = entry.Text,
            });
        }
    }

    private async Task UpdateRepeatCountsAsync(ProcessRun processRun, CancellationToken cancellationToken)
    {
        var existingCounters = await context.ProcessRunLinkCounters
            .Where(counter => counter.ProcessRunId == processRun.Id)
            .ToDictionaryAsync(counter => counter.SourceStageId, cancellationToken);

        foreach (var (sourceStageId, repeatCount) in processRun.BackwardLinkRepeatCounts)
        {
            if (existingCounters.TryGetValue(sourceStageId, out var existing))
            {
                existing.RepeatCount = repeatCount;
                continue;
            }

            var block = processRun.Snapshot.Blocks
                .SingleOrDefault(snapshot => snapshot.Stages.Any(stage => stage.StageId == sourceStageId))
                ?? throw new InvalidOperationException("A repeat counter references a stage outside the ProcessRun snapshot.");
            context.ProcessRunLinkCounters.Add(new ProcessRunLinkCounterRecord
            {
                ProcessRunId = processRun.Id,
                BlockId = block.BlockId,
                SourceStageId = sourceStageId,
                RepeatCount = repeatCount,
            });
        }
    }
}
