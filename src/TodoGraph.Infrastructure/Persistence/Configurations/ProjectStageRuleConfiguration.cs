using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectStageRuleVersionConfiguration : IEntityTypeConfiguration<ProjectStageRuleVersionRecord>
{
    public void Configure(EntityTypeBuilder<ProjectStageRuleVersionRecord> b)
    {
        b.ToTable("project_stage_rule_versions"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => new { row.ProjectId, row.ProcessId, row.Number }).IsUnique();
        b.HasIndex(row => new { row.ProjectId, row.RequestId }).IsUnique();
        b.HasOne<Project>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProjectRuleCollectionRecord>().WithMany().HasForeignKey(row => row.CollectionId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class ProjectStageRuleBindingConfiguration : IEntityTypeConfiguration<ProjectStageRuleBindingRecord>
{
    public void Configure(EntityTypeBuilder<ProjectStageRuleBindingRecord> b)
    {
        b.ToTable("project_stage_rule_bindings"); b.HasKey(row => new { row.ProjectId, row.ProcessId });
        b.Property(row => row.Revision).IsConcurrencyToken();
        b.HasOne<Project>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProjectStageRuleVersionRecord>().WithMany().HasForeignKey(row => row.VersionId).OnDelete(DeleteBehavior.Cascade);
    }
}
