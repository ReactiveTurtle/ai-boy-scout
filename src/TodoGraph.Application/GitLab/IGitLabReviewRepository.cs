namespace TodoGraph.Application.GitLab;

public interface IGitLabReviewRepository
{
    Task<GitLabReviewTaskDto> ReconcileSnapshotAsync(
        Guid projectTaskId,
        GitLabReviewSnapshot snapshot,
        long currentUserId,
        DateTimeOffset synchronizedAt,
        CancellationToken cancellationToken);

    Task<GitLabReviewTaskDto?> GetAsync(Guid projectTaskId, CancellationToken cancellationToken);

    Task AddDecisionAsync(
        Guid projectTaskId,
        string discussionId,
        string decision,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);

    Task MarkProcessingAsync(
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken);

    Task MarkWaitingForUserReplyAsync(
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken);

    Task<GitLabReviewDiscussionProcessingDto?> StartNextDiscussionAsync(
        Guid projectTaskId,
        CancellationToken cancellationToken);

    Task CompleteProcessingAsync(
        Guid projectTaskId,
        string discussionId,
        string decision,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);

    Task MarkProcessingErrorAsync(
        Guid projectTaskId,
        string discussionId,
        string error,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);
}
