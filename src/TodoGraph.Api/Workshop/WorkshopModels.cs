using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModuleContracts.Plugins;

namespace TodoGraph.Api.Workshop;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateWorkshop(Guid RequestId, string Target, string Mode, string PluginPath, string PluginId, string Name, string Description);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateWorkshopChat(Guid RequestId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkshopMessage(Guid RequestId, string Text, string Model, string? Variant)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkshopImage[]? Images { get; init; }
}
public sealed record WorkshopImage(string Name, string ContentType, int Bytes, string Sha256);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkshopControl(Guid RequestId, long AssignmentId, string Action, int ExpectedRevision);
public sealed record WorkshopInfo(Guid Id, Guid ProjectId, string Directory, CreateWorkshop Definition, DateTimeOffset CreatedAt);
public sealed record WorkshopTurn(WorkshopMessage Input, ApprovedPluginAssignment Assignment, long? AssignmentId, string? Rejection = null);
public sealed record WorkshopRecord(WorkshopInfo Workshop, IReadOnlyList<WorkshopTurn> Turns)
{ public IReadOnlyList<string> TargetOwnerIds { get; init; } = []; }
public sealed record WorkshopTurnView(WorkshopMessage Input, JsonObject? Execution, string? Rejection, IReadOnlyList<WorkshopVerificationReport> Checks)
{ public IReadOnlyList<WorkshopBuildWriteReport> Integrations { get; init; } = []; }
public sealed record WorkshopView(WorkshopInfo Workshop, IReadOnlyList<WorkshopTurnView> Turns, bool SendingUnconfirmed);
public sealed record WorkshopChat(Guid Id, Guid ProjectId, string Directory, string Title, DateTimeOffset CreatedAt, string? Status);
public sealed record WorkshopChatView(WorkshopChat Chat, IReadOnlyList<WorkshopTurnView> Turns, bool SendingUnconfirmed);
public sealed class WorkshopNotAdmittedException(string message) : InvalidOperationException(message);
