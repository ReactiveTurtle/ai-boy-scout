namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class RepositoryWorkspaceCommandRecord
{
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Kind { get; set; } = "";
    public string Payload { get; set; } = "";
    public string Receipt { get; set; } = "";
}
