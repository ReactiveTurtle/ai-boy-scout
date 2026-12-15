namespace TodoGraph.Application.GitLab;

public sealed record GitLabReviewTaskDto(
    string MergeRequestUrl,
    GitLabMergeRequestState MergeRequestState,
    int ApprovalsRequired,
    IReadOnlyList<GitLabReviewApprovedUser> ApprovedBy,
    bool RequiredApprovalsSatisfied,
    bool IsComplete,
    DateTimeOffset LastSynchronizedAt,
    IReadOnlyList<GitLabReviewThreadDto> Discussions);

public sealed record GitLabReviewThreadDto(
    string DiscussionId,
    GitLabReviewThreadStatus Status,
    bool IsResolvedInGitLab,
    DateTimeOffset LastSynchronizedAt,
    int LastProcessedSequence,
    IReadOnlyList<GitLabReviewThreadEntryDto> Log);

public sealed record GitLabReviewDiscussionProcessingDto(
    string DiscussionId,
    string GitLabNoteId,
    int ThroughSequence,
    IReadOnlyList<string> ReviewerCommentContext);

public sealed record GitLabReviewThreadEntryDto(
    int Sequence,
    GitLabReviewEntryKind Kind,
    string? GitLabNoteId,
    long? AuthorUserId,
    string Text,
    DateTimeOffset OccurredAt);
