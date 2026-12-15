using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class TaskFileReviewSubmissionConfiguration : IEntityTypeConfiguration<TaskFileReviewSubmissionRecord>
{
    public void Configure(EntityTypeBuilder<TaskFileReviewSubmissionRecord> builder)
    {
        builder.ToTable("task_file_review_submissions");
        builder.HasKey(row => new { row.TaskId, row.RequestId });
        builder.Property(row => row.RequestJson).IsRequired();
        builder.HasOne<Project>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
