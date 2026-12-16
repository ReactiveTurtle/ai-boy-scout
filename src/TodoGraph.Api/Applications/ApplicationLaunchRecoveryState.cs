namespace TodoGraph.Api.Applications;

/// <summary>Host-owned recovery assessment of the original journal row, not a native process registry or permission.</summary>
public sealed record ApplicationLaunchRecoveryState(Guid DecisionId, string Repository, string State, string Message,
    string? Fingerprint = null, string? ProviderVersion = null, long? InboxId = null, string? Choice = null,
    string? DeliveryError = null, bool ResolutionPending = false, DateTimeOffset? CheckedAt = null,
    string? RequestMessage = null, IReadOnlyList<ApplicationLaunchRecoveryHistory>? PreviousDecisions = null);

public sealed record ApplicationLaunchRecoveryHistory(Guid DecisionId, long? InboxId, string State);

public sealed record ApplicationLaunchRecoveryView(Guid OperationId, long Revision, string Component, string Directory,
    string PluginId, bool CanCheck, ApplicationLaunchRecoveryState? Recovery);

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CheckApplicationLaunchRecovery(Guid RequestId, long ExpectedRevision);

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ReplyApplicationLaunchRecovery(Guid DecisionId, long ExpectedRevision, string OptionId);
