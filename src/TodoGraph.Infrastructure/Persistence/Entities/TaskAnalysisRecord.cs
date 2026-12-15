namespace TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>A task-level request, never a process stage or a task response.</summary>
public sealed class TaskAnalysisRecord
{
    public long Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public Guid RunId { get; set; }
    public Guid? AutomaticCompletionRunId { get; set; }
    public long? ContinuationOfId { get; set; }
    public Guid? ActiveTaskId { get; set; }
    public string Source { get; set; } = "Manual";
    public string? Comment { get; set; }
    public string Status { get; set; } = "Queued";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? SnapshotId { get; set; }
    public Guid? ChatId { get; set; }
    public string? InputJson { get; set; }
    public string? Report { get; set; }
    public int AgentTurn { get; set; }
    public string AgentTurnState { get; set; } = "Ready";
    public string? AgentReport { get; set; }
    public string Mode { get; set; } = "Archive";
    public bool Cumulative { get; set; }
    public int ProjectionVersion { get; set; } = 1;
    public int ExecutionVersion { get; set; } = 1;
    public int ConcurrencyLimit { get; set; } = 1;
    public long ExecutionEpoch { get; set; }
    public bool CumulativeInitialized { get; set; }
    public int Revision { get; set; }
    public int PassLimit { get; set; } = 100;
    public int MinuteLimit { get; set; } = 30;
    public int BudgetPasses { get; set; }
    public DateTimeOffset? BudgetStartedAt { get; set; }
    public bool PauseRequested { get; set; }
    public string? PauseReason { get; set; }
    public Guid? ControlRequestId { get; set; }
    public string? ControlAction { get; set; }
    public string? Error { get; set; }
    public string? LeaseOwner { get; set; }
    public long LeaseUntil { get; set; }
    public List<AgentContextImageRecord> Images { get; } = [];
}

public sealed class TaskAnalysisFileRecord
{
    public long AnalysisId { get; set; }
    public int FileId { get; set; }
    public Guid SnapshotId { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public int Characters { get; set; }
    public int ReadThrough { get; set; }
    public string ReviewStatus { get; set; } = "Pending";
    public string? ReviewNote { get; set; }
    public int? ProjectionCharacters { get; set; }
    public string? ProjectionSha256 { get; set; }
    public int AnalysisThrough { get; set; }
}

/// <summary>One bounded evidence packet or synthesis node. Conclusions are preserved independently of the report.</summary>
public sealed class TaskAnalysisPassRecord
{
    public long Id { get; set; }
    public long AnalysisId { get; set; }
    public string Kind { get; set; } = "Review";
    public string Status { get; set; } = "Pending";
    public string InputJson { get; set; } = "";
    public string SourcesJson { get; set; } = "[]";
    public string? Conclusion { get; set; }
    public string? BlockedReason { get; set; }
    public Guid? ChatId { get; set; }
    public int Attempt { get; set; }
    public long? ParentPassId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long? ProcessingMilliseconds { get; set; }
    public DateTimeOffset? CycleStartedAt { get; set; }
    public string? OriginalAnswer { get; set; }
    public int? OriginalAnswerAttempt { get; set; }
    public string? OutputRepairState { get; set; }
    public Guid? OutputRepairChatId { get; set; }
    public string? OutputRepairInputJson { get; set; }
    public string? OutputRepairError { get; set; }
}

public sealed class TaskAnalysisScheduleRecord
{
    public int Id { get; set; }
    public DateTimeOffset EnabledAt { get; set; }
}

/// <summary>Coverage of one textual projection, never of its entire source file or omitted images.</summary>
public sealed class TaskAnalysisEntryRecord
{
    public long AnalysisId { get; set; }
    public int FileId { get; set; }
    public string Section { get; set; } = string.Empty;
    public int Index { get; set; }
    public string SourcePointer { get; set; } = string.Empty;
    public string Representation { get; set; } = string.Empty;
    public string RepresentationSha256 { get; set; } = string.Empty;
    public int Characters { get; set; }
    public int ReadThrough { get; set; }
    public string ReviewStatus { get; set; } = "Pending";
    public string? ReviewNote { get; set; }
}
