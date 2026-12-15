namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class TaskObservationCursorRecord
{
    public Guid RunId { get; set; }
    public Guid TaskId { get; set; }
    public int LogSequence { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Prompt { get; set; }
    public string? Error { get; set; }
}

public sealed class TaskObservationRecord
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public Guid RunId { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public int ThroughLogSequence { get; set; }
    public long ThroughSupplementId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string StageTitle { get; set; } = string.Empty;
    public DateTimeOffset ObservedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string Status { get; set; } = "Pending";
    public string StateRevision { get; set; } = string.Empty;
    public string ContextJson { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? Variant { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public Guid? ChatId { get; set; }
    public Guid TurnId { get; set; }
    public string? Reply { get; set; }
    public string? Error { get; set; }
}
