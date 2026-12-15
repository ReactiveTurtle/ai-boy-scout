namespace TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

public interface IArtifactCommentRepository
{
    Task<IReadOnlyList<ArtifactCommentDto>> ListAsync(Guid processRunId, CancellationToken cancellationToken);
    Task<ArtifactCommentDto> AddAsync(Guid processRunId, Guid artifactId, string text, MarkdownCommentAnchor? anchor, CancellationToken cancellationToken);
    Task<ArtifactCommentDto> AddWithImagesAsync(Guid processRunId, Guid artifactId, string text, MarkdownCommentAnchor? anchor,
        IReadOnlyList<InboxImage> images, CancellationToken cancellationToken) => images.Count == 0
        ? AddAsync(processRunId, artifactId, text, anchor, cancellationToken)
        : throw new InvalidOperationException("Этот репозиторий не поддерживает вложения к замечаниям.");
    Task<IReadOnlyList<ArtifactCommentImage>> ListImagesAsync(IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ArtifactCommentImage>>([]);
    Task<ArtifactCommentImage?> GetImageAsync(Guid commentId, Guid imageId, CancellationToken cancellationToken) =>
        Task.FromResult<ArtifactCommentImage?>(null);
}
