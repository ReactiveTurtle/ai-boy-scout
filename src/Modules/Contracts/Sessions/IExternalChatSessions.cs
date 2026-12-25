using System.Text.Json.Nodes;
using ModuleContracts.Inbox;

namespace ModuleContracts.Sessions;

/// <summary>Explicit links to existing user sessions. Not managed workflow chats or a native transport.
/// Isolated host bridges bind consumer to the actual caller. Every operation rechecks project/worktree access.</summary>
public interface IExternalChatSessions
{
    /// <summary>Read-only exact existing-link lookup. Never attaches, selects, creates or prompts a session.</summary>
    Task<ExternalChatLinkLookup> FindExistingAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token) =>
        Task.FromException<ExternalChatLinkLookup>(new NotSupportedException("external-chat-existing-link-v1 is not supported by this host."));
    /// <summary>Read-only preparation for ONE separately approved child of known NotSent, with every original step integrity-checked NotSent. Never creates an intent.</summary>
    Task<ExternalInputWakeRetryCheck> CheckInputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) =>
        Task.FromException<ExternalInputWakeRetryCheck>(new NotSupportedException("external-chat-input-wake-retry-v1 is not supported by this host."));
    /// <summary>ONE addressed child attempt; preserves the original NotSent. Audit reference is not authorization. Unknown/partial effects never admitted.</summary>
    Task<ExternalInputWakeRetry> RetryInputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRetryRequest request, CancellationToken token) =>
        Task.FromException<ExternalInputWakeRetry>(new NotSupportedException("external-chat-input-wake-retry-v1 is not supported by this host."));
    /// <summary>Pure original child journal GET, never a native probe, retry, or implicit success from absence.</summary>
    Task<ExternalInputWakeRetry> InputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) =>
        Task.FromException<ExternalInputWakeRetry>(new NotSupportedException("external-chat-input-wake-retry-v1 is not supported by this host."));
    /// <summary>Bounded pending input inspection. Does not deliver, change or start anything.</summary>
    Task<ExternalQueuedInputs> QueuedInputsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) =>
        Task.FromException<ExternalQueuedInputs>(new NotSupportedException("external-chat-queued-input-v1 is not supported by this host."));
    /// <summary>One addressed wake of an existing input, not a new prompt. Duplicate calls only return the original journal.</summary>
    Task<ExternalInputWake> WakeInputAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRequest request, CancellationToken token) =>
        Task.FromException<ExternalInputWake>(new NotSupportedException("external-chat-queued-input-v1 is not supported by this host."));
    /// <summary>Pure original journal GET; Unknown is never retried or inferred successful from absence.</summary>
    Task<ExternalInputWake> InputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token) =>
        Task.FromException<ExternalInputWake>(new NotSupportedException("external-chat-queued-input-v1 is not supported by this host."));
    /// <summary>Read-only fixed-profile comparison, NOT session facts/Ready/admission. No raw OpenAPI or native fallback.</summary>
    Task<ExternalChatContractInspection> InspectWorkTurnContractAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) =>
        Task.FromException<ExternalChatContractInspection>(new NotSupportedException("external-chat-contract-inspection-v1 is not supported by this host."));
    /// <summary>One conditional FIRST submission, never a retry. Expected IDs are conditions, not caller attestation.</summary>
    Task<ExternalContinuationReceipt> SubmitContinuationAsync(string consumer, Guid projectId, Guid linkId, ExternalContinuationRequest request, CancellationToken token) =>
        Task.FromException<ExternalContinuationReceipt>(new NotSupportedException("external-chat-conditional-continuation-v1 is not supported by this host."));
    /// <summary>Pure original receipt observation. No journal writes, prompts, legacy Check or AInbox.</summary>
    Task<ExternalContinuationReceipt> ObserveContinuationAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token) =>
        Task.FromException<ExternalContinuationReceipt>(new NotSupportedException("external-chat-conditional-continuation-v1 is not supported by this host."));
    /// <summary>Read-only latest end-boundary and pending observations, not task completion, admission or a send precondition.</summary>
    Task<ExternalChatWorkTurnFacts> WorkTurnFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) =>
        Task.FromException<ExternalChatWorkTurnFacts>(new NotSupportedException("external-chat-workturn-facts-v1 is not supported by this host."));
    /// <summary>Read-only, existing-link snapshot. Incomplete/Unknown is never evidence for admission or retry.</summary>
    Task<ExternalChatPendingFacts> PendingFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) =>
        Task.FromException<ExternalChatPendingFacts>(new NotSupportedException("external-chat-pending-facts-v1 is not supported by this host."));
    Task<ExternalChatPreview> PreviewAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token);
    Task<ExternalChatLink> AttachAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token);
    Task<ExternalChatLink> ReadAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token);
    Task<ExternalChatMessages> MessagesAsync(string consumer, Guid projectId, Guid linkId, string? cursor, CancellationToken token);
    Task<ExternalChatSend> SendAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, string text, CancellationToken token);
    Task<ExternalChatSend?> CheckAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token);
    Task<ExternalChatSend> DecideAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, long decisionId, string option, CancellationToken token);
    Task<IReadOnlyList<InboxNativePermission>> PermissionsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token);
    Task<InboxNativePermission> ReplyPermissionAsync(string consumer, Guid projectId, Guid linkId, long id, string decision, CancellationToken token);
}

public sealed record ExternalChatPreview(string SessionId, string Title, string Directory, string? Model, string State)
{
    /// <summary>OpenCode location.directory, not the cwd of every tool. Directory remains the selected UI worktree.
    /// Both roots must be accessible worktrees of the requested project; neither is moved or permission-expanded.</summary>
    public string? NativeDirectory { get; init; }
}
public sealed record ExternalChatLink(Guid LinkId, Guid ProjectId, ExternalChatPreview Session, DateTimeOffset ObservedAt);
public sealed record ExternalChatLinkLookup(Guid ProjectId, string Directory, string SessionId, Guid? LinkId, DateTimeOffset ObservedAt)
{
    public string Contract => "external-chat-existing-link-v1";
}
public sealed record ExternalChatMessages(Guid LinkId, JsonArray Messages, string? NextCursor, DateTimeOffset ObservedAt);
public sealed record ExternalQueuedInput(string Id, string Kind, string Delivery, double Created, string Fingerprint, string Preview, bool PreviewTruncated);
public sealed record ExternalQueuedInputs(Guid ProjectId, Guid LinkId, string SessionId, string Directory, string NativeState,
    string Revision, ExternalTerminalBoundary Terminal, IReadOnlyList<ExternalQueuedInput> Items, DateTimeOffset ObservedAt)
{
    public string Contract => "external-chat-queued-input-v1";
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ExternalInputWakeRequest(string ExpectedRevision);
public sealed record ExternalInputWake(Guid ProjectId, Guid LinkId, string SessionId, string InputId, string Revision, string State, string Code, DateTimeOffset ObservedAt)
{
    public string Contract => "external-chat-input-wake-v1";
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ExternalInputWakeRetryRequest(string ExpectedOriginal, string ExpectedRevision, string ApprovalReference);
public sealed record ExternalInputWakeRetryCheck(string ExpectedOriginal, string ExpectedRevision, bool Ready, string Code, DateTimeOffset ObservedAt)
{
    public string Contract => "external-chat-input-wake-retry-v1";
}
public sealed record ExternalInputWakeRetry(ExternalInputWake Original, ExternalInputWake Attempt, string ApprovalReference)
{
    public string Contract => "external-chat-input-wake-retry-v1";
}
public sealed record ExternalChatSend(Guid RequestId, Guid LinkId, string Text, string State, string? Error, long? DecisionId, bool DecisionUndelivered);

/// <summary>Detached presence only; diagnostic codes never contain native request content.</summary>
public sealed record ExternalPendingSource(string State, bool? Pending, DateTimeOffset? ObservedAt, string Code)
{
    public static ExternalPendingSource Unavailable(string code) => new("Unavailable", null, null, code);
    public static ExternalPendingSource NotSupported() => new("NotSupported", null, null, "ContractNotSupported");
}
/// <summary>SourcesIncomplete means Complete=false/Pending=null. Re-read before any separately authorized action.</summary>
public sealed record ExternalChatPendingFacts(Guid ProjectId, Guid LinkId, string? SessionId, string? ConfirmedDirectory,
    string NativeState, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
    ExternalPendingSource Questions, ExternalPendingSource Permissions, ExternalPendingSource QueuedInput,
    bool Complete, bool? Pending, string Code)
{
    public string Contract => "external-chat-pending-facts-v1";
}

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ExternalContinuationRequest(Guid RequestId, string Text, string ExpectedIdleId, string ExpectedAssistantId);
/// <summary>Sent means exact original input acceptance witnessed, NOT processed/job complete/Ready. Unknown always MayExecute.</summary>
public sealed record ExternalContinuationReceipt(Guid ProjectId, Guid LinkId, string? SessionId, Guid RequestId, string? NativeMessageId,
    string? ExpectedIdleId, string? ExpectedAssistantId, string? PayloadFingerprint, string State, string Code, bool MayExecute,
    DateTimeOffset ObservedAt, string ProofSource)
{
    public string Contract => "external-chat-conditional-continuation-v1";
}

/// <summary>Native millisecond timestamps and detached IDs only. Idle ID is a boundary witness, not a user/task/command receipt.</summary>
public sealed record ExternalTerminalBoundary(string State, string Code, string? LatestIdleId, double? IdleCreated, string? Outcome,
    string? PrecedingAssistantId, double? AssistantCompleted, string? Finish, DateTimeOffset? ObservedAt)
{
    public static ExternalTerminalBoundary Unknown(string code) => new("Unknown", code, null, null, null, null, null, null, null);
    public static ExternalTerminalBoundary NotSupported() => new("NotSupported", "TerminalContractNotSupported", null, null, null, null, null, null, null);
}
/// <summary>Complete means consistent recognized observations, NEVER Ready/canResume/jobDone. Re-read before any separately authorized action.</summary>
public sealed record ExternalChatWorkTurnFacts(ExternalChatPendingFacts Pending, ExternalTerminalBoundary Terminal)
{
    public string Contract => "external-chat-workturn-facts-v1";
    public bool Complete => Pending.Complete && Terminal.State == "Observed";
}

/// <summary>Global source-contract metadata read through an authorized existing link. Not native session identity or admission.</summary>
public sealed record ExternalChatContractInspection(Guid ProjectId, Guid LinkId, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
    ExternalContractProfileInspection Profile)
{
    public string Contract => "external-chat-contract-inspection-v1";
}
/// <summary>Complete means all fixed comparison groups were evaluated, even if they ALL mismatch. Never Ready/compatible.</summary>
public sealed record ExternalContractProfileInspection(string Coverage, string Code, string? SourceVersion, string ExpectedProfile,
    int ComparedChecks, IReadOnlyList<ExternalContractMismatch> Mismatches, ExternalContractDescriptions? Descriptions)
{
    /// <summary>Optional bounded projection of six fixed mismatched nodes. Null means old provider, NOT no differences.
    /// Values are untrusted metadata, never a supported profile, session facts or admission.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ExternalContractNodeDetails? NodeDetails { get; init; }
    public const string ProfileId = "opencode-v2-public-20261221";
    public static ExternalContractProfileInspection Incomplete(string code) => new("Incomplete", code, null, ProfileId, 0, [], null);
}
public sealed record ExternalContractMismatch(string Scope, string Path, string Code);
/// <summary>Only these two bounded OpenAPI annotation strings. Untrusted DATA, not agent instructions or native session content.</summary>
public sealed record ExternalContractDescriptions(string? Inbox, string? Messages);

/// <summary>Coverage applies ONLY to selected mismatched nodes, not all OpenAPI or native compatibility.</summary>
public sealed record ExternalContractNodeDetails(IReadOnlyList<ExternalContractNodeInspection> Nodes)
{
    public string Contract => "external-chat-contract-node-details-v1";
    public string Coverage => Nodes.All(node => node.Coverage == "Complete") ? "Complete" : "Incomplete";
}
/// <summary>Detached bounded schema/parameter projections, not raw OpenAPI. Omission forbids a complete/kind assertion.</summary>
public sealed record ExternalContractNodeInspection(string Path, string Coverage, string Code, string DifferenceKind,
    System.Text.Json.JsonElement? Expected, System.Text.Json.JsonElement? Actual, int OmittedFields);
