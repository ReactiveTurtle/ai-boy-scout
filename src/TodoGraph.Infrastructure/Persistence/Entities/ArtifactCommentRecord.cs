namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ArtifactCommentRecord
{
    public Guid Id { get; set; }
    public Guid ProcessRunId { get; set; }
    public Guid ArtifactId { get; set; }
    public string Text { get; set; } = string.Empty;
    public int? StartLine { get; set; }
    public int? EndLine { get; set; }
    public string? QuotedText { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
