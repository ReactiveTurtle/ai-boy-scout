using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectPluginSettingConfiguration : IEntityTypeConfiguration<ProjectPluginSettingRecord>
{
    public void Configure(EntityTypeBuilder<ProjectPluginSettingRecord> builder)
    {
        builder.ToTable("project_plugin_settings");
        builder.HasKey(item => new { item.ProjectId, item.PluginId });
        builder.Property(item => item.PluginId).IsRequired().HasMaxLength(64);
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
