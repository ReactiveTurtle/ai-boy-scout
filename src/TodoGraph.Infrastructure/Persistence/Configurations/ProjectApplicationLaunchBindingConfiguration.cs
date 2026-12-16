using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectApplicationLaunchBindingConfiguration : IEntityTypeConfiguration<ProjectApplicationLaunchBindingRecord>
{
    public void Configure(EntityTypeBuilder<ProjectApplicationLaunchBindingRecord> builder)
    {
        builder.ToTable("project_application_launch_bindings");
        builder.HasKey(item => item.ProjectId);
        builder.Property(item => item.PluginId).IsRequired().HasMaxLength(64);
        builder.Property(item => item.Revision).IsConcurrencyToken();
        builder.Property(item => item.WorktreeGuardContract).HasMaxLength(64).IsConcurrencyToken();
        builder.Property(item => item.WorktreeGuardRepository).HasMaxLength(4096).IsConcurrencyToken();
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
