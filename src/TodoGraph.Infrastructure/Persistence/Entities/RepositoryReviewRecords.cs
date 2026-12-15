namespace TodoGraph.Infrastructure.Persistence.Entities;

// The scope is a repository + directory ADDRESS, not proof of native worktree lifetime identity.
// Original snapshots remain historical even if the path is deleted/recreated or a process changes.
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
