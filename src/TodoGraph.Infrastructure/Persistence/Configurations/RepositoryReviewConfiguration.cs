using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class RepositoryReviewCommentConfiguration : IEntityTypeConfiguration<RepositoryReviewCommentRecord>
{
    public void Configure(EntityTypeBuilder<RepositoryReviewCommentRecord> row)
    {
        row.ToTable("repository_review_comments"); row.HasKey(x => x.Sequence); row.HasAlternateKey(x => x.Id);
        row.HasIndex(x => new { x.ProjectId, x.RequestId }).IsUnique(); row.HasIndex(x => new { x.ProjectId, x.Scope, x.Sequence });
        row.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class RepositoryReviewDecisionConfiguration : IEntityTypeConfiguration<RepositoryReviewDecisionRecord>
{
    public void Configure(EntityTypeBuilder<RepositoryReviewDecisionRecord> row)
    {
        row.ToTable("repository_review_decisions"); row.HasKey(x => new { x.ProjectId, x.RequestId });
        row.HasOne<RepositoryReviewCommentRecord>().WithMany().HasForeignKey(x => x.CommentId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class RepositoryReviewJobConfiguration : IEntityTypeConfiguration<RepositoryReviewJobRecord>
{
    public void Configure(EntityTypeBuilder<RepositoryReviewJobRecord> row)
    {
        row.ToTable("repository_review_jobs"); row.HasKey(x => x.Sequence); row.HasAlternateKey(x => x.Id);
        row.HasIndex(x => new { x.ProjectId, x.RequestId }).IsUnique(); row.HasIndex(x => new { x.ProjectId, x.ActiveScope }).IsUnique();
        row.HasIndex(x => new { x.ProjectId, x.Scope, x.Sequence });
        row.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class RepositoryReviewItemConfiguration : IEntityTypeConfiguration<RepositoryReviewItemRecord>
{
    public void Configure(EntityTypeBuilder<RepositoryReviewItemRecord> row)
    {
        row.ToTable("repository_review_items"); row.HasKey(x => x.Sequence); row.HasIndex(x => x.Id).IsUnique();
        row.HasIndex(x => new { x.JobId, x.CommentId }).IsUnique(); row.HasIndex(x => new { x.CommentId, x.Sequence });
        row.HasOne<RepositoryReviewJobRecord>().WithMany().HasForeignKey(x => x.JobId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        row.HasOne<RepositoryReviewCommentRecord>().WithMany().HasForeignKey(x => x.CommentId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
    }
}
