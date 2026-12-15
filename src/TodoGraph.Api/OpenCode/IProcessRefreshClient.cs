using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed record ProcessRefreshInput(string ProjectName, string ProjectDirectory,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] Guid ProjectTaskId,
    string? TaskNumber, string InitialDescription, string? ParentBranch, string? WorktreePath, string? WorktreeBranch,
    ProcessRunDto PreviousState, ProcessSnapshot PreviousDefinition, ProcessSnapshot UpdatedDefinition,
    TaskTimelineContextDto History, string Model, string? Variant)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WorkspaceId { get; init; }
}

public sealed record ProcessRefreshDecision(Guid StageId, string CompletedWork, string RemainingWork, string Reason, string SessionId)
{
    public void Validate(ProcessSnapshot target)
    {
        if (StageId == Guid.Empty || !target.Blocks.SelectMany(block => block.Stages).Any(stage => stage.StageId == StageId) ||
            new[] { CompletedWork, RemainingWork, Reason, SessionId }.Any(string.IsNullOrWhiteSpace) ||
            new[] { CompletedWork, RemainingWork, Reason }.Any(text => text.Length > 8000))
            throw new InvalidOperationException("ИИ вернул некорректный этап или объяснение переноса. Новый запуск не создан.");
    }

    public string Explanation => $"Выполнено:\n{CompletedWork}\n\nОсталось:\n{RemainingWork}\n\nПочему выбран этот этап:\n{Reason}";
}

public interface IProcessRefreshClient
{
    Task<SavedProcessRefreshInput?> ReadOriginalInputAsync(string sessionId, CancellationToken cancellationToken);
    Task<ProcessRefreshDecision> EvaluateAsync(ProcessRefreshAssessment request,
        Func<OpenCodeChatReference, Task> sessionCreated, Func<string, Task> messageSelected,
        Func<ProcessRefreshProgressDto, Task> progressChanged, CancellationToken cancellationToken);
}

public sealed record SavedProcessRefreshInput(string InputJson, string MessageId);
public sealed record ProcessRefreshAssessment(long OperationId, Guid TaskId, Guid RunId, string InputJson,
    ProcessSnapshot Target, string? SessionId, string? MessageId, int ResumeCount)
{
    public ProcessRefreshProgressDto? Progress { get; init; }
}
public sealed class ProcessRefreshInterruptedException(string message) : InvalidOperationException(message);
