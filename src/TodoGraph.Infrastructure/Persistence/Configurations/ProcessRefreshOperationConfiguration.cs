using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProcessRefreshOperationConfiguration : IEntityTypeConfiguration<ProcessRefreshOperationRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRefreshOperationRecord> builder)
    {
        builder.ToTable("process_refresh_operations");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Status).HasMaxLength(32).IsRequired();
        builder.Property(item => item.Mode).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(item => new { item.ProjectTaskId, item.Id });
        builder.HasIndex(item => item.ProjectTaskId).IsUnique().HasFilter("\"Status\" IN ('Queued', 'Assessing')");
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
