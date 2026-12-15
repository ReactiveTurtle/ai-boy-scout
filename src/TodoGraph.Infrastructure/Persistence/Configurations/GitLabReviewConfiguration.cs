using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class GitLabMergeRequestReviewConfiguration : IEntityTypeConfiguration<GitLabMergeRequestReviewRecord>
{
    public void Configure(EntityTypeBuilder<GitLabMergeRequestReviewRecord> builder)
    {
        builder.ToTable("gitlab_merge_request_reviews");
        builder.HasKey(review => review.ProjectTaskId);
        builder.Property(review => review.MergeRequestUrl).IsRequired();
        builder.Property(review => review.State).HasConversion<string>().IsRequired();
        builder.Property(review => review.ApprovalsRequired).IsRequired();
        builder.Property(review => review.LastSynchronizedAt).IsRequired();
    }
}

internal sealed class GitLabApprovalConfiguration : IEntityTypeConfiguration<GitLabApprovalRecord>
{
    public void Configure(EntityTypeBuilder<GitLabApprovalRecord> builder)
    {
        builder.ToTable("gitlab_approvals");
        builder.HasKey(approval => new { approval.ProjectTaskId, approval.UserId });
        builder.Property(approval => approval.Username).IsRequired();
        builder.Property(approval => approval.Name).IsRequired();
    }
}

internal sealed class GitLabReviewThreadConfiguration : IEntityTypeConfiguration<GitLabReviewThreadRecord>
{
    public void Configure(EntityTypeBuilder<GitLabReviewThreadRecord> builder)
    {
        builder.ToTable("gitlab_review_threads");
        builder.HasKey(thread => new { thread.ProjectTaskId, thread.DiscussionId });
        builder.Property(thread => thread.DiscussionId).IsRequired();
        builder.Property(thread => thread.Status).HasConversion<string>().IsRequired();
        builder.Property(thread => thread.IsResolvedInGitLab).IsRequired();
        builder.Property(thread => thread.LastSynchronizedAt).IsRequired();
        builder.Property(thread => thread.LastProcessedSequence).IsRequired();
        builder.HasMany(thread => thread.Log)
            .WithOne()
            .HasForeignKey(entry => new { entry.ProjectTaskId, entry.DiscussionId })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class GitLabReviewThreadEntryConfiguration : IEntityTypeConfiguration<GitLabReviewThreadEntryRecord>
{
    public void Configure(EntityTypeBuilder<GitLabReviewThreadEntryRecord> builder)
    {
        builder.ToTable("gitlab_review_thread_entries");
        builder.HasKey(entry => new { entry.ProjectTaskId, entry.DiscussionId, entry.Sequence });
        builder.Property(entry => entry.Kind).HasConversion<string>().IsRequired();
        builder.Property(entry => entry.Text).IsRequired();
        builder.Property(entry => entry.OccurredAt).IsRequired();
        builder.HasIndex(entry => new { entry.ProjectTaskId, entry.GitLabNoteId })
            .IsUnique()
            .HasFilter("\"GitLabNoteId\" IS NOT NULL");
    }
}
