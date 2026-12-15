using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class TaskObservationCursorConfiguration : IEntityTypeConfiguration<TaskObservationCursorRecord>
{
    public void Configure(EntityTypeBuilder<TaskObservationCursorRecord> builder)
    {
        builder.ToTable("task_observation_cursors");
        builder.HasKey(item => item.RunId);
        builder.HasIndex(item => item.TaskId);
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TaskObservationConfiguration : IEntityTypeConfiguration<TaskObservationRecord>
{
    public void Configure(EntityTypeBuilder<TaskObservationRecord> builder)
    {
        builder.ToTable("task_observations");
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.RunId, item.EventKey }).IsUnique();
        builder.HasIndex(item => new { item.TaskId, item.Id });
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
