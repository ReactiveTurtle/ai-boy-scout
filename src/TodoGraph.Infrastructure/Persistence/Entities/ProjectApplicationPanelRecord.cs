namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectApplicationPanelRecord
{
    public Guid ProjectId { get; set; }
    public long Revision { get; set; }
    public string DefinitionJson { get; set; } = "";
}
