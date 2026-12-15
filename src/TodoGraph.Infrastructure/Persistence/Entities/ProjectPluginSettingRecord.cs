namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectPluginSettingRecord
{
    public Guid ProjectId { get; set; }
    public string PluginId { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}
