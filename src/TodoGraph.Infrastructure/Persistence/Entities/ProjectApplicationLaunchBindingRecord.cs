namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectApplicationLaunchBindingRecord
{
    public Guid ProjectId { get; set; }
    public string PluginId { get; set; } = string.Empty;
    public long Revision { get; set; }
    public string? WorktreeGuardContract { get; set; }
    public string? WorktreeGuardRepository { get; set; }
}
