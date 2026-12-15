using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfTaskTimelineReader(TodoGraphDbContext context) : ITaskTimelineReader
{
    private sealed class TimelineKey
    {
        public long RunSequence { get; set; }
        public long Group { get; set; }
        public long Ordinal { get; set; }
        public Guid RunId { get; set; }
        public Guid? ExecutionId { get; set; }
        public long? RefreshId { get; set; }
    }

    public async Task<TaskTimelinePageDto?> ReadPageAsync(Guid projectId, Guid taskId, string? cursor, int pageSize,
        CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > 50) throw new ArgumentException("Размер страницы должен быть от 1 до 50.");
        var before = ParseCursor(cursor);
        if (!await WorkContextQueries.OwnsAsync(context, projectId, taskId, cancellationToken, includeArchived: true))
            return null;
        var (items, next) = await ReadEntriesAsync(taskId, before, pageSize, cancellationToken);
        return new(items, next, await ReadTimingAsync(taskId, cancellationToken));
    }

    public async Task<TaskTimelineContextDto> ReadContextAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var entries = new List<TaskTimelineEntryDto>();
        string? cursor = null;
        do
        {
            var page = await ReadEntriesAsync(taskId, ParseCursor(cursor), 50, cancellationToken);
            entries.AddRange(page.Items);
            cursor = page.Next;
        } while (cursor is not null);
        entries.Reverse();
        var definitions = await (from stage in context.ProcessRunStages.AsNoTracking()
                                 join snapshot in context.ProcessStageSnapshots.AsNoTracking() on stage.StageHash equals snapshot.Hash
                                 join history in context.ProcessRunHistory.AsNoTracking() on stage.ProcessRunId equals history.ProcessRunId
                                 join block in context.ProcessRunBlocks.AsNoTracking() on new { stage.ProcessRunId, stage.BlockId } equals new { block.ProcessRunId, block.BlockId }
                                 where history.ProjectTaskId == taskId || history.WorkspaceId == taskId
                                 orderby history.Id, block.Position, stage.Position
                                 select new { stage.ProcessRunId, stage.StageId, Snapshot = snapshot }).ToArrayAsync(cancellationToken);
        var comments = await (from comment in context.ArtifactComments.AsNoTracking()
                              join history in context.ProcessRunHistory.AsNoTracking() on comment.ProcessRunId equals history.ProcessRunId
                              where history.ProjectTaskId == taskId || history.WorkspaceId == taskId
                              select comment).ToArrayAsync(cancellationToken);
        return new(entries, definitions.Select(item => new TaskTimelineStageDefinitionDto(item.ProcessRunId, item.StageId,
                item.Snapshot.Hash, item.Snapshot.Title, item.Snapshot.Instructions, item.Snapshot.CompletionCriteria,
                item.Snapshot.Model, item.Snapshot.Variant, item.Snapshot.BasePrompt,
                item.Snapshot.BackwardTargetStageId is { } target && item.Snapshot.BackwardMaxRepeats is { } repeats ? new(target, repeats) : null,
                ProcessStageWorkflow.FromJson(item.Snapshot.WorkflowJson)) { Rules = ProcessStageRules.FromJson(item.Snapshot.RulesJson),
                    BeforeInstructions = item.Snapshot.BeforeInstructions, AfterInstructions = item.Snapshot.AfterInstructions }).ToArray(),
            comments.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).Select(item => new TaskTimelineArtifactCommentDto(item.ProcessRunId,
                new(item.Id, item.ArtifactId, item.Text, item.CreatedAt) { Anchor = item.StartLine is { } start && item.EndLine is { } end &&
                    item.QuotedText is { } quote ? new(start, end, quote) : null })).ToArray(),
            await ReadTimingAsync(taskId, cancellationToken));
    }

    private static (long RunSequence, long Group, long Ordinal) ParseCursor(string? cursor)
    {
        if (cursor is null) return (long.MaxValue, long.MaxValue, long.MaxValue);
        var parts = cursor.Split(':');
        if (parts.Length is 2 or 3 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var run) && run > 0)
        {
            if (parts.Length == 3 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var group) &&
                long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var order)) return (run, group, order);
            // Keep previously issued two-part opaque cursors valid.
            if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var old))
                return (run, old == int.MaxValue ? long.MaxValue : (long)old * 2, 0);
        }
        throw new ArgumentException("Неверный курсор хронологии.");
    }

    private async Task<(IReadOnlyList<TaskTimelineEntryDto> Items, string? Next)> ReadEntriesAsync(Guid taskId,
        (long RunSequence, long Group, long Ordinal) before, int pageSize, CancellationToken cancellationToken)
    {
        var historyQuery = context.ProcessRunHistory.AsNoTracking().Where(item => item.ProjectTaskId == taskId || item.WorkspaceId == taskId);
        var boundaries = historyQuery.Select(item => new TimelineKey
            { RunSequence = item.Id, Group = 0, Ordinal = 0, RunId = item.ProcessRunId, ExecutionId = null, RefreshId = null });
        var executions = from history in historyQuery
                         join execution in context.ProcessRunStageExecutions.AsNoTracking() on history.ProcessRunId equals execution.ProcessRunId
                         select new TimelineKey { RunSequence = history.Id, Group = (long)execution.Sequence * 2, Ordinal = 0, RunId = history.ProcessRunId, ExecutionId = execution.Id, RefreshId = null };
        var unassigned = historyQuery.Where(history => context.ProcessArtifacts.Any(artifact => artifact.ProcessRunId == history.ProcessRunId &&
                (artifact.StageExecutionId == null || !context.ProcessRunStageExecutions.Any(execution => execution.Id == artifact.StageExecutionId))) ||
            context.ProcessRunLogEntries.Any(entry => entry.ProcessRunId == history.ProcessRunId &&
                !context.ProcessRunStageExecutions.Any(execution => execution.Id == entry.StageExecutionId)))
            .Select(item => new TimelineKey { RunSequence = item.Id, Group = long.MaxValue, Ordinal = 0, RunId = item.ProcessRunId, ExecutionId = null, RefreshId = null });
        var refreshes = from history in historyQuery
                        join refresh in context.ProcessRefreshOperations.AsNoTracking() on history.ProcessRunId equals refresh.RunId
                        select new TimelineKey
                        {
                            RunSequence = history.Id,
                            Group = (long)(refresh.AfterExecutionSequence ?? context.ProcessRunStageExecutions.Where(execution => execution.ProcessRunId == history.ProcessRunId)
                                .Select(execution => (int?)execution.Sequence).Max() ?? 0) * 2 + 1,
                            Ordinal = refresh.Id, RunId = history.ProcessRunId, ExecutionId = null, RefreshId = refresh.Id,
                        };
        var keys = await boundaries.Concat(executions).Concat(unassigned).Concat(refreshes)
            .Where(item => item.RunSequence < before.RunSequence || item.RunSequence == before.RunSequence &&
                (item.Group < before.Group || item.Group == before.Group && item.Ordinal < before.Ordinal))
            .OrderByDescending(item => item.RunSequence).ThenByDescending(item => item.Group).ThenByDescending(item => item.Ordinal)
            .Take(pageSize + 1).ToArrayAsync(cancellationToken);
        var selected = keys.Take(pageSize).ToArray();
        if (selected.Length == 0) return ([], null);
        var runIds = selected.Select(item => item.RunId).Distinct().ToArray();
        var executionIds = selected.Where(item => item.ExecutionId != null).Select(item => item.ExecutionId!.Value).ToArray();
        var unassignedRunIds = selected.Where(item => item.Group == long.MaxValue).Select(item => item.RunId).ToArray();
        var refreshIds = selected.Where(item => item.RefreshId != null).Select(item => item.RefreshId!.Value).ToArray();
        var refreshRows = await context.ProcessRefreshOperations.AsNoTracking().Where(item => refreshIds.Contains(item.Id))
            .Select(item => new ProcessRefreshOperationRecord
            {
                Id = item.Id, ProjectId = item.ProjectId, ProjectTaskId = item.ProjectTaskId, RunId = item.RunId,
                Status = item.Status, Mode = item.Mode, SessionId = item.SessionId, ChatUrl = item.ChatUrl, Error = item.Error,
                StartedAt = item.StartedAt, ProgressJson = item.ProgressJson, TimingUpdatedAt = item.TimingUpdatedAt,
                ProcessingMilliseconds = item.ProcessingMilliseconds, WaitingMilliseconds = item.WaitingMilliseconds,
            }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var headers = await (from history in historyQuery
                             join run in context.ProcessRuns.AsNoTracking() on history.ProcessRunId equals run.Id
                             where runIds.Contains(run.Id)
                             select new { History = history, Run = run }).ToDictionaryAsync(item => item.Run.Id, cancellationToken);
        var executionRows = await context.ProcessRunStageExecutions.AsNoTracking().Where(item => executionIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var stageRows = await (from stage in context.ProcessRunStages.AsNoTracking()
                               join snapshot in context.ProcessStageSnapshots.AsNoTracking() on stage.StageHash equals snapshot.Hash
                               join block in context.ProcessRunBlocks.AsNoTracking() on new { stage.ProcessRunId, stage.BlockId } equals new { block.ProcessRunId, block.BlockId }
                               where runIds.Contains(stage.ProcessRunId)
                               select new { stage.ProcessRunId, stage.StageId, StagePosition = stage.Position, BlockPosition = block.Position,
                                   snapshot.Title, Instructions = snapshot.Title == null ? snapshot.Instructions : null }).ToArrayAsync(cancellationToken);
        var artifacts = await context.ProcessArtifacts.AsNoTracking().Where(item =>
                item.StageExecutionId != null && executionIds.Contains(item.StageExecutionId.Value) ||
                 unassignedRunIds.Contains(item.ProcessRunId) && (item.StageExecutionId == null ||
                     !context.ProcessRunStageExecutions.Any(execution => execution.Id == item.StageExecutionId)))
            .ToArrayAsync(cancellationToken);
        var artifactIds = artifacts.Select(item => item.Id).ToArray();
        var sourceIds = artifacts.Where(item => item.SourceArtifactId != null).Select(item => item.SourceArtifactId!.Value).ToArray();
        var sources = await context.ProcessArtifacts.AsNoTracking().Where(item => sourceIds.Contains(item.Id))
            .Select(item => new { item.Id, item.Name, item.Kind }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var replacedIds = (await context.ProcessArtifacts.AsNoTracking().Where(item => item.Kind == ProcessArtifactKind.Markdown &&
                item.SourceArtifactId != null && artifactIds.Contains(item.SourceArtifactId.Value))
            .Select(item => item.SourceArtifactId!.Value).ToArrayAsync(cancellationToken)).ToHashSet();
        var decisions = await context.ProcessRunLogEntries.AsNoTracking().Where(item => executionIds.Contains(item.StageExecutionId) ||
                unassignedRunIds.Contains(item.ProcessRunId) && !context.ProcessRunStageExecutions.Any(execution => execution.Id == item.StageExecutionId))
            .OrderBy(item => item.Sequence).ToArrayAsync(cancellationToken);

        var items = selected.Select(key =>
        {
            var header = headers[key.RunId];
            if (key.RefreshId is { } refreshId)
            {
                var refresh = EfProcessRefreshRepository.ToDto(refreshRows[refreshId]);
                return new TaskTimelineEntryDto($"refresh:{refresh.Id}", key.RunSequence, key.RunId, header.Run.ProcessId,
                    header.Run.ProcessName, "ProcessRefresh", refresh.StartedAt, header.History.PreviousRunId,
                    header.History.Historical, refresh.IsActive, null, [], []) { Refresh = refresh, Position = key.Group };
            }
            ProcessRunStageExecutionDto? executionDto = null;
            if (key.ExecutionId is { } executionId)
            {
                var execution = executionRows[executionId];
                var stage = stageRows.Single(item => item.ProcessRunId == key.RunId && item.StageId == execution.StageId);
                var title = stage.Title ?? stage.Instructions?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Этап без названия";
                executionDto = new(execution.Id, execution.BlockId, execution.StageId, $"{stage.BlockPosition + 1}.{stage.StagePosition + 1}",
                    title, execution.Sequence, execution.ExecutionNumber, execution.OpenCodeChatUrl) { Timing = Timing(execution, header.Run) };
            }
            bool Belongs(Guid runId, Guid? executionId) => runId == key.RunId && (key.ExecutionId is not null
                ? executionId == key.ExecutionId : key.Group == long.MaxValue && (executionId is null || !executionRows.ContainsKey(executionId.Value)));
            var groupArtifacts = artifacts.Where(item => Belongs(item.ProcessRunId, item.StageExecutionId))
                .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).Select(item =>
                {
                    var source = item.SourceArtifactId is { } id ? sources.GetValueOrDefault(id) : null;
                    return new TaskTimelineArtifactDto(new(item.Id, item.Kind, item.Name, item.ContentType,
                        item.Kind == ProcessArtifactKind.Image ? string.Empty : item.Content, item.SourceSystem,
                        item.SourceId, item.SourceGroupId, item.AuthorUserId, item.StageExecutionId, item.SourceArtifactId, item.Status,
                        item.CreatedAt, item.CompletedAt) { DocumentType = item.DocumentType, ReviewDetails = ReviewArtifactDetails.FromJson(item.ReviewDetailsJson), Role = item.Role },
                        source?.Name, source?.Kind, replacedIds.Contains(item.Id));
                }).ToArray();
            var groupDecisions = decisions.Where(item => Belongs(item.ProcessRunId, item.StageExecutionId))
                .Select(item => new ProcessRunLogEntryDto(item.Sequence, item.StageExecutionId, item.StageId, item.ExecutionNumber, item.Kind.ToString(), item.Text)).ToArray();
            var kind = key.Group == 0 ? header.History.Kind : key.Group == long.MaxValue ? "Unassigned" : "StageExecution";
            return new TaskTimelineEntryDto(key.ExecutionId?.ToString() ?? $"{key.RunId}:{kind}", key.RunSequence, key.RunId,
                header.Run.ProcessId, header.Run.ProcessName, kind, key.Group == 0 ? header.History.OccurredAt : executionDto?.Timing?.StartedAt,
                header.History.PreviousRunId, header.History.Historical, key.ExecutionId != null && key.ExecutionId == header.Run.CurrentStageExecutionId &&
                    header.Run.Status != ProcessRunStatus.Superseded, executionDto, groupArtifacts, groupDecisions) { Position = key.Group };
        }).ToArray();
        var last = selected[^1];
        return (items, keys.Length > pageSize ? FormattableString.Invariant($"{last.RunSequence}:{last.Group}:{last.Ordinal}") : null);
    }

    private static ProcessStageTiming? Timing(ProcessRunStageExecutionRecord execution, ProcessRunRecord run) =>
        execution.StartedAt is { } started && execution.TimingUpdatedAt is { } updated
            ? new(started, updated, execution.ProcessingMilliseconds, execution.WaitingMilliseconds,
                run.Status is ProcessRunStatus.Superseded or ProcessRunStatus.Stopped or ProcessRunStatus.Completed || run.CurrentStageExecutionId != execution.Id
                    ? ProcessStageTimingState.Finished : execution.TimingState) : null;

    private async Task<TaskTimelineTimingDto> ReadTimingAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var rows = await (from execution in context.ProcessRunStageExecutions.AsNoTracking()
                          join run in context.ProcessRuns.AsNoTracking() on execution.ProcessRunId equals run.Id
                           where run.ProjectTaskId == taskId || run.WorkspaceId == taskId
                          select new { Execution = execution, Run = run }).ToArrayAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        long processing = 0, waiting = 0;
        var measured = 0;
        foreach (var row in rows)
        {
            if (Timing(row.Execution, row.Run) is not { } timing) continue;
            measured++;
            var elapsed = Math.Max(0, (long)(now - timing.UpdatedAt).TotalMilliseconds);
            processing += timing.ProcessingMilliseconds + (timing.State == ProcessStageTimingState.Processing ? elapsed : 0);
            waiting += timing.WaitingMilliseconds + (timing.State == ProcessStageTimingState.Waiting ? elapsed : 0);
        }
        var refreshRows = await context.ProcessRefreshOperations.AsNoTracking().Where(item => item.ProjectTaskId == taskId)
            .Select(item => new { item.Status, item.TimingUpdatedAt, item.ProcessingMilliseconds, item.WaitingMilliseconds }).ToArrayAsync(cancellationToken);
        foreach (var refresh in refreshRows.Where(item => item.TimingUpdatedAt != null))
        {
            var elapsed = Math.Max(0, (long)(now - refresh.TimingUpdatedAt!.Value).TotalMilliseconds);
            processing += refresh.ProcessingMilliseconds + (refresh.Status == "Assessing" ? elapsed : 0);
            waiting += refresh.WaitingMilliseconds + (refresh.Status == "Queued" ? elapsed : 0);
        }
        return new(now, processing, waiting, measured, rows.Length - measured)
        {
            MeasuredRefreshes = refreshRows.Count(item => item.TimingUpdatedAt != null),
            UnmeasuredRefreshes = refreshRows.Count(item => item.TimingUpdatedAt == null),
        };
    }
}
