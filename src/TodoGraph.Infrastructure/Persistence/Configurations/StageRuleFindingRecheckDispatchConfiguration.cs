using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class StageRuleFindingRecheckDispatchConfiguration : IEntityTypeConfiguration<StageRuleFindingRecheckDispatchRecord>
{
    public void Configure(EntityTypeBuilder<StageRuleFindingRecheckDispatchRecord> b)
    {
        b.ToTable("stage_rule_finding_recheck_dispatches"); b.HasKey(row => row.RecheckId); b.Property(row => row.RecheckId).ValueGeneratedNever();
        b.HasIndex(row => row.ChatId).IsUnique();
        b.HasOne<StageRuleFindingRecheckJobRecord>().WithMany().HasForeignKey(row => row.RecheckId).OnDelete(DeleteBehavior.Cascade);
    }
}
