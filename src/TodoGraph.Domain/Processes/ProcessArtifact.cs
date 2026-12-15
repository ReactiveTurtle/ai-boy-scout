using Common.Domain;
using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed class ProcessArtifact : BaseEntity
{
    private const string StagePromptSource = "StagePrompt";

    private ProcessArtifact(
        Guid id,
        ProcessArtifactKind kind,
        string name,
        string contentType,
        string content,
        string? sourceSystem,
        string? sourceId,
        string? sourceGroupId,
        long? authorUserId,
        Guid? stageExecutionId,
        Guid? sourceArtifactId,
        ProcessArtifactStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset? completedAt,
        ArtifactDocumentType? documentType = null,
        ReviewArtifactDetails? reviewDetails = null, ArtifactRole? role = null)
        : base(id)
    {
        Kind = kind;
        Name = Required(name, nameof(name));
        ContentType = Required(contentType, nameof(contentType));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        SourceSystem = Optional(sourceSystem);
        SourceId = Optional(sourceId);
        SourceGroupId = Optional(sourceGroupId);
        AuthorUserId = authorUserId;
        StageExecutionId = stageExecutionId;
        SourceArtifactId = sourceArtifactId;
        Status = status;
        CreatedAt = createdAt;
        CompletedAt = completedAt;
        DocumentType = documentType;
        Role = role;
        ReviewDetails = reviewDetails?.CopyValidated();
        Validate();
    }

    public ProcessArtifactKind Kind { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public string? SourceSystem { get; private set; }
    public string? SourceId { get; private set; }
    public string? SourceGroupId { get; private set; }
    public long? AuthorUserId { get; private set; }
    public Guid? StageExecutionId { get; private set; }
    public Guid? SourceArtifactId { get; private set; }
    public ProcessArtifactStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public ArtifactDocumentType? DocumentType { get; private set; }
    public ArtifactRole? Role { get; private set; }
    public ReviewArtifactDetails? ReviewDetails { get; private set; }
    public bool IsInherited => SourceSystem == "TodoGraph" && Guid.TryParse(SourceId, out _) && Guid.TryParse(SourceGroupId, out _);

    internal ProcessArtifact CopyForRefresh(Guid id, Guid previousRunId, Guid executionId, Guid? sourceArtifactId)
    {
        var carriesContext = Kind is ProcessArtifactKind.Markdown or ProcessArtifactKind.Image or ProcessArtifactKind.Worktree or ProcessArtifactKind.WorkingDirectory;
        return new ProcessArtifact(id, Kind, Name, ContentType, Content,
            carriesContext ? "TodoGraph" : SourceSystem, carriesContext ? Id.ToString() : SourceId,
            carriesContext ? previousRunId.ToString() : SourceGroupId, AuthorUserId,
            StageExecutionId.HasValue ? executionId : null, sourceArtifactId,
            Status == ProcessArtifactStatus.Processing ? ProcessArtifactStatus.Error : Status,
            CreatedAt, Status == ProcessArtifactStatus.Processing ? DateTimeOffset.UtcNow : CompletedAt, DocumentType, ReviewDetails, Role);
    }

    internal static ProcessArtifact CreateGitLabReviewComment(
        string discussionId,
        string noteId,
        long? authorUserId,
        string text,
        DateTimeOffset occurredAt) =>
        new(
            Guid.NewGuid(),
            ProcessArtifactKind.GitLabReviewComment,
            $"GitLab note {noteId}",
            "text/plain",
            text,
            "GitLab",
            noteId,
            discussionId,
            authorUserId,
            null,
            null,
            ProcessArtifactStatus.Pending,
            occurredAt,
            null);

    internal static ProcessArtifact CreateDecision(
        Guid sourceArtifactId,
        Guid stageExecutionId,
        string content,
        DateTimeOffset createdAt) =>
        new(
            Guid.NewGuid(),
            ProcessArtifactKind.GitLabReviewDecision,
            "Решение по комментарию GitLab",
            "text/plain",
            content,
            null,
            null,
            null,
            null,
            stageExecutionId,
            sourceArtifactId,
            ProcessArtifactStatus.Processed,
            createdAt,
            createdAt);

    internal static ProcessArtifact CreateWorktree(
        Guid stageExecutionId,
        string worktreePath,
        string branchName,
        string parentBranch,
        DateTimeOffset createdAt) =>
        new(
            Guid.NewGuid(),
            ProcessArtifactKind.Worktree,
            "Git worktree",
            "application/json",
            JsonSerializer.Serialize(new { path = worktreePath, branch = branchName, parentBranch }),
            null,
            null,
            null,
            null,
            stageExecutionId,
            null,
            ProcessArtifactStatus.Processed,
            createdAt,
            createdAt);

    public static ProcessArtifact Rehydrate(
        Guid id,
        ProcessArtifactKind kind,
        string name,
        string contentType,
        string content,
        string? sourceSystem,
        string? sourceId,
        string? sourceGroupId,
        long? authorUserId,
        Guid? stageExecutionId,
        Guid? sourceArtifactId,
        ProcessArtifactStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset? completedAt,
        ArtifactDocumentType? documentType = null,
        ReviewArtifactDetails? reviewDetails = null, ArtifactRole? role = null) =>
        new(id, kind, name, contentType, content, sourceSystem, sourceId, sourceGroupId, authorUserId, stageExecutionId, sourceArtifactId, status, createdAt, completedAt, documentType, reviewDetails, role);

    internal static ProcessArtifact CreateWorkingDirectory(Guid stageExecutionId, string path, DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("A Stage working directory must be an absolute path.", nameof(path));
        return new ProcessArtifact(Guid.NewGuid(), ProcessArtifactKind.WorkingDirectory, "Рабочая директория", "text/plain",
            Path.GetFullPath(path), null, null, null, null, stageExecutionId, null, ProcessArtifactStatus.Processed, createdAt, createdAt);
    }

    internal static ProcessArtifact CreateMarkdown(Guid executionId, ProcessArtifactResult result, DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(result.Markdown)) throw new ArgumentException("Markdown content is required.", nameof(result));
        return new ProcessArtifact(Guid.NewGuid(), ProcessArtifactKind.Markdown, result.Name, "text/markdown", result.Markdown,
            null, null, null, null, executionId, result.ReplacesArtifactId, ProcessArtifactStatus.Processed, createdAt, createdAt, result.DocumentType,
            result.DocumentType == ArtifactDocumentType.ReviewResolution ? new ReviewArtifactDetails(result.ReviewResponses.Select(item => item.CommentId).ToArray(), result.ReviewResponses) : null, result.Role);
    }

    internal static ProcessArtifact CreateImage(Guid executionId, ProcessArtifactResult result, Guid? interactionId, DateTimeOffset createdAt)
    {
        if (result.Image is null || !string.IsNullOrEmpty(result.Markdown) || result.ReplacesArtifactId is not null ||
            result.DocumentType is not null || result.ReviewResponses.Count != 0)
            throw new ArgumentException("An image cannot contain Markdown, document purpose, revision or review metadata.");
        return new(Guid.NewGuid(), ProcessArtifactKind.Image, result.Name, result.Image.ContentType, result.Image.Base64,
            interactionId.HasValue ? StagePromptSource : null, null, interactionId?.ToString("N"), null,
            executionId, null, ProcessArtifactStatus.Processed, createdAt, createdAt, role: result.Role);
    }

    internal bool IsPromptImage(Guid? executionId, Guid interactionId) => Kind == ProcessArtifactKind.Image &&
        StageExecutionId == executionId && SourceSystem == StagePromptSource && SourceGroupId == interactionId.ToString("N");

    internal static ProcessArtifact CreateInboxImage(Guid executionId, string requestId, InboxImage image, string hash, DateTimeOffset now) =>
        new(Guid.NewGuid(), ProcessArtifactKind.Image, image.Name, image.Image.ContentType, image.Image.Base64,
            "InboxReply", hash, requestId, null, executionId, null, ProcessArtifactStatus.Processed, now, now);

    internal static ProcessArtifact CreateReviewFeedback(Guid executionId, string name, string markdown, IReadOnlyList<Guid> commentIds, DateTimeOffset createdAt) =>
        new(Guid.NewGuid(), ProcessArtifactKind.Markdown, name, "text/markdown", markdown,
            null, null, null, null, executionId, null, ProcessArtifactStatus.Processed, createdAt, createdAt,
            ArtifactDocumentType.ReviewFeedback, new ReviewArtifactDetails(commentIds, []));

    internal void MarkProcessing(Guid stageExecutionId)
    {
        if (Kind != ProcessArtifactKind.GitLabReviewComment || Status != ProcessArtifactStatus.Pending)
            throw new InvalidOperationException("Only a pending GitLab comment artifact can begin processing.");
        if (stageExecutionId == Guid.Empty) throw new ArgumentException("A Stage execution ID is required.", nameof(stageExecutionId));
        StageExecutionId = stageExecutionId;
        Status = ProcessArtifactStatus.Processing;
        CompletedAt = null;
    }

    internal void MarkProcessed(DateTimeOffset completedAt)
    {
        if (Kind != ProcessArtifactKind.GitLabReviewComment || Status != ProcessArtifactStatus.Processing)
            throw new InvalidOperationException("Only a processing GitLab comment artifact can complete.");
        Status = ProcessArtifactStatus.Processed;
        CompletedAt = completedAt;
    }

    internal void MarkError(DateTimeOffset completedAt)
    {
        if (Kind != ProcessArtifactKind.GitLabReviewComment || Status is not (ProcessArtifactStatus.Pending or ProcessArtifactStatus.Processing))
            return;
        Status = ProcessArtifactStatus.Error;
        CompletedAt = completedAt;
    }

    internal void PrepareForRetry()
    {
        if (Kind != ProcessArtifactKind.GitLabReviewComment || Status != ProcessArtifactStatus.Error)
            throw new InvalidOperationException("Only a failed GitLab comment artifact can be retried.");
        Status = ProcessArtifactStatus.Pending;
        StageExecutionId = null;
        CompletedAt = null;
    }

    private void Validate()
    {
        if (Role is { } role && !Enum.IsDefined(role)) throw new ArgumentException("Unknown artifact role.");
        if (DocumentType is { } purpose && (Kind != ProcessArtifactKind.Markdown || !Enum.IsDefined(purpose)))
            throw new ArgumentException("A document purpose is valid only for Markdown and must be known.");
        if (DocumentType is ArtifactDocumentType.ReviewFeedback or ArtifactDocumentType.ReviewResolution)
        {
            if (ReviewDetails is null || DocumentType == ArtifactDocumentType.ReviewResolution &&
                (ReviewDetails.Responses.Count == 0 || ReviewDetails.Responses.Count != ReviewDetails.CommentIds.Count))
                throw new ArgumentException("Review artifacts require their exact input/response metadata.");
            if (DocumentType == ArtifactDocumentType.ReviewFeedback && ReviewDetails.Responses.Count != 0)
                throw new ArgumentException("User feedback cannot contain agent decisions.");
        }
        else if (ReviewDetails is not null) throw new ArgumentException("Review metadata belongs only to review artifacts.");
        if (Id == Guid.Empty || !Enum.IsDefined(Kind) || !Enum.IsDefined(Status) || CreatedAt == default ||
            (CompletedAt is not null && CompletedAt < CreatedAt))
            throw new ArgumentException("The ProcessArtifact metadata is invalid.");

        if (Kind == ProcessArtifactKind.GitLabReviewComment &&
            (SourceSystem != "GitLab" || SourceId is null || SourceGroupId is null || SourceArtifactId is not null))
            throw new ArgumentException("A GitLab comment artifact requires its external note and discussion IDs.");
        if (Kind == ProcessArtifactKind.GitLabReviewDecision &&
            (SourceArtifactId is null || StageExecutionId is null || SourceId is not null || SourceGroupId is not null))
            throw new ArgumentException("A GitLab decision artifact requires its source comment and Stage execution.");
        if (Kind == ProcessArtifactKind.Worktree && (StageExecutionId is null || SourceArtifactId is not null))
            throw new ArgumentException("A Worktree artifact must be produced by a Stage execution.");
        if (Kind == ProcessArtifactKind.WorkingDirectory && (StageExecutionId is null || SourceArtifactId is not null || !Path.IsPathFullyQualified(Content)))
            throw new ArgumentException("A working directory requires an absolute path and its producing Stage execution.");
        if (Kind == ProcessArtifactKind.Markdown && (StageExecutionId is null || ContentType != "text/markdown" || string.IsNullOrWhiteSpace(Content)))
            throw new ArgumentException("A Markdown artifact requires content and its producing Stage execution.");
        if (Kind == ProcessArtifactKind.Image)
        {
            if (StageExecutionId is null || SourceArtifactId is not null) throw new ArgumentException("An image requires its producing Stage execution.");
            _ = new ArtifactImage(ContentType, Content).ReadValidated();
        }
        if (Status is ProcessArtifactStatus.Processed or ProcessArtifactStatus.Error && CompletedAt is null)
            throw new ArgumentException("A completed ProcessArtifact requires a completion timestamp.");
    }

    private static string Required(string? value, string parameterName)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized)) throw new ArgumentException("Artifact metadata is required.", parameterName);
        return normalized;
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
