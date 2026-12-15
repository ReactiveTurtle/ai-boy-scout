using System.Text.Json.Serialization;

namespace TodoGraph.Application.GitLab;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitLabReviewEntryKind
{
    ReviewerComment,
    UserReply,
    OpenCodeDecision,
    ProcessingError,
}
