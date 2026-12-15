using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ArtifactCommentConfiguration : IEntityTypeConfiguration<ArtifactCommentRecord>
{
    public void Configure(EntityTypeBuilder<ArtifactCommentRecord> builder)
    {
        builder.ToTable("artifact_comments");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Text).IsRequired();
        builder.HasIndex(item => new { item.ProcessRunId, item.ArtifactId });
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.ProcessRunId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessArtifactRecord>().WithMany().HasForeignKey(item => item.ArtifactId).OnDelete(DeleteBehavior.Cascade);
    }
}
