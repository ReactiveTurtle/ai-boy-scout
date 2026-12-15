using System.Text.Json;

namespace TodoGraph.Api.OpenCode;

public sealed record OpenCodeInboxItem(
    string Id,
    string Kind,
    string SessionId,
    string SessionTitle,
    string ProjectDirectory,
    OpenCodePermissionRequest? Permission,
    OpenCodeQuestionRequest? Question)
{
    public bool IsDurable { get; init; }
    public Guid? ProjectId { get; init; }
    public Guid? ProjectTaskId { get; init; }
    public Guid? WorkspaceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? WorkOwnerId => WorkspaceId ?? ProjectTaskId;
    public Guid? ProcessRunId { get; init; }
    public string? TaskTitle { get; init; }
    public string? TaskNumber { get; init; }
    public string? UserPrompt { get; init; }
    public string? ProcessStatus { get; init; }
    public string? ProcessError { get; init; }
}

public sealed record OpenCodePermissionRequest(
    string Id,
    string SessionID,
    string Permission,
    string[] Patterns,
    JsonElement Metadata,
    string[] Always,
    OpenCodeToolCall Tool);

public sealed record OpenCodeQuestionRequest(
    string Id,
    string SessionID,
    OpenCodeQuestion[] Questions,
    OpenCodeToolCall? Tool);

public sealed record OpenCodeQuestion(
    string Question,
    string Header,
    OpenCodeQuestionOption[] Options,
    bool Multiple = false,
    bool Custom = true);

public sealed record OpenCodeQuestionOption(string Label, string Description);

public sealed record OpenCodeToolCall(string MessageID, string CallID);

public sealed record OpenCodeSessionDetails(string Id, string Title, string Directory);

public sealed record OpenCodeProjectReference(string Id, string Worktree, string[]? Sandboxes);
