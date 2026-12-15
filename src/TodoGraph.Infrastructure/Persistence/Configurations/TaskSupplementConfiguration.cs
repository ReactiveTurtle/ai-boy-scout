using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class TaskSupplementConfiguration : IEntityTypeConfiguration<TaskSupplementRecord>
{
    public void Configure(EntityTypeBuilder<TaskSupplementRecord> builder)
    {
        builder.ToTable("task_supplements");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Source).HasMaxLength(32).HasDefaultValue("Unknown");
        builder.HasIndex(item => new { item.TaskId, item.Id });
        builder.HasIndex(item => new { item.TaskId, item.RequestId }).IsUnique();
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
