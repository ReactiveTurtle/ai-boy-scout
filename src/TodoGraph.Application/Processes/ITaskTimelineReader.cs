using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed record TaskTimelineArtifactDto(ProcessArtifactDto Artifact, string? SourceName,
    ProcessArtifactKind? SourceKind, bool IsReplaced);

public sealed record TaskTimelineEntryDto(string Id, long RunSequence, Guid RunId, Guid ProcessId,
    string ProcessName, string Kind, DateTimeOffset? OccurredAt, Guid? PreviousRunId, bool Historical,
    bool Current, ProcessRunStageExecutionDto? Execution, IReadOnlyList<TaskTimelineArtifactDto> Artifacts,
    IReadOnlyList<ProcessRunLogEntryDto> Decisions)
{
    public ProcessRefreshOperationDto? Refresh { get; init; }
    public long Position { get; init; }
}

public sealed record TaskTimelineTimingDto(DateTimeOffset AsOf, long ProcessingMilliseconds,
    long WaitingMilliseconds, int MeasuredExecutions, int UnmeasuredExecutions)
{
    public int MeasuredRefreshes { get; init; }
    public int UnmeasuredRefreshes { get; init; }
}

public sealed record TaskTimelinePageDto(IReadOnlyList<TaskTimelineEntryDto> Items, string? NextCursor,
    TaskTimelineTimingDto Timing);

public sealed record TaskTimelineStageDefinitionDto(Guid RunId, Guid StageId, string Hash, string? Title,
    string Instructions, string? CompletionCriteria, string? Model, string? Variant, string? BasePrompt,
    ProcessStageBackwardLink? BackwardLink, ProcessStageWorkflow? Workflow)
{
    public string? BeforeInstructions { get; init; }
    public string? AfterInstructions { get; init; }
    public IReadOnlyList<ProcessStageRule> Rules { get; init; } = [];
}

public sealed record TaskTimelineArtifactCommentDto(Guid RunId, ArtifactCommentDto Comment);

public sealed record TaskTimelineContextDto(IReadOnlyList<TaskTimelineEntryDto> Events,
    IReadOnlyList<TaskTimelineStageDefinitionDto> Definitions, IReadOnlyList<TaskTimelineArtifactCommentDto> Comments,
    TaskTimelineTimingDto Timing);

public interface ITaskTimelineReader
{
    Task<TaskTimelinePageDto?> ReadPageAsync(Guid projectId, Guid taskId, string? cursor, int pageSize,
        CancellationToken cancellationToken);
    Task<TaskTimelineContextDto> ReadContextAsync(Guid taskId, CancellationToken cancellationToken);
}
