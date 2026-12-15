using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleDecisionHeadConfiguration : IEntityTypeConfiguration<StageRuleDecisionHeadRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleDecisionHeadRecord> b)
    {
        b.ToTable("stage_rule_decision_heads"); b.HasKey(row => row.AttemptId); b.Property(row => row.AttemptId).ValueGeneratedNever();
        b.Property(row => row.Revision).IsConcurrencyToken();
        b.HasOne<StageRuleReportValidationRecord>().WithMany().HasForeignKey(row => row.AttemptId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class StageRuleDecisionEventConfiguration : IEntityTypeConfiguration<StageRuleDecisionEventRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleDecisionEventRecord> b)
    {
        b.ToTable("stage_rule_decision_events"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => row.RequestId).IsUnique(); b.HasIndex(row => new { row.AttemptId, row.Revision }).IsUnique();
        b.HasOne<StageRuleDecisionHeadRecord>().WithMany().HasForeignKey(row => row.AttemptId).OnDelete(DeleteBehavior.Cascade);
    }
}
