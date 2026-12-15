using TodoGraph.Application.Processes;

namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProcessRefreshOperationRecord
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ProjectTaskId { get; set; }
    public Guid RunId { get; set; }
    public string Status { get; set; } = "Queued";
    public ProcessRefreshMode Mode { get; set; } = ProcessRefreshMode.Ai;
    public string? SessionId { get; set; }
    public string? ChatUrl { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string? InputJson { get; set; }
    public string? MessageId { get; set; }
    public int ResumeCount { get; set; }
    public string? ProgressJson { get; set; }
    public DateTimeOffset? TimingUpdatedAt { get; set; }
    public long ProcessingMilliseconds { get; set; }
    public long WaitingMilliseconds { get; set; }
    public int? AfterExecutionSequence { get; set; }
}
