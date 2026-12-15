using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed record OpenCodeSessionTaskLink(
    string SessionId,
    Guid ProcessRunId,
    Guid ProjectId,
    Guid ProjectTaskId,
    string? TaskTitle,
    string? TaskNumber)
{
    public Guid? WorkspaceId { get; init; }
}

public sealed record ProcessInboxEntry(
    Guid ProcessRunId,
    Guid? StageExecutionId,
    int LogSequence,
    Guid ProjectId,
    Guid ProjectTaskId,
    string? TaskTitle,
    string? TaskNumber,
    string ProcessName,
    string ProjectDirectory,
    string? SessionId,
    string Status,
    string? UserPrompt,
    string? Error)
{
    public Guid? WorkspaceId { get; init; }
}

public interface IProcessRunRepository
{
    // Canonical owner entry points. The historical names below remain compatibility adapters for old callers/tests.
    Task<ProcessRun?> GetForWorkContextAsync(Guid ownerId, CancellationToken token) => GetForProjectTaskAsync(ownerId, token);
    Task SaveForWorkContextAsync(Guid ownerId, ProcessRun run, CancellationToken token) => SaveAsync(ownerId, run, token);
    Task<ProcessRun?> GetForProjectTaskAsync(Guid projectTaskId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProcessRun>> ListSupersededAsync(Guid projectTaskId, CancellationToken cancellationToken);
    Task ReplaceAsync(Guid projectTaskId, Guid expectedRunId, ProcessRun replacement, CancellationToken cancellationToken);
    Task ClearDeletedOpenCodeChatAsync(Guid completedRunId, Guid executionId, string sessionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OpenCodeSessionTaskLink>> ListCurrentStageSessionTaskLinksAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProcessInboxEntry>> ListInboxEntriesAsync(CancellationToken cancellationToken);
    Task<bool> ResumeBlockedStageForOpenCodeWaitAsync(Guid projectTaskId, string sessionId, CancellationToken cancellationToken);
    Task StartStageProcessingAsync(Guid projectTaskId, Guid executionId, CancellationToken cancellationToken);
    Task SetOpenCodeWaitingAsync(Guid projectTaskId, string sessionId, bool waiting, CancellationToken cancellationToken);
    Task SaveAsync(Guid projectTaskId, ProcessRun processRun, CancellationToken cancellationToken);
    Task SaveResumedAsync(Guid projectTaskId, ProcessRun processRun, int expectedStopLogSequence, CancellationToken cancellationToken);
}
