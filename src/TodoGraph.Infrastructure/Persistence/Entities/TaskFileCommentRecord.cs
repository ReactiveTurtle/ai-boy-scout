namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class TaskFileCommentRecord
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public string Text { get; set; } = "";
    public string TargetJson { get; set; } = "";
    public string? Patch { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
