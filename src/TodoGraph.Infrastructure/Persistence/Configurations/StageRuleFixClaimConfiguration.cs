using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleFixClaimHeadConfiguration : IEntityTypeConfiguration<StageRuleFixClaimHeadRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleFixClaimHeadRecord> b)
    {
        b.ToTable("stage_rule_fix_claim_heads"); b.HasKey(row => new { row.SourceAttemptId, row.FindingId });
        b.Property(row => row.Revision).IsConcurrencyToken();
        b.HasOne<StageRuleReportValidationRecord>().WithMany().HasForeignKey(row => row.SourceAttemptId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class StageRuleFixClaimConfiguration : IEntityTypeConfiguration<StageRuleFixClaimRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleFixClaimRecord> b)
    {
        b.ToTable("stage_rule_fix_claims"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => row.RequestId).IsUnique();
        b.HasIndex(row => new { row.SourceAttemptId, row.FindingId, row.Revision }).IsUnique();
        b.HasOne<StageRuleFixClaimHeadRecord>().WithMany().HasForeignKey(row => new { row.SourceAttemptId, row.FindingId }).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StageRuleAttemptRoundRecord>().WithMany().HasForeignKey(row => row.TargetRoundId).OnDelete(DeleteBehavior.Cascade);
    }
}
