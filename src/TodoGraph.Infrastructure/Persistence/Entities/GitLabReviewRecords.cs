using TodoGraph.Application.GitLab;

namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class GitLabMergeRequestReviewRecord
{
    public Guid ProjectTaskId { get; set; }
    public string MergeRequestUrl { get; set; } = string.Empty;
    public GitLabMergeRequestState State { get; set; }
    public int ApprovalsRequired { get; set; }
    public DateTimeOffset LastSynchronizedAt { get; set; }
}

public sealed class GitLabApprovalRecord
{
    public Guid ProjectTaskId { get; set; }
    public long UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class GitLabReviewThreadRecord
{
    public Guid ProjectTaskId { get; set; }
    public string DiscussionId { get; set; } = string.Empty;
    public GitLabReviewThreadStatus Status { get; set; }
    public bool IsResolvedInGitLab { get; set; }
    public DateTimeOffset LastSynchronizedAt { get; set; }
    public int LastProcessedSequence { get; set; }
    public List<GitLabReviewThreadEntryRecord> Log { get; set; } = [];
}

public sealed class GitLabReviewThreadEntryRecord
{
    public Guid ProjectTaskId { get; set; }
    public string DiscussionId { get; set; } = string.Empty;
    public int Sequence { get; set; }
    public GitLabReviewEntryKind Kind { get; set; }
    public string? GitLabNoteId { get; set; }
    public long? AuthorUserId { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
}
