using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

// Semantic role, independent of file kind, document purpose, author and acceptance.
[JsonConverter(typeof(JsonStringEnumConverter<ArtifactRole>))]
public enum ArtifactRole { Reference, Result, Material }
