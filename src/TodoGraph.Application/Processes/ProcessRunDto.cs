using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Processes;

public sealed record ProcessRunDto(
    Guid Id,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] Guid ProjectTaskId,
    Guid ProcessId,
    string ProcessName,
    ProcessRunStatus Status,
    Guid? CurrentBlockId,
    Guid? CurrentStageId,
    Guid? CurrentStageExecutionId,
    Guid? CurrentArtifactId,
    string? CurrentUserPrompt,
    string? PendingUserResponse,
    string? Error,
    string? Title,
    string Description,
    string? GitLabMergeRequestUrl,
    string? CurrentGitLabDiscussionId,
    int? CurrentGitLabDiscussionThroughSequence,
    IReadOnlyList<ProcessRunStageExecutionDto> StageExecutions,
    IReadOnlyList<ProcessRunLogEntryDto> TaskLog,
    IReadOnlyList<ProcessArtifactDto> Artifacts,
    IReadOnlyList<ProcessRunStageDto> Stages)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WorkspaceId { get; init; }
    public IReadOnlyList<ProcessStageRule> CurrentStageRules { get; init; } = [];
    public TodoGraph.Domain.RuleReviews.RunProjectStageRules? ProjectStageRules { get; init; }
    public bool HasProcessChanges { get; init; }
    public int? DefinitionRevision { get; init; }
    public string? ExecutionStateRevision { get; init; }
    public ProcessRunTargetVersionDto? RefreshTargetVersion { get; init; }
    public ProcessRefreshOperationDto? Refresh { get; init; }
    public bool CanRequestStageResult { get; init; }
    public bool CanChangeStageModel { get; init; }
    public string? CurrentStageModel { get; init; }
    public string? CurrentStageVariant { get; init; }
    public int? CurrentStageResumeLogSequence { get; init; }
    public string? WorkingDirectory { get; init; }
    public Guid? PendingInteractionId { get; init; }
    public string? CurrentWaitRequestId { get; init; }
    public string? CurrentStageCompletionCriteria { get; init; }
    public ProcessStageWorkflow? CurrentStageWorkflow { get; init; }
    public string? CurrentStagePhase { get; init; }
    public StageInboxForm? CurrentInboxForm { get; init; }
    public bool IsWaitingForRoute { get; init; }

    public static ProcessRunDto From(Guid projectTaskId, IProcessWorkContext task, ProcessRun run)
    {
        var stages = run.Snapshot.Blocks
            .OrderBy(block => block.Position)
            .SelectMany(block => block.Stages.OrderBy(stage => stage.Position).Select(stage =>
            {
                var position = $"{block.Position + 1}.{stage.Position + 1}";
                var snapshot = run.Snapshot.StageSnapshots.Single(item => item.Hash == stage.StageHash);
                var title = snapshot.Title;
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = snapshot.Instructions.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? $"Этап {position}";
                    var sentenceEnd = title.IndexOf(". ", StringComparison.Ordinal);
                    if (sentenceEnd > 0) title = title[..sentenceEnd];
                    if (title.Length > 120) title = title[..117] + "…";
                }
                return new ProcessRunStageDto(stage.StageId, position, title);
            }))
            .ToArray();
        var stageExecutions = run.StageExecutions
            .OrderBy(execution => execution.Sequence)
            .Select(execution =>
            {
                var stagePosition = run.Snapshot.Blocks
                    .SelectMany(block => block.Stages.Select(stage => (block.Position, Stage: stage)))
                    .Single(item => item.Stage.StageId == execution.StageId);
                return new ProcessRunStageExecutionDto(
                    execution.Id,
                    execution.BlockId,
                    execution.StageId,
                    $"{stagePosition.Position + 1}.{stagePosition.Stage.Position + 1}",
                    stages.Single(stage => stage.StageId == execution.StageId).Title,
                    execution.Sequence,
                    execution.ExecutionNumber,
                    execution.OpenCodeChat?.ChatUrl) { Timing = execution.Timing };
            })
            .ToArray();
        var taskLog = run.TaskLog
            .OrderBy(entry => entry.Sequence)
            .Select(entry => new ProcessRunLogEntryDto(
                entry.Sequence,
                entry.StageExecutionId,
                entry.StageId,
                entry.ExecutionNumber,
                entry.Kind.ToString(),
                entry.Text))
            .ToArray();
        var artifacts = run.Artifacts
            .OrderBy(artifact => artifact.CreatedAt)
            .ThenBy(artifact => artifact.Kind)
            .Select(artifact => new ProcessArtifactDto(
                artifact.Id,
                artifact.Kind,
                artifact.Name,
                artifact.ContentType,
                artifact.Kind == ProcessArtifactKind.Image ? string.Empty : artifact.Content,
                artifact.SourceSystem,
                artifact.SourceId,
                artifact.SourceGroupId,
                artifact.AuthorUserId,
                artifact.StageExecutionId,
                artifact.SourceArtifactId,
                artifact.Status,
                artifact.CreatedAt,
                artifact.CompletedAt) { DocumentType = artifact.DocumentType, ReviewDetails = artifact.ReviewDetails, Role = artifact.Role })
            .ToArray();

        return new ProcessRunDto(
            run.Id,
            task is RepositoryWorkspace ? Guid.Empty : projectTaskId,
            run.Snapshot.ProcessId,
            run.Snapshot.Name,
            run.Status,
            run.CurrentBlockId,
            run.CurrentStageId,
            run.CurrentStageExecutionId,
            run.CurrentArtifactId,
            run.CurrentUserPrompt,
            run.PendingUserResponse,
            run.Error,
            task.Title,
            task.Description,
            task.GitLabMergeRequestUrl,
            run.CurrentGitLabDiscussionId,
            run.CurrentGitLabDiscussionThroughSequence,
            stageExecutions,
            taskLog,
            artifacts,
            stages) { WorkspaceId = task is RepositoryWorkspace ? task.Id : null, DefinitionRevision = run.Snapshot.DefinitionRevision,
                  ExecutionStateRevision = run.RecoveryStateRevision(),
                   WorkingDirectory = run.WorkingDirectory, PendingInteractionId = run.PendingInteractionId,
                 CanRequestStageResult = run.CanRequestStageResult, CurrentStageResumeLogSequence = run.CurrentStageResumeLogSequence,
                 CanChangeStageModel = run.CanChangeStageModel, CurrentStageModel = run.CurrentStageSnapshot?.Model,
                 CurrentStageVariant = run.CurrentStageSnapshot?.Variant,
                 CurrentStageCompletionCriteria = run.CurrentStageSnapshot?.CompletionCriteria,
                   CurrentStageWorkflow = run.CurrentStageSnapshot?.Workflow, CurrentStagePhase = run.PendingAfterTransition is null ? null : "After",
                   CurrentInboxForm = run.CurrentInboxForm, CurrentStageRules = run.CurrentStageSnapshot?.Rules ?? [],
                   ProjectStageRules = run.ProjectStageRules, IsWaitingForRoute = run.IsWaitingForRoute };
    }
}

public sealed record ProcessRunStageDto(Guid StageId, string Position, string Title);
public sealed record ProcessRunTargetVersionDto(Guid ProcessId, string ProcessName, int DefinitionRevision);

public sealed record ProcessRunStageExecutionDto(
    Guid ExecutionId,
    Guid BlockId,
    Guid StageId,
    string StagePosition,
    string? StageTitle,
    int Sequence,
    int ExecutionNumber,
    string? ChatUrl)
{
    public ProcessStageTiming? Timing { get; init; }
}

public sealed record ProcessRunLogEntryDto(
    int Sequence,
    Guid StageExecutionId,
    Guid StageId,
    int ExecutionNumber,
    string Kind,
    string Text);

public sealed record ProcessArtifactDto(
    Guid Id,
    ProcessArtifactKind Kind,
    string Name,
    string ContentType,
    string Content,
    string? SourceSystem,
    string? SourceId,
    string? SourceGroupId,
    long? AuthorUserId,
    Guid? StageExecutionId,
    Guid? SourceArtifactId,
    ProcessArtifactStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt)
{
    public ArtifactRole? Role { get; init; }
    public ArtifactDocumentType? DocumentType { get; init; }
    public ReviewArtifactDetails? ReviewDetails { get; init; }
}
