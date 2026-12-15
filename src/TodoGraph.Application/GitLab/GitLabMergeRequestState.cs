using System.Text.Json.Serialization;

namespace TodoGraph.Application.GitLab;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitLabMergeRequestState
{
    Opened,
    Merged,
    Closed,
}
