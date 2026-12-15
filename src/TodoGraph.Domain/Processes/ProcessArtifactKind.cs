using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProcessArtifactKind
{
    GitLabReviewComment,
    GitLabReviewDecision,
    Worktree,
    WorkingDirectory,
    Markdown,
    Image,
}
