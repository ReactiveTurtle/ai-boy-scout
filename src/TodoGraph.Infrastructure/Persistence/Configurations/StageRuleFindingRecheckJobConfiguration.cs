using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleFindingRecheckJobConfiguration : IEntityTypeConfiguration<StageRuleFindingRecheckJobRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleFindingRecheckJobRecord> b)
    {
        b.ToTable("stage_rule_finding_rechecks"); b.HasKey(row => row.Id); b.Property(row => row.Id).ValueGeneratedNever();
        b.HasIndex(row => row.ClaimId).IsUnique(); b.HasIndex(row => row.RequestId).IsUnique();
        b.HasOne<StageRuleFixClaimRecord>().WithMany().HasForeignKey(row => row.ClaimId).OnDelete(DeleteBehavior.Cascade);
    }
}
