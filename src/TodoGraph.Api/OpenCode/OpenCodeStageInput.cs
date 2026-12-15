using TodoGraph.Domain.Processes;
using TodoGraph.Application.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed record OpenCodeStageInput(
    string ProjectName,
    string WorkingDirectory,
    Guid ProjectId,
    Guid ProjectTaskId,
    string? TaskTitle,
    string? TaskNumber,
    string TaskDescription,
    string InitialTaskDescription,
    string? ParentBranch,
    string? WorktreePath,
    string? WorktreeBranch,
    string? GitLabMergeRequestUrl,
    string? GitLabDiscussionId,
    int? GitLabDiscussionThroughSequence,
    Guid ProcessId,
    string ProcessName,
    Guid BlockId,
    Guid StageId,
    string? StageTitle,
    int ExecutionNumber,
    ProcessStageBackwardLink? BackwardLink,
    string Model,
    string? Variant,
    string BasePrompt,
    string StageInstructions,
    IReadOnlyList<OpenCodeImageInput> Images,
    IReadOnlyList<ProcessRunLogEntry> TaskLog,
    IReadOnlyList<ProcessArtifact> Artifacts,
    IReadOnlyList<ArtifactCommentDto> ArtifactComments)
{
    public Guid? WorkspaceId { get; init; }
    public string? StagePhase { get; init; }
    public string? SelectedTransitionId { get; init; }
    public StageRouteArrival? IncomingRoute { get; init; }
    public string? CompletionCriteria { get; init; }
    public ProcessStageWorkflow? Workflow { get; init; }
    public TaskTimelineContextDto? TaskTimeline { get; init; }
    public IReadOnlyList<OpenCodeSupplementImage> SupplementImages { get; init; } = [];
    public IReadOnlyList<ArtifactCommentImage> ReviewImages { get; init; } = [];
}

public sealed record OpenCodeImageInput(string FileName, string ContentType, byte[] Content)
{
    public ArtifactRole? Role { get; init; }
}
public sealed record OpenCodeSupplementImage(Guid Id, long SupplementId, OpenCodeImageInput Image);
