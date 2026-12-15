using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;

namespace TodoGraph.Application.GitLab;

public sealed class GitLabReviewHandler(
    IProjectRepository projects,
    IGitLabUserSettingsRepository userSettings,
    IGitLabReviewRepository reviews,
    ProcessRunHandler processRuns)
{
    public async Task<GitLabReviewTaskDto?> ReconcileAsync(
        Guid projectId,
        Guid projectTaskId,
        GitLabReviewSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == projectTaskId);
        if (task is null) return null;
        if (task.GitLabMergeRequestUrl is null)
            throw new InvalidOperationException("The ProjectTask has no saved GitLab merge request URL.");
        if (!SameUrl(task.GitLabMergeRequestUrl, snapshot.MergeRequest.Url))
            throw new ArgumentException("The OpenCode snapshot is for a different GitLab merge request.", nameof(snapshot));

        var currentUserId = await userSettings.GetUserIdAsync(cancellationToken)
            ?? throw new InvalidOperationException("The GitLab user ID must be configured before review synchronization.");
        var reconciled = await reviews.ReconcileSnapshotAsync(
            projectTaskId,
            snapshot,
            currentUserId,
            DateTimeOffset.UtcNow,
            cancellationToken);
        await processRuns.SyncGitLabReviewCommentArtifactsAsync(projectId, projectTaskId, reconciled.Discussions, cancellationToken);
        return reconciled;
    }

    public async Task AddDecisionAsync(
        Guid projectId,
        Guid projectTaskId,
        string discussionId,
        string decision,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project?.Tasks.All(item => item.Id != projectTaskId) != false)
            throw new KeyNotFoundException("The ProjectTask was not found.");
        await reviews.AddDecisionAsync(projectTaskId, discussionId, decision, DateTimeOffset.UtcNow, cancellationToken);
    }

    public async Task MarkWaitingForUserReplyAsync(
        Guid projectId,
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project?.Tasks.All(item => item.Id != projectTaskId) != false)
            throw new KeyNotFoundException("The ProjectTask was not found.");
        await reviews.MarkWaitingForUserReplyAsync(projectTaskId, discussionId, cancellationToken);
    }

    public async Task MarkProcessingAsync(
        Guid projectId,
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project?.Tasks.All(item => item.Id != projectTaskId) != false)
            throw new KeyNotFoundException("The ProjectTask was not found.");
        await reviews.MarkProcessingAsync(projectTaskId, discussionId, cancellationToken);
    }

    public async Task<ProcessRunDto?> ResumeNextDiscussionAsync(
        Guid projectId,
        Guid projectTaskId,
        CancellationToken cancellationToken)
    {
        var discussion = await reviews.StartNextDiscussionAsync(projectTaskId, cancellationToken);
        if (discussion is null) return null;
        var commentArtifactId = await processRuns.GetGitLabReviewCommentArtifactIdAsync(
            projectTaskId,
            discussion.GitLabNoteId,
            cancellationToken);
        return await processRuns.ResumeGitLabReviewAsync(
            projectId,
            projectTaskId,
            discussion.DiscussionId,
            discussion.ThroughSequence,
            commentArtifactId,
            discussion.ReviewerCommentContext,
            cancellationToken);
    }

    public async Task CompleteProcessingAsync(
        Guid projectId,
        Guid projectTaskId,
        string discussionId,
        string decision,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (project?.Tasks.All(item => item.Id != projectTaskId) != false)
            throw new KeyNotFoundException("The ProjectTask was not found.");
        await processRuns.CompleteCurrentGitLabReviewCommentAsync(projectTaskId, decision, cancellationToken);
        await reviews.CompleteProcessingAsync(projectTaskId, discussionId, decision, DateTimeOffset.UtcNow, cancellationToken);
        await processRuns.ClearCurrentGitLabReviewCommentAsync(projectTaskId, cancellationToken);
    }

    public async Task MarkProcessingErrorAsync(
        Guid projectTaskId,
        string discussionId,
        string error,
        CancellationToken cancellationToken) =>
        await reviews.MarkProcessingErrorAsync(projectTaskId, discussionId, error, DateTimeOffset.UtcNow, cancellationToken);

    public Task<GitLabReviewTaskDto?> GetAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken) =>
        GetForTaskAsync(projectId, projectTaskId, cancellationToken);

    private async Task<GitLabReviewTaskDto?> GetForTaskAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == projectTaskId);
        if (task?.GitLabMergeRequestUrl is not { } ownUrl) return null;
        var review = await reviews.GetAsync(projectTaskId, cancellationToken);
        return review is not null && SameUrl(ownUrl, review.MergeRequestUrl) ? review : null;
    }

    private static bool SameUrl(string left, string right) =>
        Uri.TryCreate(left, UriKind.Absolute, out var leftUri) &&
        Uri.TryCreate(right, UriKind.Absolute, out var rightUri) &&
        string.Equals(leftUri.AbsoluteUri.TrimEnd('/'), rightUri.AbsoluteUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
