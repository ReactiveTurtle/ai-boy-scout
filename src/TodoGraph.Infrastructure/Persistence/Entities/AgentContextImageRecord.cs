namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class AgentContextImageRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long? TaskSupplementId { get; set; }
    public long? TaskAnalysisId { get; set; }
    public Guid? ArtifactCommentId { get; set; }
    public int Position { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Content { get; set; }
}
