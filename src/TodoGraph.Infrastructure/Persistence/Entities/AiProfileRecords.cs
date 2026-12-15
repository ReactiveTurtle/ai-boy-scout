namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectAiDefaultsRecord
{
    public Guid ProjectId { get; set; }
    public string? Model { get; set; }
    public string? Variant { get; set; }
    public long Revision { get; set; }
}

public sealed class PluginAiProfileRecord
{
    public Guid ProjectId { get; set; }
    public string PluginId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string Directory { get; set; } = "";
    public string? Model { get; set; }
    public string? Variant { get; set; }
    public long Revision { get; set; }
}
