using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class DevelopmentStageEventConfiguration : IEntityTypeConfiguration<DevelopmentStageEventRecord>
{
    public void Configure(EntityTypeBuilder<DevelopmentStageEventRecord> builder)
    {
        builder.ToTable("development_stage_events"); builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.RunId, item.ExecutionId, item.ThroughSequence }).IsUnique();
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
