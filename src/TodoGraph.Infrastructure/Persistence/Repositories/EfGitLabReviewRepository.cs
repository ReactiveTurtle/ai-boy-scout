using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.GitLab;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfGitLabReviewRepository(TodoGraphDbContext context) : IGitLabReviewRepository
{
    public async Task<GitLabReviewTaskDto> ReconcileSnapshotAsync(
        Guid projectTaskId,
        GitLabReviewSnapshot snapshot,
        long currentUserId,
        DateTimeOffset synchronizedAt,
        CancellationToken cancellationToken)
    {
        if (currentUserId <= 0) throw new ArgumentOutOfRangeException(nameof(currentUserId));

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var review = await context.GitLabMergeRequestReviews.SingleOrDefaultAsync(
            item => item.ProjectTaskId == projectTaskId,
            cancellationToken);
        if (review is null)
        {
            review = new GitLabMergeRequestReviewRecord { ProjectTaskId = projectTaskId };
            context.GitLabMergeRequestReviews.Add(review);
        }
        review.MergeRequestUrl = snapshot.MergeRequest.Url;
        review.State = snapshot.MergeRequest.State;
        review.ApprovalsRequired = snapshot.MergeRequest.ApprovalsRequired;
        review.LastSynchronizedAt = synchronizedAt;

        var previousApprovals = await context.GitLabApprovals
            .Where(approval => approval.ProjectTaskId == projectTaskId)
            .ToArrayAsync(cancellationToken);
        context.GitLabApprovals.RemoveRange(previousApprovals);
        context.GitLabApprovals.AddRange(snapshot.MergeRequest.ApprovedBy.Select(approval => new GitLabApprovalRecord
        {
            ProjectTaskId = projectTaskId,
            UserId = approval.UserId,
            Username = approval.Username,
            Name = approval.Name,
        }));

        var threads = await context.GitLabReviewThreads
            .Include(thread => thread.Log)
            .Where(thread => thread.ProjectTaskId == projectTaskId)
            .ToDictionaryAsync(thread => thread.DiscussionId, StringComparer.Ordinal, cancellationToken);
        foreach (var discussion in snapshot.Discussions)
        {
            if (!threads.TryGetValue(discussion.Id, out var thread))
            {
                thread = new GitLabReviewThreadRecord
                {
                    ProjectTaskId = projectTaskId,
                    DiscussionId = discussion.Id,
                    Status = discussion.Resolved && discussion.Notes.Count == 0
                        ? GitLabReviewThreadStatus.Resolved
                        : GitLabReviewThreadStatus.New,
                    IsResolvedInGitLab = discussion.Resolved,
                    LastSynchronizedAt = synchronizedAt,
                };
                context.GitLabReviewThreads.Add(thread);
                threads.Add(discussion.Id, thread);
            }

            var existingNoteIds = thread.Log
                .Where(entry => entry.GitLabNoteId is not null)
                .Select(entry => entry.GitLabNoteId!)
                .ToHashSet(StringComparer.Ordinal);
            var hasNewReviewerComment = false;
            var hasNewUserReply = false;
            foreach (var note in discussion.Notes.OrderBy(note => note.CreatedAt).ThenBy(note => note.Id, StringComparer.Ordinal))
            {
                if (!existingNoteIds.Add(note.Id)) continue;
                var isUserReply = note.AuthorUserId == currentUserId;
                thread.Log.Add(new GitLabReviewThreadEntryRecord
                {
                    ProjectTaskId = projectTaskId,
                    DiscussionId = discussion.Id,
                    Sequence = thread.Log.Count == 0 ? 1 : thread.Log.Max(entry => entry.Sequence) + 1,
                    Kind = isUserReply ? GitLabReviewEntryKind.UserReply : GitLabReviewEntryKind.ReviewerComment,
                    GitLabNoteId = note.Id,
                    AuthorUserId = note.AuthorUserId,
                    Text = note.Body,
                    OccurredAt = note.CreatedAt,
                });
                if (isUserReply) hasNewUserReply = true;
                else hasNewReviewerComment = true;
            }

            thread.IsResolvedInGitLab = discussion.Resolved;
            thread.LastSynchronizedAt = synchronizedAt;
            var hasUnprocessedReviewerComment = thread.Log.Any(entry =>
                entry.Kind == GitLabReviewEntryKind.ReviewerComment && entry.Sequence > thread.LastProcessedSequence);
            if (hasNewReviewerComment || hasUnprocessedReviewerComment)
            {
                thread.Status = GitLabReviewThreadStatus.New;
            }
            else if (hasNewUserReply && thread.Status is GitLabReviewThreadStatus.WaitingForUserReply or GitLabReviewThreadStatus.WaitingForGitLabResolution)
            {
                thread.Status = discussion.Resolved
                    ? GitLabReviewThreadStatus.Resolved
                    : GitLabReviewThreadStatus.WaitingForGitLabResolution;
            }
            else if (thread.Status is GitLabReviewThreadStatus.WaitingForGitLabResolution or GitLabReviewThreadStatus.Resolved)
            {
                thread.Status = discussion.Resolved
                    ? GitLabReviewThreadStatus.Resolved
                    : GitLabReviewThreadStatus.WaitingForGitLabResolution;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAsync(projectTaskId, cancellationToken)
            ?? throw new InvalidOperationException("The reconciled GitLab review snapshot could not be reloaded.");
    }

    public async Task AddDecisionAsync(
        Guid projectTaskId,
        string discussionId,
        string decision,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads
            .Include(item => item.Log)
            .SingleOrDefaultAsync(item => item.ProjectTaskId == projectTaskId && item.DiscussionId == discussionId, cancellationToken)
            ?? throw new KeyNotFoundException("The GitLab discussion was not found.");
        if (string.IsNullOrWhiteSpace(decision))
            throw new ArgumentException("An OpenCode decision is required.", nameof(decision));
        if (thread.Status != GitLabReviewThreadStatus.Processing)
            throw new InvalidOperationException("An OpenCode decision can only be added to a processing discussion.");

        thread.Log.Add(new GitLabReviewThreadEntryRecord
        {
            ProjectTaskId = projectTaskId,
            DiscussionId = discussionId,
            Sequence = thread.Log.Count == 0 ? 1 : thread.Log.Max(entry => entry.Sequence) + 1,
            Kind = GitLabReviewEntryKind.OpenCodeDecision,
            Text = decision.Trim(),
            OccurredAt = occurredAt,
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkProcessingAsync(
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads.SingleOrDefaultAsync(
            item => item.ProjectTaskId == projectTaskId && item.DiscussionId == discussionId,
            cancellationToken)
            ?? throw new KeyNotFoundException("The GitLab discussion was not found.");
        if (thread.Status != GitLabReviewThreadStatus.New)
            throw new InvalidOperationException("Only a new discussion can start processing.");
        thread.Status = GitLabReviewThreadStatus.Processing;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task CompleteProcessingAsync(
        Guid projectTaskId,
        string discussionId,
        string decision,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads
            .Include(item => item.Log)
            .SingleOrDefaultAsync(item => item.ProjectTaskId == projectTaskId && item.DiscussionId == discussionId, cancellationToken)
            ?? throw new KeyNotFoundException("The GitLab discussion was not found.");
        if (thread.Status == GitLabReviewThreadStatus.WaitingForUserReply) return;
        if (thread.Status != GitLabReviewThreadStatus.Processing)
            throw new InvalidOperationException("Only a processing discussion can complete a review-fix/commit cycle.");
        if (string.IsNullOrWhiteSpace(decision))
            throw new ArgumentException("An OpenCode fix/commit decision is required.", nameof(decision));

        thread.Log.Add(new GitLabReviewThreadEntryRecord
        {
            ProjectTaskId = projectTaskId,
            DiscussionId = discussionId,
            Sequence = thread.Log.Count == 0 ? 1 : thread.Log.Max(entry => entry.Sequence) + 1,
            Kind = GitLabReviewEntryKind.OpenCodeDecision,
            Text = decision.Trim(),
            OccurredAt = occurredAt,
        });
        thread.Status = thread.Log.Any(entry =>
            entry.Kind == GitLabReviewEntryKind.ReviewerComment && entry.Sequence > thread.LastProcessedSequence)
            ? GitLabReviewThreadStatus.New
            : GitLabReviewThreadStatus.WaitingForUserReply;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkProcessingErrorAsync(
        Guid projectTaskId,
        string discussionId,
        string error,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads
            .Include(item => item.Log)
            .SingleOrDefaultAsync(item => item.ProjectTaskId == projectTaskId && item.DiscussionId == discussionId, cancellationToken)
            ?? throw new KeyNotFoundException("The GitLab discussion was not found.");
        if (thread.Status == GitLabReviewThreadStatus.Error) return;
        if (thread.Status != GitLabReviewThreadStatus.Processing)
            throw new InvalidOperationException("Only a processing discussion can enter the error state.");
        if (string.IsNullOrWhiteSpace(error))
            throw new ArgumentException("A processing error is required.", nameof(error));

        thread.Log.Add(new GitLabReviewThreadEntryRecord
        {
            ProjectTaskId = projectTaskId,
            DiscussionId = discussionId,
            Sequence = thread.Log.Count == 0 ? 1 : thread.Log.Max(entry => entry.Sequence) + 1,
            Kind = GitLabReviewEntryKind.ProcessingError,
            Text = error.Trim(),
            OccurredAt = occurredAt,
        });
        thread.Status = GitLabReviewThreadStatus.Error;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkWaitingForUserReplyAsync(
        Guid projectTaskId,
        string discussionId,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads.SingleOrDefaultAsync(
            item => item.ProjectTaskId == projectTaskId && item.DiscussionId == discussionId,
            cancellationToken)
            ?? throw new KeyNotFoundException("The GitLab discussion was not found.");
        if (thread.Status != GitLabReviewThreadStatus.Processing)
            throw new InvalidOperationException("Only a processing discussion can wait for the user's GitLab reply.");
        thread.Status = GitLabReviewThreadStatus.WaitingForUserReply;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<GitLabReviewDiscussionProcessingDto?> StartNextDiscussionAsync(
        Guid projectTaskId,
        CancellationToken cancellationToken)
    {
        var thread = await context.GitLabReviewThreads
            .Include(item => item.Log)
            .Where(item => item.ProjectTaskId == projectTaskId && item.Status == GitLabReviewThreadStatus.New)
            .OrderBy(item => item.DiscussionId)
            .FirstOrDefaultAsync(cancellationToken);
        if (thread is null) return null;

        var reviewerNotes = thread.Log
            .Where(entry => entry.Kind == GitLabReviewEntryKind.ReviewerComment && entry.GitLabNoteId is not null && entry.Sequence > thread.LastProcessedSequence)
            .OrderBy(entry => entry.Sequence)
            .FirstOrDefault();
        if (reviewerNotes is null) return null;

        var throughSequence = reviewerNotes.Sequence;
        thread.Status = GitLabReviewThreadStatus.Processing;
        thread.LastProcessedSequence = throughSequence;
        return new GitLabReviewDiscussionProcessingDto(
            thread.DiscussionId,
            reviewerNotes.GitLabNoteId!,
            throughSequence,
            [$"GitLab note {reviewerNotes.GitLabNoteId} by user {reviewerNotes.AuthorUserId}: {reviewerNotes.Text}"]);
    }

    public async Task<GitLabReviewTaskDto?> GetAsync(Guid projectTaskId, CancellationToken cancellationToken)
    {
        var review = await context.GitLabMergeRequestReviews.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ProjectTaskId == projectTaskId, cancellationToken);
        if (review is null) return null;

        var approvals = await context.GitLabApprovals.AsNoTracking()
            .Where(item => item.ProjectTaskId == projectTaskId)
            .OrderBy(item => item.Username)
            .Select(item => new GitLabReviewApprovedUser(item.UserId, item.Username, item.Name))
            .ToArrayAsync(cancellationToken);
        var threads = await context.GitLabReviewThreads.AsNoTracking()
            .Where(item => item.ProjectTaskId == projectTaskId)
            .OrderBy(item => item.DiscussionId)
            .ToArrayAsync(cancellationToken);
        var entries = await context.GitLabReviewThreadEntries.AsNoTracking()
            .Where(item => item.ProjectTaskId == projectTaskId)
            .OrderBy(item => item.DiscussionId)
            .ThenBy(item => item.Sequence)
            .ToArrayAsync(cancellationToken);
        var entriesByThread = entries.GroupBy(item => item.DiscussionId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<GitLabReviewThreadEntryDto>)group.Select(item => new GitLabReviewThreadEntryDto(
                item.Sequence,
                item.Kind,
                item.GitLabNoteId,
                item.AuthorUserId,
                item.Text,
                item.OccurredAt)).ToArray(), StringComparer.Ordinal);
        var discussionDtos = threads.Select(thread => new GitLabReviewThreadDto(
            thread.DiscussionId,
            thread.Status,
            thread.IsResolvedInGitLab,
            thread.LastSynchronizedAt,
            thread.LastProcessedSequence,
            entriesByThread.GetValueOrDefault(thread.DiscussionId, Array.Empty<GitLabReviewThreadEntryDto>()))).ToArray();
        var approvalsSatisfied = approvals.Select(item => item.UserId).Distinct().Count() >= review.ApprovalsRequired;
        var complete = review.State == GitLabMergeRequestState.Merged && approvalsSatisfied &&
            discussionDtos.All(thread => thread.Status == GitLabReviewThreadStatus.Resolved && thread.IsResolvedInGitLab);

        return new GitLabReviewTaskDto(
            review.MergeRequestUrl,
            review.State,
            review.ApprovalsRequired,
            approvals,
            approvalsSatisfied,
            complete,
            review.LastSynchronizedAt,
            discussionDtos);
    }
}
