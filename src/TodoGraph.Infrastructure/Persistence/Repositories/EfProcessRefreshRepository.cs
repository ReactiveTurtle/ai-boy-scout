using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfProcessRefreshRepository(TodoGraphDbContext context) : IProcessRefreshRepository
{
    public async Task<ProcessRefreshOperationDto?> GetLatestAsync(Guid taskId, CancellationToken token)
    {
        var result = await context.ProcessRefreshOperations.AsNoTracking().Where(item => item.ProjectTaskId == taskId)
            .OrderByDescending(item => item.Id).Select(item => new ProcessRefreshOperationRecord
            {
                Id = item.Id, ProjectId = item.ProjectId, ProjectTaskId = item.ProjectTaskId, RunId = item.RunId,
                Status = item.Status, Mode = item.Mode, SessionId = item.SessionId, ChatUrl = item.ChatUrl, Error = item.Error,
                StartedAt = item.StartedAt, ProgressJson = item.ProgressJson,
                TimingUpdatedAt = item.TimingUpdatedAt, ProcessingMilliseconds = item.ProcessingMilliseconds, WaitingMilliseconds = item.WaitingMilliseconds,
            }).FirstOrDefaultAsync(token);
        return result is null ? null : ToDto(result);
    }

    public async Task<ProcessRefreshOperationDto> EnqueueAsync(Guid projectId, Guid taskId, Guid runId, ProcessRefreshMode mode, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var sequence = await context.ProcessRunStageExecutions.Where(item => item.ProcessRunId == runId).Select(item => (int?)item.Sequence).MaxAsync(token) ?? 0;
        var row = new ProcessRefreshOperationRecord { ProjectId = projectId, ProjectTaskId = taskId, RunId = runId, StartedAt = now, TimingUpdatedAt = now,
            AfterExecutionSequence = sequence, Mode = mode };
        context.ProcessRefreshOperations.Add(row);
        await context.SaveChangesAsync(token);
        await TouchTask(taskId, token);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<ProcessRefreshOperationDto>> ListQueuedAsync(CancellationToken token) =>
        await context.ProcessRefreshOperations.AsNoTracking().Where(item => item.Status == "Queued")
            .OrderBy(item => item.Id).Select(item => new ProcessRefreshOperationDto(item.Id, item.ProjectId, item.ProjectTaskId,
                item.RunId, item.Status, item.SessionId, item.ChatUrl, item.Error, item.StartedAt) { Mode = item.Mode }).ToArrayAsync(token);

    public async Task<bool> TryBeginAsync(long id, CancellationToken token)
    {
        var row = await context.ProcessRefreshOperations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.Status == "Queued", token);
        return row is not null && await ChangeStateAsync(row, "Assessing", null, false, token);
    }

    public async Task SetChatAsync(long id, OpenCodeChatReference chat, CancellationToken token)
    {
        var changed = await context.ProcessRefreshOperations.Where(item => item.Id == id && item.Status == "Assessing" &&
                (item.SessionId == null || item.SessionId == chat.SessionId))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.SessionId, chat.SessionId)
                .SetProperty(item => item.ChatUrl, chat.ChatUrl), token);
        if (changed != 1) throw new InvalidOperationException("Состояние обновления процесса изменилось; чат не заменён.");
    }

    public async Task FinishAsync(long id, string? error, CancellationToken token)
        => await SaveOutcomeAsync(id, error == null ? "Completed" : "Failed", error, token);

    public Task InterruptAsync(long id, string error, CancellationToken token) => SaveOutcomeAsync(id, "Interrupted", error, token);

    public async Task<ProcessRefreshAssessmentState> GetAssessmentAsync(long id, CancellationToken token)
    {
        var row = await context.ProcessRefreshOperations.AsNoTracking().SingleAsync(item => item.Id == id, token);
        return new(row.InputJson, row.MessageId, row.ResumeCount) { Progress = ReadProgress(row.ProgressJson) };
    }

    public async Task SaveProgressAsync(long id, ProcessRefreshProgressDto progress, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(progress);
        var changed = await context.ProcessRefreshOperations.Where(item => item.Id == id && item.Status == "Assessing")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ProgressJson, json), token);
        if (changed != 1) throw new InvalidOperationException("Состояние обновления изменилось; прогресс не записан.");
    }

    public async Task SaveInputAsync(long id, string inputJson, CancellationToken token)
    {
        var changed = await context.ProcessRefreshOperations.Where(item => item.Id == id && item.Status == "Assessing" &&
            (item.InputJson == null || item.InputJson == inputJson))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.InputJson, inputJson), token);
        if (changed != 1) throw new InvalidOperationException("Исходный контекст оценки изменился. Продолжение не отправлено.");
    }

    public async Task SetMessageAsync(long id, string messageId, CancellationToken token)
    {
        var changed = await context.ProcessRefreshOperations.Where(item => item.Id == id && item.Status == "Assessing" && item.InputJson != null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.MessageId, messageId), token);
        if (changed != 1) throw new InvalidOperationException("Состояние оценки изменилось. Продолжение не отправлено.");
    }

    public async Task ContinueAsync(long id, Guid taskId, Guid runId, CancellationToken token)
    {
        var row = await context.ProcessRefreshOperations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.ProjectTaskId == taskId && item.RunId == runId &&
            (item.Status == "Interrupted" || item.Status == "Failed"), token);
        if (row is null || !await ChangeStateAsync(row, "Queued", null, true, token))
            throw new InvalidOperationException("Состояние обновления изменилось. Обновите страницу.");
        await TouchTask(taskId, token);
    }

    private async Task SaveOutcomeAsync(long id, string status, string? error, CancellationToken token)
    {
        var row = await context.ProcessRefreshOperations.AsNoTracking().SingleAsync(item => item.Id == id, token);
        if (row.Status is "Queued" or "Assessing") await ChangeStateAsync(row, status, error, false, token);
        await TouchTask(row.ProjectTaskId, token);
    }

    private async Task<bool> ChangeStateAsync(ProcessRefreshOperationRecord row, string status, string? error, bool resume, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = row.TimingUpdatedAt is { } updated ? Math.Max(0, (long)(now - updated).TotalMilliseconds) : 0;
        var processing = row.ProcessingMilliseconds + (row.Status == "Assessing" ? elapsed : 0);
        var waiting = row.WaitingMilliseconds + (row.Status == "Queued" ? elapsed : 0);
        // Do not invent measurements for operations created before timing checkpoints existed.
        DateTimeOffset? nextUpdated = row.TimingUpdatedAt is null ? null : now;
        return await context.ProcessRefreshOperations.Where(item => item.Id == row.Id && item.Status == row.Status && item.TimingUpdatedAt == row.TimingUpdatedAt)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, status).SetProperty(item => item.Error, error)
                .SetProperty(item => item.TimingUpdatedAt, nextUpdated).SetProperty(item => item.ProcessingMilliseconds, processing)
                .SetProperty(item => item.WaitingMilliseconds, waiting).SetProperty(item => item.ResumeCount, item => item.ResumeCount + (resume ? 1 : 0)), token) == 1;
    }

    public async Task RecoverInterruptedAsync(CancellationToken token)
    {
        var rows = await context.ProcessRefreshOperations.AsNoTracking().Where(item => item.Status == "Assessing").ToArrayAsync(token);
        foreach (var row in rows)
        {
            var applied = await context.ProcessRunHistory.AnyAsync(history => history.PreviousRunId == row.RunId &&
                context.ProcessRunLogEntries.Any(entry => entry.ProcessRunId == history.ProcessRunId && entry.Kind == ProcessRunLogEntryKind.ProcessRefreshed), token);
            if (applied) await FinishAsync(row.Id, null, token);
            else await InterruptAsync(row.Id, "Обновление процесса прервано перезапуском приложения. Прежняя работа и чат сохранены. Продолжите обновление в той же сессии.", token);
        }
    }

    private async Task TouchTask(Guid taskId, CancellationToken token)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET UpdatedAt = {DateTimeOffset.UtcNow} WHERE Id = {taskId}", token);
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE repository_workspaces SET UpdatedAt = {DateTimeOffset.UtcNow} WHERE Id = {taskId}", token);
    }
    internal static ProcessRefreshOperationDto ToDto(ProcessRefreshOperationRecord item)
    {
        var result = new ProcessRefreshOperationDto(item.Id, item.ProjectId, item.ProjectTaskId, item.RunId, item.Status,
            item.SessionId, item.ChatUrl, item.Error, item.StartedAt)
        {
            Mode = item.Mode,
            Progress = ReadProgress(item.ProgressJson),
            Timing = item.TimingUpdatedAt is { } updated ? new(item.StartedAt, updated, item.ProcessingMilliseconds, item.WaitingMilliseconds,
                item.Status == "Assessing" ? ProcessStageTimingState.Processing : item.Status == "Queued" ? ProcessStageTimingState.Waiting :
                item.Status == "Interrupted" ? ProcessStageTimingState.Paused : ProcessStageTimingState.Finished) : null,
        };
        return Normalize(result);
    }
    private static ProcessRefreshProgressDto? ReadProgress(string? json) => json is null ? null : JsonSerializer.Deserialize<ProcessRefreshProgressDto>(json);
    private static ProcessRefreshOperationDto Normalize(ProcessRefreshOperationDto result) => result.CanContinue && result.Error is { } error
            ? result with { Error = error.Replace("повторите обновление", "продолжите обновление", StringComparison.OrdinalIgnoreCase) }
            : result;
}
