using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleAttemptRoundConfiguration : IEntityTypeConfiguration<StageRuleAttemptRoundRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleAttemptRoundRecord> b)
    {
        b.ToTable("stage_rule_attempt_rounds"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => row.RequestId).IsUnique();
        b.Property(row => row.InputsSha256).HasMaxLength(64); b.Property(row => row.RoundSha256).HasMaxLength(64);
        b.HasOne<StageRuleCheckBatchRecord>().WithMany().HasForeignKey(row => row.BatchId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class StageRuleCheckAttemptConfiguration : IEntityTypeConfiguration<StageRuleCheckAttemptRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleCheckAttemptRecord> b)
    {
        b.ToTable("stage_rule_check_attempts"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => new { row.RoundId, row.CheckId }).IsUnique();
        b.HasOne<StageRuleAttemptRoundRecord>().WithMany().HasForeignKey(row => row.RoundId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StageRuleCheckJobRecord>().WithMany().HasForeignKey(row => row.CheckId).OnDelete(DeleteBehavior.Cascade);
    }
}
