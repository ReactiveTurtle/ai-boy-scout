using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class RepositoryWorkspaceConfiguration : IEntityTypeConfiguration<RepositoryWorkspace>
{
    public void Configure(EntityTypeBuilder<RepositoryWorkspace> row)
    {
        row.ToTable("repository_workspaces"); row.HasKey(x => x.Id);
        row.HasIndex(x => new { x.ProjectId, x.Scope }).IsUnique();
        row.Property(x => x.Revision).IsConcurrencyToken();
        row.Property(x => x.WorktreePath).IsRequired();
        row.Ignore(x => x.CurrentProcessRun); row.Ignore(x => x.Images);
        row.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RepositoryWorkspaceCommandConfiguration : IEntityTypeConfiguration<TodoGraph.Infrastructure.Persistence.Entities.RepositoryWorkspaceCommandRecord>
{
    public void Configure(EntityTypeBuilder<TodoGraph.Infrastructure.Persistence.Entities.RepositoryWorkspaceCommandRecord> row)
    {
        row.ToTable("repository_workspace_commands"); row.HasKey(x => new { x.ProjectId, x.RequestId });
        row.HasOne<RepositoryWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}
