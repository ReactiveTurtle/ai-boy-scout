using System.Text.Json.Nodes;

namespace ModuleContracts.Plugins;

/// <summary>Host-only bridge for an explicit bounded user action in a trusted plugin, not a model tool or permission grant.</summary>
public interface IPluginApprovedAssignments
{
    Task<Guid?> CurrentRunAsync(Guid projectId, string directory, CancellationToken token);
    Task<JsonObject> QueueAsync(Guid projectId, ApprovedPluginAssignment request, CancellationToken token);
    Task<JsonObject> ReadAsync(Guid projectId, string pluginId, long assignmentId, CancellationToken token);
    Task<JsonObject> ControlAsync(Guid projectId, string pluginId, long assignmentId, Guid requestId, string action, int expectedRevision, CancellationToken token);
}

public sealed record ApprovedPluginAssignment(Guid RequestId, string PluginId, string Directory, Guid? ExpectedRunId,
    string Model, string? Variant, string UserText, string Instruction, JsonObject Context);

/// <summary>Plugin-owned guard, called before admission and every new native submission; after submission only durable authority/scope is checked.
/// isolated-v1 requires exports=["assignment-guard"] and exactly one ordinary scoped registration in private DI.
/// The host owns the root proxy and generation lease through scope disposal; no service instance escapes to root.</summary>
public interface IPluginAssignmentGuard
{
    /// <summary>Must match the declaring manifest ID, not a caller-controlled owner.</summary>
    string PluginId { get; }
    /// <summary>Stable nonempty consent/instruction text, at most 64 KiB UTF-8 for an isolated export.</summary>
    string Contract { get; }
    Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token);
}
