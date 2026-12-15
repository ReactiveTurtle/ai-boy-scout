using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectRuleCollectionConfiguration : IEntityTypeConfiguration<ProjectRuleCollectionRecord>
{
    public void Configure(EntityTypeBuilder<ProjectRuleCollectionRecord> b)
    {
        b.ToTable("project_rule_collections"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => new { x.ProjectId, x.RequestId }).IsUnique(); b.HasIndex(x => new { x.ProjectId, x.CreatedAt });
        b.HasIndex(x => x.ChatId).IsUnique();
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        // ProcessId is provenance, not a lifecycle FK: deleting its current definition must retain the frozen draft.
    }
}
