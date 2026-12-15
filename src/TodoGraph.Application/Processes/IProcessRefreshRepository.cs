using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed record ProcessRefreshOperationDto(long Id, Guid ProjectId, Guid ProjectTaskId, Guid RunId, string Status,
    string? SessionId, string? ChatUrl, string? Error, DateTimeOffset? StartedAt)
{
    public ProcessRefreshMode Mode { get; init; } = ProcessRefreshMode.Ai;
    public ProcessRefreshProgressDto? Progress { get; init; }
    public ProcessStageTiming? Timing { get; init; }
    public bool IsActive => Status is "Queued" or "Assessing";
    public bool CanContinue => Status == "Interrupted" || Status == "Failed" && Error is { } error &&
        (error.StartsWith("Нет связи с OpenCode.", StringComparison.Ordinal) || error.StartsWith("Оценка переноса прервана", StringComparison.Ordinal) ||
         error.StartsWith("Обновление процесса прервано перезапуском", StringComparison.Ordinal));
}

public sealed record ProcessRefreshAssessmentState(string? InputJson, string? MessageId, int ResumeCount)
{
    public ProcessRefreshProgressDto? Progress { get; init; }
}

public interface IProcessRefreshRepository
{
    Task<ProcessRefreshOperationDto?> GetLatestAsync(Guid taskId, CancellationToken token);
    Task<ProcessRefreshOperationDto> EnqueueAsync(Guid projectId, Guid taskId, Guid runId, ProcessRefreshMode mode, CancellationToken token);
    Task<IReadOnlyList<ProcessRefreshOperationDto>> ListQueuedAsync(CancellationToken token);
    Task<bool> TryBeginAsync(long id, CancellationToken token);
    Task SetChatAsync(long id, OpenCodeChatReference chat, CancellationToken token);
    Task<ProcessRefreshAssessmentState> GetAssessmentAsync(long id, CancellationToken token);
    Task SaveInputAsync(long id, string inputJson, CancellationToken token);
    Task SetMessageAsync(long id, string messageId, CancellationToken token);
    Task SaveProgressAsync(long id, ProcessRefreshProgressDto progress, CancellationToken token);
    Task ContinueAsync(long id, Guid taskId, Guid runId, CancellationToken token);
    Task InterruptAsync(long id, string error, CancellationToken token);
    Task FinishAsync(long id, string? error, CancellationToken token);
    Task RecoverInterruptedAsync(CancellationToken token);
}
