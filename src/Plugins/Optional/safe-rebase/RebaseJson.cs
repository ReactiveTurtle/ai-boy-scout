using System.Text.Json.Serialization;
using ModuleContracts.Plugins;

namespace TodoGraph.SafeRebase;

// Generation-local metadata; no plugin DTO is inferred by the host HTTP serializer.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(List<RebaseOperation>))]
[JsonSerializable(typeof(RebaseOperation[]))]
[JsonSerializable(typeof(RebaseSnapshot))]
[JsonSerializable(typeof(RebasePlan))]
[JsonSerializable(typeof(PlanInput))]
[JsonSerializable(typeof(Confirmation))]
[JsonSerializable(typeof(ControlInput))]
[JsonSerializable(typeof(CheckReport))]
[JsonSerializable(typeof(InboxReplyInput))]
[JsonSerializable(typeof(ApprovedPluginAssignment))]
[JsonSerializable(typeof(PlanningContext))]
[JsonSerializable(typeof(ConflictContext))]
[JsonSerializable(typeof(RebaseFinalEvidence))]
[JsonSerializable(typeof(SourceCheckResult))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
[JsonSerializable(typeof(string[]))]
internal partial class RebaseJson : JsonSerializerContext;

public sealed record PlanningContext(string Request, string? Conversation, RebaseSnapshot? Snapshot);
public sealed record ConflictContext(Guid OperationId, string Directory, string OriginalHead,
    string Branch, RebasePlan? Plan, string? BackupRef, string Commit, string[] Paths, string Fingerprint);
public sealed record RebaseFinalEvidence(string Head, string RangeDiff, string Before, string After,
    bool TrackingUnchanged, bool Pushed, string ChecksRequired);
public sealed record SourceCheckResult(string Status, string[] Checks, string Scope, bool GitExecuted, bool SessionsExecuted);

// Exactly one ordinary scoped export, with the existing consent contract unchanged.
public sealed class RebaseAssignmentGuard(RebaseWorkflow workflow) : IPluginAssignmentGuard
{
    public string PluginId => workflow.PluginId;
    public string Contract => workflow.Contract;
    public Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token) =>
        workflow.ValidateAsync(projectId, request, beforeSubmission, token);
}
