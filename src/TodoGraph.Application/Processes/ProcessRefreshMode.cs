using System.Text.Json.Serialization;

namespace TodoGraph.Application.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProcessRefreshMode
{
    MatchingStage,
    Ai,
}
