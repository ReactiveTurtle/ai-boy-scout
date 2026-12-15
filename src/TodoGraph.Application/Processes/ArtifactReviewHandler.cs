using System.Text;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed class ArtifactReviewHandler(IProjectRepository projects, IProcessRunRepository runs, IArtifactCommentRepository comments)
{
    public async Task<IReadOnlyList<ArtifactCommentDto>?> ListAsync(Guid projectId, Guid taskId, Guid runId, CancellationToken cancellationToken)
    {
        var run = await FindRun(projectId, taskId, runId, allowHistory: true, cancellationToken);
        return run is null ? null : await comments.ListAsync(runId, cancellationToken);
    }

    public async Task<ArtifactCommentDto?> AddAsync(Guid projectId, Guid taskId, Guid runId, Guid artifactId, string text, MarkdownCommentAnchor? anchor,
        CancellationToken cancellationToken, IReadOnlyList<InboxImage>? images = null)
    {
        var run = await FindRun(projectId, taskId, runId, allowHistory: false, cancellationToken);
        var artifact = run?.Artifacts.SingleOrDefault(item => item.Id == artifactId && item.Kind == ProcessArtifactKind.Markdown);
        if (run is null || artifact is null) return null;
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Comment text is required.", nameof(text));
        return await comments.AddWithImagesAsync(runId, artifactId, text.Trim(), anchor is null ? null : MarkdownCommentAnchor.Validate(artifact.Content, anchor),
            images ?? [], cancellationToken);
    }

    public async Task<ArtifactCommentImage?> GetImageAsync(Guid projectId, Guid taskId, Guid runId, Guid commentId, Guid imageId, CancellationToken token)
    {
        var visible = await ListAsync(projectId, taskId, runId, token);
        return visible?.Any(comment => comment.Id == commentId && comment.Images.Any(image => image.Id == imageId)) == true
            ? await comments.GetImageAsync(commentId, imageId, token) : null;
    }

    public async Task<ProcessRunDto?> AdoptAsync(Guid projectId, Guid taskId, Guid runId, Guid artifactId,
        ArtifactDocumentType? purpose, CancellationToken cancellationToken)
    {
        if (purpose is null) throw new ArgumentException("Choose the document's purpose explicitly.");
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = await projects.GetWorkContextAsync(projectId, taskId, cancellationToken);
        if (task is null) return null;
        var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
        if (run is null) return null;
        if (run.Id != runId) throw new InvalidOperationException("The current run changed. Reload the task.");
        run.AdoptDocument(artifactId, purpose.Value);
        await runs.SaveAsync(taskId, run, cancellationToken);
        return ProcessRunDto.From(taskId, task, run);
    }

    public async Task<ProcessRunDto?> SubmitAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        IReadOnlyList<Guid> commentIds, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = await projects.GetWorkContextAsync(projectId, taskId, cancellationToken);
        if (task is null) return null;
        var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
        if (run is null) return null;
        if (run.Id != runId || run.CurrentStageExecutionId != executionId || run.Status != ProcessRunStatus.WaitingForUser)
            throw new InvalidOperationException("The waiting Stage changed. Reload the task before submitting review comments.");
        if (commentIds is null || commentIds.Count == 0 || commentIds.Distinct().Count() != commentIds.Count)
            throw new ArgumentException("Select at least one saved review comment, without duplicates.", nameof(commentIds));
        var stored = await comments.ListAsync(runId, cancellationToken);
        var selected = stored.Where(item => commentIds.Contains(item.Id)).OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArray();
        if (selected.Length != commentIds.Count) throw new ArgumentException("A review comment does not belong to this run.", nameof(commentIds));
        var response = new StringBuilder("Внутреннее ревью Markdown-артефактов. Обработай выбранные замечания по инструкциям текущего этапа. Это не разрешение расширять задачу. Опубликуй исправленный артефакт новой версией с replacesArtifactId; сохрани оригинал и поясни решение по каждому замечанию. Если замечание относится к старой версии, проверь его применимость и исправляй актуальную версию, явно указав исходный Comment ID.\n");
        response.Append(ReviewFeedbackFormatter.Format(run, selected));
        var feedback = run.RecordReviewFeedback(executionId, response.ToString(), selected.Select(comment => comment.Id).ToArray());
        response.AppendLine($"Артефакт переданных замечаний: {feedback.Id}. Сохрани разбор и решение каждого Comment ID в ReviewResolution, с evidence и prevention. При возврате к разработке сначала выполни отдельный разбор причин и профилактики; после исправлений обнови результаты фактическими изменениями/проверками. Это не одобрение.");
        task.RestoreProcessRun(run);
        task.SubmitProcessUserResponse(response.ToString());
        await runs.SaveAsync(taskId, run, cancellationToken);
        return ProcessRunDto.From(taskId, task, run);
    }

    private async Task<ProcessRun?> FindRun(Guid projectId, Guid taskId, Guid runId, bool allowHistory, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        if (await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is null) return null;
        var current = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
        if (current?.Id == runId) return current;
        if (!allowHistory) throw new InvalidOperationException("This run is historical. Reload the task to comment on the current run.");
        return (await runs.ListSupersededAsync(taskId, cancellationToken)).SingleOrDefault(item => item.Id == runId);
    }
}
