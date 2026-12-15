namespace TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>A reserved whole-unit interval. Acceptance is a separate receipt for its existing pass.</summary>
public sealed class TaskAnalysisRangeRecord
{
    public long AnalysisId { get; set; }
    public int FileId { get; set; }
    public int Offset { get; set; }
    public int End { get; set; }
    public int TotalCharacters { get; set; }
    public long PassId { get; set; }
    public Guid SnapshotId { get; set; }
    public string SourceSha256 { get; set; } = "";
    public string ProjectionSha256 { get; set; } = "";
}

/// <summary>Commit order is independent of pass identity; no duplicate copy of the model conclusion.</summary>
public sealed class TaskAnalysisReceiptRecord
{
    public long Id { get; set; }
    public long AnalysisId { get; set; }
    public long PassId { get; set; }
    public int Attempt { get; set; }
    public string InputSha256 { get; set; } = "";
    public DateTimeOffset AcceptedAt { get; set; }
}
