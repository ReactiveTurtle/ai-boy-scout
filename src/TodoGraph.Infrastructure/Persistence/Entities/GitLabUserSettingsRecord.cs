namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class GitLabUserSettingsRecord
{
    public int Id { get; set; }
    public long? UserId { get; set; }
}
