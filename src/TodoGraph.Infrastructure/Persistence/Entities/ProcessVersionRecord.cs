namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProcessVersionRecord
{
    public Guid ProcessId { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Origin { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string SourceText { get; set; } = string.Empty;
    public string? SessionId { get; set; }
}
