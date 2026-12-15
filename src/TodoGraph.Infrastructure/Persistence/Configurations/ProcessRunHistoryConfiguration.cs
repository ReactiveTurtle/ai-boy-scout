using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProcessRunHistoryConfiguration : IEntityTypeConfiguration<ProcessRunHistoryRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunHistoryRecord> builder)
    {
        builder.ToTable("process_run_history");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedOnAdd();
        builder.Property(item => item.Kind).IsRequired();
        builder.HasIndex(item => item.ProcessRunId).IsUnique();
        builder.HasIndex(item => new { item.ProjectTaskId, item.Id });
        builder.HasIndex(item => new { item.WorkspaceId, item.Id });
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.ProcessRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
