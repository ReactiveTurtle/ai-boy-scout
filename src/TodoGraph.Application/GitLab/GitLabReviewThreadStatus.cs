using System.Text.Json.Serialization;

namespace TodoGraph.Application.GitLab;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitLabReviewThreadStatus
{
    New,
    Processing,
    WaitingForUserReply,
    WaitingForGitLabResolution,
    Resolved,
    Error,
}
