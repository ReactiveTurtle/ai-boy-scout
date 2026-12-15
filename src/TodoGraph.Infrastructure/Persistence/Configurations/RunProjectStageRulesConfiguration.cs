using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class RunProjectStageRulesConfiguration : IEntityTypeConfiguration<RunProjectStageRulesRecord>
{
    public void Configure(EntityTypeBuilder<RunProjectStageRulesRecord> b)
    {
        b.ToTable("process_run_project_stage_rules"); b.HasKey(row => row.ProcessRunId); b.Property(row => row.ProcessRunId).ValueGeneratedNever();
        b.HasOne<ProcessRunRecord>().WithOne().HasForeignKey<RunProjectStageRulesRecord>(row => row.ProcessRunId).OnDelete(DeleteBehavior.Cascade);
        // Snapshot is self-contained: later removal of a live collection/process cannot erase run evidence.
    }
}
