using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class TaskFileCommentConfiguration : IEntityTypeConfiguration<TaskFileCommentRecord>
{
    public void Configure(EntityTypeBuilder<TaskFileCommentRecord> builder)
    {
        builder.ToTable("task_file_comments");
        builder.HasKey(row => row.Sequence);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasIndex(row => row.Id).IsUnique();
        builder.HasIndex(row => new { row.TaskId, row.RequestId }).IsUnique();
        builder.HasIndex(row => new { row.TaskId, row.Sequence });
        builder.Property(row => row.Text).IsRequired().HasMaxLength(8000);
        builder.Property(row => row.TargetJson).IsRequired();
        // Run identity is historical JSON context, never a cascading owner of task history.
        builder.HasOne<Project>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
