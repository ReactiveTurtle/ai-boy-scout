using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TodoGraph.Api.Materials;

public sealed record MaterialSessionLink(string SessionId, string Role, Guid? RunId, Guid? ExecutionId, long? OperationId);
public sealed record MaterialSession(string SessionId, string Status, string? ParentId, string? Directory,
    JsonObject? Metadata, IReadOnlyList<MaterialSessionLink> Links, string ChildrenStatus, Guid? SnapshotId = null);
public sealed record MaterialGap(string Source, string Status, string Reason);
public sealed record MaterialCatalog(IReadOnlyList<MaterialSession> Sessions, IReadOnlyList<MaterialGap> Gaps);
public sealed record TaskMaterialsDocument(Guid ProjectId, Guid TaskId, Guid? CurrentRunId,
    string? CurrentStatus, DateTimeOffset? CompletedAt, JsonObject Data, IReadOnlyList<MaterialSessionLink> Roots,
    IReadOnlyList<string> Directories);
public sealed record MaterialSnapshotRequest(string Profile = "analysis");
public sealed record MaterialFile(string Path, long Bytes, string Sha256);
public sealed record MaterialSnapshot(Guid Id, Guid ProjectId, Guid TaskId, Guid? RunId, string Profile,
    string Status, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, bool Automatic,
    IReadOnlyList<MaterialFile> Files, IReadOnlyList<MaterialGap> Gaps, long? ArchiveBytes = null, string? ArchiveSha256 = null);
public sealed record MaterialsSettings(int ArchiveAfterDays);

internal static class MaterialsJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
    public static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value, Options)!;
    public static string? Text(JsonNode? node, string key) => node?[key]?.GetValue<string>();
    public static bool ValidSession(string id) => id.StartsWith("ses", StringComparison.Ordinal) &&
        id.Length <= 128 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
