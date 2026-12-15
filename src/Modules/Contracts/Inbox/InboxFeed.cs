using System.Text.Json;

namespace ModuleContracts.Inbox;

// Optional source-specific details are rendered by clients; the Inbox never executes them.
public sealed record InboxFeedItem(string Id, string Kind, string SessionId, string SessionTitle, string ProjectDirectory,
    JsonElement? Permission, JsonElement? Question)
{
    public bool IsDurable { get; init; }
    public Guid? ProjectId { get; init; }
    public Guid? ProjectTaskId { get; init; }
    public Guid? WorkspaceId { get; init; }
    public Guid? ProcessRunId { get; init; }
    public string? TaskTitle { get; init; }
    public string? TaskNumber { get; init; }
    public string? UserPrompt { get; init; }
    public string? ProcessStatus { get; init; }
    public string? ProcessError { get; init; }
    public InboxNotification? Notification { get; init; }
    public InboxSessionCompletion? SessionCompletion { get; init; }
}

public interface IInboxFeedSource
{
    Task<IReadOnlyList<InboxFeedItem>> ListAsync(CancellationToken token);
}

public interface IInboxRequestResponder
{
    Task<bool> ReplyToPermissionAsync(string requestId, string reply, CancellationToken token);
    Task<bool> ReplyToQuestionAsync(string requestId, string[][] answers, CancellationToken token);
    Task<bool> RejectQuestionAsync(string requestId, CancellationToken token);
}

public sealed record InboxPermissionDecision(string Reply);
public sealed record InboxQuestionAnswer(string[][] Answers);

public sealed record RequestInboxAccess(string SessionId, string Action, string[] Resources, string Reason);
public sealed record InboxAccessResult(string SessionId, string RequestId, string Effect);

// A trusted adapter evaluates the native policy. The Inbox cannot grant permissions itself.
public interface IInboxAccessRequests
{
    Task<InboxAccessResult> RequestAsync(RequestInboxAccess request, CancellationToken token);
}
