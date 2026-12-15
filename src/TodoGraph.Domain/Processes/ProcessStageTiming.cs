using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProcessStageTimingState { Paused, Processing, Waiting, Finished }

/// <summary>Durable totals through UpdatedAt, followed by at most one running interval.</summary>
public sealed record ProcessStageTiming(
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    long ProcessingMilliseconds,
    long WaitingMilliseconds,
    ProcessStageTimingState State);
