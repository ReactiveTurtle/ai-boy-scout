using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProcessRunRecord
{
    public Guid? PendingInteractionId { get; set; }
    public string? LastUserActionJson { get; set; }
    public Guid Id { get; set; }
    public Guid? ProjectTaskId { get; set; }
    public Guid? WorkspaceId { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public Guid WorkOwnerId => WorkspaceId ?? ProjectTaskId ?? throw new InvalidOperationException("ProcessRun owner is missing.");
    public Guid ProcessId { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public int? DefinitionRevision { get; set; }
    public Guid? StartStageId { get; set; }
    public string? ProjectStageRulesSha256 { get; set; }
    public ProcessRunStatus Status { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? CompletionTimeSource { get; set; }
    public Guid? CurrentBlockId { get; set; }
    public Guid? CurrentStageId { get; set; }
    public Guid? CurrentStageExecutionId { get; set; }
    public string? CurrentUserPrompt { get; set; }
    public string? PendingUserResponse { get; set; }
    public string? Error { get; set; }
    public string? CurrentGitLabDiscussionId { get; set; }
    public int? CurrentGitLabDiscussionThroughSequence { get; set; }
    public Guid? CurrentArtifactId { get; set; }
}

public sealed class ProcessRunBlockRecord
{
    public Guid ProcessRunId { get; set; }
    public Guid BlockId { get; set; }
    public int Position { get; set; }
}

public sealed class ProcessRunStageRecord
{
    public Guid ProcessRunId { get; set; }
    public Guid BlockId { get; set; }
    public Guid StageId { get; set; }
    public string StageHash { get; set; } = string.Empty;
    public int Position { get; set; }
}

public sealed class ProcessRunStageExecutionRecord
{
    public Guid Id { get; set; }
    public Guid ProcessRunId { get; set; }
    public Guid BlockId { get; set; }
    public Guid StageId { get; set; }
    public int Sequence { get; set; }
    public int ExecutionNumber { get; set; }
    public string? OpenCodeSessionId { get; set; }
    public string? OpenCodeChatUrl { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? TimingUpdatedAt { get; set; }
    public long ProcessingMilliseconds { get; set; }
    public long WaitingMilliseconds { get; set; }
    public ProcessStageTimingState TimingState { get; set; }
    public bool ProcessingRequested { get; set; }
    public bool OpenCodeWaiting { get; set; }
    public long TimingVersion { get; set; }
}

public sealed class ProcessRunLogEntryRecord
{
    public Guid ProcessRunId { get; set; }
    public int Sequence { get; set; }
    public Guid StageExecutionId { get; set; }
    public Guid StageId { get; set; }
    public int ExecutionNumber { get; set; }
    public ProcessRunLogEntryKind Kind { get; set; }
    public string Text { get; set; } = string.Empty;
}

public sealed class ProcessArtifactRecord
{
    public ArtifactRole? Role { get; set; }
    public ArtifactDocumentType? DocumentType { get; set; }
    public string? ReviewDetailsJson { get; set; }
    public Guid Id { get; set; }
    public Guid ProcessRunId { get; set; }
    public ProcessArtifactKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string? SourceSystem { get; set; }
    public string? SourceId { get; set; }
    public string? SourceGroupId { get; set; }
    public long? AuthorUserId { get; set; }
    public Guid? StageExecutionId { get; set; }
    public Guid? SourceArtifactId { get; set; }
    public ProcessArtifactStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class ProcessStageSnapshotRecord
{
    public string? BeforeInstructions { get; set; }
    public string? AfterInstructions { get; set; }
    public string? RulesJson { get; set; }
    public string? WorkflowJson { get; set; }
    public string Hash { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? Variant { get; set; }
    public string? Title { get; set; }
    public string? BasePrompt { get; set; }
    public string Instructions { get; set; } = string.Empty;
    public string? CompletionCriteria { get; set; }
    public ProcessStageRole Role { get; set; }
    public Guid? BackwardTargetStageId { get; set; }
    public int? BackwardMaxRepeats { get; set; }
}

public sealed class ProcessRunLinkCounterRecord
{
    public Guid ProcessRunId { get; set; }
    public Guid BlockId { get; set; }
    public Guid SourceStageId { get; set; }
    public int RepeatCount { get; set; }
}
