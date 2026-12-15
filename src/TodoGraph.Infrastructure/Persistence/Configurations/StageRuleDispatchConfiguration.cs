using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleDispatchRoundConfiguration : IEntityTypeConfiguration<StageRuleDispatchRoundRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleDispatchRoundRecord> b)
    {
        b.ToTable("stage_rule_dispatch_rounds"); b.HasKey(row => row.RoundId); b.Property(row => row.RoundId).ValueGeneratedNever();
        b.HasIndex(row => row.BatchId).IsUnique().HasFilter("\"IsCurrent\" = 1");
        b.HasOne<StageRuleAttemptRoundRecord>().WithMany().HasForeignKey(row => row.RoundId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StageRuleCheckBatchRecord>().WithMany().HasForeignKey(row => row.BatchId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class StageRuleAttemptDispatchConfiguration : IEntityTypeConfiguration<StageRuleAttemptDispatchRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleAttemptDispatchRecord> b)
    {
        b.ToTable("stage_rule_attempt_dispatches"); b.HasKey(row => row.AttemptId); b.Property(row => row.AttemptId).ValueGeneratedNever();
        b.HasIndex(row => row.ChatId).IsUnique();
        b.HasOne<StageRuleCheckAttemptRecord>().WithMany().HasForeignKey(row => row.AttemptId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StageRuleDispatchRoundRecord>().WithMany().HasForeignKey(row => row.RoundId).OnDelete(DeleteBehavior.Cascade);
    }
}
