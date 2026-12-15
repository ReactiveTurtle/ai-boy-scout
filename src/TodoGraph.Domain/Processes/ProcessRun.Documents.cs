namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    public IReadOnlyList<ProcessArtifact> RecordInboxImages(string requestId, IReadOnlyList<InboxImage> images)
    {
        if (Status is not (ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser) || CurrentStageExecutionId is not { } executionId)
            throw new InvalidOperationException("Вложения можно отправить только в текущий ожидающий ответ этап.");
        if (string.IsNullOrWhiteSpace(requestId)) throw new ArgumentException("Укажите запрос инбокса.");
        var result = new List<ProcessArtifact>();
        foreach (var image in images)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(image.Name + "\n" + image.Image.ContentType + "\n" + image.Image.Base64)));
            var artifact = artifacts.SingleOrDefault(item => item.SourceSystem == "InboxReply" && item.SourceGroupId == requestId && item.SourceId == hash);
            if (artifact is null)
            {
                artifact = ProcessArtifact.CreateInboxImage(executionId, requestId, image, hash, DateTimeOffset.UtcNow);
                artifacts.Add(artifact);
            }
            result.Add(artifact);
        }
        return result;
    }

    private void ValidateDocumentPurposes()
    {
        var submittedIds = artifacts.Where(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback)
            .SelectMany(item => item.ReviewDetails!.CommentIds).ToHashSet();
        if (artifacts.Where(item => item.DocumentType == ArtifactDocumentType.ReviewResolution)
            .Any(item => item.ReviewDetails!.CommentIds.Any(id => !submittedIds.Contains(id))))
            throw new ArgumentException("Stored review decisions reference comments that were not submitted in this run.");
        foreach (var document in artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId.HasValue))
        {
            var parent = artifacts.Single(item => item.Id == document.SourceArtifactId);
            if (parent.DocumentType is not null && parent.DocumentType != document.DocumentType)
                throw new ArgumentException("Stored document editions disagree about their declared purpose.");
        }
        var latest = LatestMarkdownArtifactIds().ToHashSet();
        if (artifacts.Where(item => latest.Contains(item.Id) && item.DocumentType is ArtifactDocumentType.Requirements or ArtifactDocumentType.EngineeringDecisions or ArtifactDocumentType.ReviewResolution)
            .GroupBy(item => item.DocumentType).Any(group => group.Count() > 1))
            throw new ArgumentException("A run has more than one current document of the same main purpose.");
    }

    public IReadOnlyList<ProcessArtifact> PendingPromptImages() => PendingInteractionId is { } interactionId && Status == ProcessRunStatus.WaitingForUser
        ? artifacts.Where(item => item.IsPromptImage(CurrentStageExecutionId, interactionId)).ToArray()
        : [];

    private List<ProcessArtifact> PrepareDocuments(Guid executionId, IReadOnlyList<ProcessArtifactResult> outputs, Guid? interactionId)
    {
        var latestIds = LatestMarkdownArtifactIds().ToHashSet();
        var replaced = new HashSet<Guid>();
        var purposes = new HashSet<ArtifactDocumentType>();
        var result = new List<ProcessArtifact>();
        foreach (var output in outputs)
        {
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(output.ReviewResponses);
            if (output.Image is not null)
            {
                result.Add(ProcessArtifact.CreateImage(executionId, output, interactionId, DateTimeOffset.UtcNow));
                continue;
            }
            if (output.ReviewResponses.Any(item => item is null)) throw new ArgumentException("Review responses cannot be null.");
            ProcessArtifact? previous = null;
            if (output.ReplacesArtifactId is { } id)
            {
                previous = artifacts.SingleOrDefault(item => item.Id == id && item.Kind == ProcessArtifactKind.Markdown);
                if (previous is null || !latestIds.Contains(id) || !replaced.Add(id))
                    throw new ArgumentException("A revision must replace the exact current edition in this run.");
            }
            var purpose = output.DocumentType ?? previous?.DocumentType;
            if (purpose == ArtifactDocumentType.ReviewFeedback) throw new ArgumentException("Feedback artifacts are created by explicit user submission, not by the agent.");
            if (purpose == ArtifactDocumentType.ReviewResolution)
            {
                var known = artifacts.Where(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback)
                    .SelectMany(item => item.ReviewDetails!.CommentIds).ToHashSet();
                var ids = output.ReviewResponses.Select(item => item.CommentId).ToHashSet();
                var latestFeedback = artifacts.LastOrDefault(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback);
                if (output.ReviewResponses.Count == 0 || !ids.IsSubsetOf(known) ||
                    latestFeedback is not null && !latestFeedback.ReviewDetails!.CommentIds.All(ids.Contains) ||
                    previous?.ReviewDetails is { } old && !old.CommentIds.All(ids.Contains))
                    throw new ArgumentException("Respond to explicitly submitted comments and retain prior responses when revising a review artifact.");
            }
            else if (output.ReviewResponses.Count > 0) throw new ArgumentException("Review responses need a ReviewResolution artifact.");
            if (previous?.DocumentType is { } oldPurpose && purpose != oldPurpose)
                throw new ArgumentException("A document's declared purpose cannot change between editions.");
            if (purpose is ArtifactDocumentType.Requirements or ArtifactDocumentType.EngineeringDecisions or ArtifactDocumentType.ReviewResolution)
            {
                if (!purposes.Add(purpose.Value)) throw new ArgumentException("Publish one document per main purpose, not several fragments.");
                var current = artifacts.SingleOrDefault(item => latestIds.Contains(item.Id) && item.DocumentType == purpose);
                if (current is not null && output.ReplacesArtifactId != current.Id)
                    throw new InvalidOperationException("This main document already exists. Replace its exact current edition.");
            }
            result.Add(ProcessArtifact.CreateMarkdown(executionId, output with { DocumentType = purpose, Role = output.Role ?? previous?.Role }, DateTimeOffset.UtcNow));
        }
        return result;
    }

    public ProcessArtifact RecordReviewFeedback(Guid executionId, string markdown, IReadOnlyList<Guid> commentIds)
    {
        if (Status is not (ProcessRunStatus.WaitingForUser or ProcessRunStatus.Running) || CurrentStageExecutionId != executionId)
            throw new InvalidOperationException("Only the current waiting review can submit feedback.");
        var ordinal = artifacts.Count(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback) + 1;
        var feedback = ProcessArtifact.CreateReviewFeedback(executionId, $"Замечания ревью #{ordinal}", markdown, commentIds, DateTimeOffset.UtcNow);
        artifacts.Add(feedback);
        return feedback;
    }

    public ProcessArtifact AdoptDocument(Guid artifactId, ArtifactDocumentType purpose)
    {
        if (Status is not (ProcessRunStatus.WaitingForUser or ProcessRunStatus.Completed))
            throw new InvalidOperationException("Assign a legacy document after the Stage has finished or is waiting for review.");
        if (purpose is not (ArtifactDocumentType.Requirements or ArtifactDocumentType.EngineeringDecisions))
            throw new ArgumentException("Choose requirements or actual engineering decisions.");
        var source = artifacts.SingleOrDefault(item => item.Id == artifactId && item.Kind == ProcessArtifactKind.Markdown)
            ?? throw new ArgumentException("The source document does not belong to this run.");
        if (source.DocumentType == purpose && LatestMarkdownArtifactIds().Contains(source.Id)) return source;
        if (source.DocumentType is not null) throw new InvalidOperationException("This document already has a declared purpose.");
        var adopted = PrepareDocuments(source.StageExecutionId!.Value,
             [new ProcessArtifactResult(source.Name, source.Content, source.Id) { DocumentType = purpose }], null).Single();
        artifacts.Add(adopted);
        return adopted;
    }
}
