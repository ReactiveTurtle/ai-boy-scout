namespace TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

public sealed record ArtifactCommentDto(Guid Id, Guid ArtifactId, string Text, DateTimeOffset CreatedAt)
{
    public MarkdownCommentAnchor? Anchor { get; init; }
    public IReadOnlyList<ArtifactCommentImageDto> Images { get; init; } = [];
}

public sealed record ArtifactCommentImageDto(Guid Id, string FileName);
public sealed record ArtifactCommentImage(Guid Id, Guid CommentId, string FileName, string ContentType, byte[] Content);
