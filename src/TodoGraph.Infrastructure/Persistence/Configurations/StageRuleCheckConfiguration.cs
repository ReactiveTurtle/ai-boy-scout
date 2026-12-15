using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleCheckBatchConfiguration : IEntityTypeConfiguration<StageRuleCheckBatchRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleCheckBatchRecord> b)
    {
        b.ToTable("stage_rule_check_batches"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => row.ExecutionId).IsUnique(); b.HasIndex(row => row.RunId);
        b.Property(row => row.PlanHash).HasMaxLength(64);
        b.Property(row => row.AssignmentsSha256).HasMaxLength(64);
        b.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(row => row.RunId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProcessRunStageExecutionRecord>().WithMany().HasForeignKey(row => row.ExecutionId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class StageRuleCheckJobConfiguration : IEntityTypeConfiguration<StageRuleCheckJobRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleCheckJobRecord> b)
    {
        b.ToTable("stage_rule_check_jobs"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => new { row.BatchId, row.RequirementKey }).IsUnique();
        b.Property(row => row.RequirementKey).HasMaxLength(128);
        b.HasOne<StageRuleCheckBatchRecord>().WithMany().HasForeignKey(row => row.BatchId).OnDelete(DeleteBehavior.Cascade);
    }
}
