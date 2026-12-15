using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class AgentContextImageConfiguration : IEntityTypeConfiguration<AgentContextImageRecord>
{
    public void Configure(EntityTypeBuilder<AgentContextImageRecord> builder)
    {
        builder.ToTable("agent_context_images", table => table.HasCheckConstraint("CK_agent_context_images_owner",
            "(TaskSupplementId IS NOT NULL) + (TaskAnalysisId IS NOT NULL) + (ArtifactCommentId IS NOT NULL) = 1"));
        builder.HasIndex(item => new { item.TaskSupplementId, item.Position }).IsUnique();
        builder.HasIndex(item => new { item.TaskAnalysisId, item.Position }).IsUnique();
        builder.HasIndex(item => new { item.ArtifactCommentId, item.Position }).IsUnique();
        builder.HasOne<TaskSupplementRecord>().WithMany(item => item.Images)
            .HasForeignKey(item => item.TaskSupplementId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TaskAnalysisRecord>().WithMany(item => item.Images)
            .HasForeignKey(item => item.TaskAnalysisId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ArtifactCommentRecord>().WithMany()
            .HasForeignKey(item => item.ArtifactCommentId).OnDelete(DeleteBehavior.Cascade);
    }
}
