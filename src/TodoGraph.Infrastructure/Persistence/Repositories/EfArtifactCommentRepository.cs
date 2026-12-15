using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfArtifactCommentRepository(TodoGraphDbContext context) : IArtifactCommentRepository
{
    public async Task<IReadOnlyList<ArtifactCommentDto>> ListAsync(Guid processRunId, CancellationToken cancellationToken)
    {
        var rows = await context.ArtifactComments.AsNoTracking().Where(item => item.ProcessRunId == processRunId).ToArrayAsync(cancellationToken);
        var ids = rows.Select(row => row.Id).ToArray();
        var attachments = await context.AgentContextImages.AsNoTracking().Where(image => image.ArtifactCommentId.HasValue && ids.Contains(image.ArtifactCommentId.Value))
            .OrderBy(image => image.Position).Select(image => new { image.ArtifactCommentId, image.Id, image.FileName }).ToArrayAsync(cancellationToken);
        var perComment = attachments.ToLookup(image => image.ArtifactCommentId);
        var result = rows.Select(row => ToDto(row) with
            { Images = perComment[row.Id].Select(image => new ArtifactCommentImageDto(image.Id, image.FileName)).ToArray() }).ToList();
        var inherited = await context.ProcessArtifacts.AsNoTracking().Where(item => item.ProcessRunId == processRunId &&
            item.Kind == ProcessArtifactKind.Markdown && item.SourceSystem == "TodoGraph").ToArrayAsync(cancellationToken);
        foreach (var group in inherited.GroupBy(item => item.SourceGroupId))
        {
            if (!Guid.TryParse(group.Key, out var previousRunId) || previousRunId == processRunId)
                throw new InvalidOperationException("Invalid inherited document origin.");
            var previousComments = await ListAsync(previousRunId, cancellationToken);
            var documentIds = group.ToDictionary(item => Guid.Parse(item.SourceId!), item => item.Id);
            result.AddRange(previousComments.Where(item => documentIds.ContainsKey(item.ArtifactId))
                .Select(item => item with { ArtifactId = documentIds[item.ArtifactId] }));
        }
        return result.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArray();
    }

    public Task<ArtifactCommentDto> AddAsync(Guid processRunId, Guid artifactId, string text, MarkdownCommentAnchor? anchor, CancellationToken cancellationToken) =>
        AddWithImagesAsync(processRunId, artifactId, text, anchor, [], cancellationToken);

    public async Task<ArtifactCommentDto> AddWithImagesAsync(Guid processRunId, Guid artifactId, string text, MarkdownCommentAnchor? anchor,
        IReadOnlyList<InboxImage> images, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow;
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        // Append independently of worker snapshots; reject a concurrent refresh of the target run atomically.
        var changed = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO artifact_comments (Id, ProcessRunId, ArtifactId, Text, CreatedAt, StartLine, EndLine, QuotedText)
            SELECT {id}, {processRunId}, {artifactId}, {text}, {createdAt}, {(anchor == null ? null : (int?)anchor.StartLine)}, {(anchor == null ? null : (int?)anchor.EndLine)}, {(anchor == null ? null : anchor.QuotedText)}
            FROM process_artifacts AS artifact
            INNER JOIN process_runs AS run ON run.Id = artifact.ProcessRunId
            WHERE artifact.Id = {artifactId} AND artifact.ProcessRunId = {processRunId}
              AND artifact.Kind = 'Markdown' AND run.Status <> 'Superseded'
            """, cancellationToken);
        if (changed != 1) throw new InvalidOperationException("The artifact's current run changed. Reload the task.");
        var attachments = images.Select((file, index) => new AgentContextImageRecord { ArtifactCommentId = id,
            Position = index, FileName = file.Name, ContentType = file.Image.ContentType, Content = file.Image.ReadValidated() }).ToArray();
        if (attachments.Length > 0)
        {
            context.AgentContextImages.AddRange(attachments);
            await context.SaveChangesAsync(cancellationToken);
        }
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET UpdatedAt = {createdAt} WHERE Id = (SELECT ProjectTaskId FROM process_runs WHERE Id = {processRunId})", cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new ArtifactCommentDto(id, artifactId, text, createdAt) { Anchor = anchor,
            Images = attachments.Select(image => new ArtifactCommentImageDto(image.Id, image.FileName)).ToArray() };
    }

    public async Task<IReadOnlyList<ArtifactCommentImage>> ListImagesAsync(IReadOnlyCollection<Guid> commentIds, CancellationToken cancellationToken) =>
        await context.AgentContextImages.AsNoTracking().Where(image => image.ArtifactCommentId.HasValue && commentIds.Contains(image.ArtifactCommentId.Value))
            .OrderBy(image => image.ArtifactCommentId).ThenBy(image => image.Position)
            .Select(image => new ArtifactCommentImage(image.Id, image.ArtifactCommentId!.Value, image.FileName, image.ContentType, image.Content)).ToArrayAsync(cancellationToken);

    public Task<ArtifactCommentImage?> GetImageAsync(Guid commentId, Guid imageId, CancellationToken cancellationToken) =>
        context.AgentContextImages.AsNoTracking().Where(image => image.ArtifactCommentId == commentId && image.Id == imageId)
            .Select(image => new ArtifactCommentImage(image.Id, commentId, image.FileName, image.ContentType, image.Content)).SingleOrDefaultAsync(cancellationToken);

    private static ArtifactCommentDto ToDto(ArtifactCommentRecord item) => new(item.Id, item.ArtifactId, item.Text, item.CreatedAt)
    { Anchor = item.StartLine is { } start && item.EndLine is { } end && item.QuotedText is { } quote ? new(start, end, quote) : null };
}
