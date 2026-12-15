using Microsoft.EntityFrameworkCore;

namespace TodoGraph.GitChangesPlugin;

// Private model: no host schema/project entity or host migration dependency.
public sealed class RepositoryReviewDbContext(DbContextOptions<RepositoryReviewDbContext> options) : DbContext(options)
{
    public DbSet<RepositoryReviewCommentRecord> RepositoryReviewComments => Set<RepositoryReviewCommentRecord>();
    public DbSet<RepositoryReviewDecisionRecord> RepositoryReviewDecisions => Set<RepositoryReviewDecisionRecord>();
    public DbSet<RepositoryReviewJobRecord> RepositoryReviewJobs => Set<RepositoryReviewJobRecord>();
    public DbSet<RepositoryReviewItemRecord> RepositoryReviewItems => Set<RepositoryReviewItemRecord>();
    public DbSet<ReviewImportMarker> ImportMarkers => Set<ReviewImportMarker>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        var comments = model.Entity<RepositoryReviewCommentRecord>();
        comments.ToTable("repository_review_comments"); comments.HasKey(x => x.Sequence); comments.HasAlternateKey(x => x.Id);
        comments.HasIndex(x => new { x.ProjectId, x.RequestId }).IsUnique(); comments.HasIndex(x => new { x.ProjectId, x.Scope, x.Sequence });
        var decisions = model.Entity<RepositoryReviewDecisionRecord>();
        decisions.ToTable("repository_review_decisions"); decisions.HasKey(x => new { x.ProjectId, x.RequestId });
        decisions.HasOne<RepositoryReviewCommentRecord>().WithMany().HasForeignKey(x => x.CommentId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        var jobs = model.Entity<RepositoryReviewJobRecord>();
        jobs.ToTable("repository_review_jobs"); jobs.HasKey(x => x.Sequence); jobs.HasAlternateKey(x => x.Id);
        jobs.HasIndex(x => new { x.ProjectId, x.RequestId }).IsUnique(); jobs.HasIndex(x => new { x.ProjectId, x.ActiveScope }).IsUnique();
        jobs.HasIndex(x => new { x.ProjectId, x.Scope, x.Sequence });
        var items = model.Entity<RepositoryReviewItemRecord>();
        items.ToTable("repository_review_items"); items.HasKey(x => x.Sequence); items.HasIndex(x => x.Id).IsUnique();
        items.HasIndex(x => new { x.JobId, x.CommentId }).IsUnique(); items.HasIndex(x => new { x.CommentId, x.Sequence });
        items.HasOne<RepositoryReviewJobRecord>().WithMany().HasForeignKey(x => x.JobId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        items.HasOne<RepositoryReviewCommentRecord>().WithMany().HasForeignKey(x => x.CommentId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        model.Entity<ReviewImportMarker>().ToTable("review_ownership_import").HasKey(x => x.Id);
    }
}
public sealed class RepositoryReviewCommentRecord
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Scope { get; set; } = "";
    public string RepositoryPath { get; set; } = "";
    public string Directory { get; set; } = "";
    public Guid RequestId { get; set; }
    public string RequestJson { get; set; } = "";
    public string Text { get; set; } = "";
    public string TargetJson { get; set; } = "";
    public string? Patch { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool Resolved { get; set; }
    public long Revision { get; set; }
}
public sealed class RepositoryReviewDecisionRecord
{
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid CommentId { get; set; }
    public long ExpectedRevision { get; set; }
    public bool Resolved { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
public sealed class RepositoryReviewJobRecord
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public string RequestJson { get; set; } = "";
    public string Scope { get; set; } = "";
    public string? ActiveScope { get; set; }
    public string Directory { get; set; } = "";
    public string Model { get; set; } = "";
    public string? Variant { get; set; }
    public string Status { get; set; } = "Queued";
    public string? LeaseOwner { get; set; }
    public long LeaseUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
public sealed class RepositoryReviewItemRecord
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Guid CommentId { get; set; }
    public long CommentRevision { get; set; }
    public string ContextJson { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public Guid? ChatId { get; set; }
    public string? Reply { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
public sealed class ReviewImportMarker
{
    public int Id { get; set; }
    public string SourceId { get; set; } = "";
    public string Digest { get; set; } = "";
    public int Comments { get; set; }
    public int Decisions { get; set; }
    public int Jobs { get; set; }
    public int Items { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
}
internal sealed record ReviewMigrationData(RepositoryReviewCommentRecord[] Comments, RepositoryReviewDecisionRecord[] Decisions,
    RepositoryReviewJobRecord[] Jobs, RepositoryReviewItemRecord[] Items, ReviewSequence[] Sequences);
internal sealed record ReviewSequence(string Name, long Value);
