using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

public sealed class ProjectApplicationPanelConfiguration : IEntityTypeConfiguration<ProjectApplicationPanelRecord>
{
    public void Configure(EntityTypeBuilder<ProjectApplicationPanelRecord> builder)
    {
        builder.ToTable("project_application_panels");
        builder.HasKey(item => item.ProjectId);
        builder.Property(item => item.Revision).IsConcurrencyToken();
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
