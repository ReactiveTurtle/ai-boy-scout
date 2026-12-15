using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectAiDefaultsConfiguration : IEntityTypeConfiguration<ProjectAiDefaultsRecord>
{
    public void Configure(EntityTypeBuilder<ProjectAiDefaultsRecord> builder)
    {
        builder.ToTable("project_ai_defaults");
        builder.HasKey(item => item.ProjectId);
        builder.Property(item => item.Model).HasMaxLength(256);
        builder.Property(item => item.Variant).HasMaxLength(128);
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PluginAiProfileConfiguration : IEntityTypeConfiguration<PluginAiProfileRecord>
{
    public void Configure(EntityTypeBuilder<PluginAiProfileRecord> builder)
    {
        builder.ToTable("plugin_ai_profiles");
        builder.HasKey(item => new { item.ProjectId, item.PluginId, item.Purpose, item.Directory });
        builder.Property(item => item.PluginId).HasMaxLength(64);
        builder.Property(item => item.Purpose).HasMaxLength(80);
        builder.Property(item => item.Directory).HasMaxLength(2048);
        builder.Property(item => item.Model).HasMaxLength(256);
        builder.Property(item => item.Variant).HasMaxLength(128);
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
