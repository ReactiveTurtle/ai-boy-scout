using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleReportValidationConfiguration : IEntityTypeConfiguration<StageRuleReportValidationRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleReportValidationRecord> b)
    {
        b.ToTable("stage_rule_report_validations"); b.HasKey(row => row.AttemptId); b.Property(row => row.AttemptId).ValueGeneratedNever();
        b.HasOne<StageRuleAttemptDispatchRecord>().WithMany().HasForeignKey(row => row.AttemptId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StageRuleAttemptRoundRecord>().WithMany().HasForeignKey(row => row.RoundId).OnDelete(DeleteBehavior.Cascade);
    }
}
