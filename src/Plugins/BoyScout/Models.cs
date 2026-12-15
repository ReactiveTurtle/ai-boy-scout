using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TodoGraph.BoyScoutPlugin;

internal sealed record Observation(string Id, long Sequence, string Project, string Title, string? Location,
    string ObservationText, string? Impact, string? SuggestedAction, string? DiscoveredDuring, string Status,
    string CreatedAt, string UpdatedAt, List<StatusEvent> History, List<Review> Reviews, JsonObject? Legacy)
{
    // Keep the historical wire name without coupling consumers to a domain object.
    [JsonPropertyName("observation")] public string Text => ObservationText;
    [JsonIgnore] public string Search => string.Join('\n', Id, Title, Location, ObservationText, Impact, SuggestedAction);
}
internal sealed record StatusEvent(string Status, string At);
internal sealed record Review(Guid Id, string State, string Directory, string Model, string Variant, string Context,
    Guid? ChatId, bool Submitted, string? Answer, string? Error, string CreatedAt, string? CompletedAt);
internal sealed record Processing(bool Enabled, long Revision, string? Error, string? DecisionExternalId,
    long? DecisionId, string? DecisionStatus);
internal sealed record Receipt(Guid RequestId, string Digest, JsonObject Result);
internal sealed record ProjectState(int Version, long NextSequence, List<Observation> Items, Processing Processing,
    List<Receipt> Receipts, List<ImportArchive> Imports);
internal sealed record ImportArchive(string SourceId, string SourcePath, JsonObject Tables);
internal sealed record AddObservation(Guid RequestId, string Title, string Observation, string? Location = null,
    string? Impact = null, string? SuggestedAction = null, string? DiscoveredDuring = null, string? Directory = null);
internal sealed record ChangeStatus(Guid RequestId, string Status, string ExpectedUpdatedAt);
internal sealed record ChangeProcessing(Guid RequestId, bool Enabled, long ExpectedRevision);
internal sealed record RetryReview(Guid RequestId, string ExpectedUpdatedAt);
internal sealed record DecisionReply(Guid RequestId, long DecisionId, string OptionId);
internal sealed record ImportRequest(Guid RequestId, string SourceId, string SourcePath, List<ImportedObservation> Items, JsonObject Tables);
internal sealed record ImportedObservation(string Id, long Sequence, string Project, string Title, string Observation,
    string? Location, string? Impact, string? SuggestedAction, string? DiscoveredDuring, string Status, string CreatedAt, string UpdatedAt, JsonObject History);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ProjectState))]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(Review))]
[JsonSerializable(typeof(AddObservation))]
[JsonSerializable(typeof(ChangeStatus))]
[JsonSerializable(typeof(ChangeProcessing))]
[JsonSerializable(typeof(RetryReview))]
[JsonSerializable(typeof(DecisionReply))]
[JsonSerializable(typeof(ImportRequest))]
internal partial class ScoutJson : JsonSerializerContext;
