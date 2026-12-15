using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

/// <summary>A published result; Markdown revisions reference the exact prior immutable artifact.</summary>
public sealed record ProcessArtifactResult(string Name, string Markdown, Guid? ReplacesArtifactId = null)
{
    public ArtifactDocumentType? DocumentType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ArtifactRole? Role { get; init; }
    public IReadOnlyList<ReviewCommentResponse> ReviewResponses { get; init; } = [];
    [JsonIgnore]
    public ArtifactImage? Image { get; init; }
}
