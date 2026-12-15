using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.FileComments;

public sealed class TaskFileReviewService(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TaskFileReviewReceipt> SubmitAsync(Guid projectId, Guid taskId, SubmitTaskFileReview request, CancellationToken token)
    {
        Validate(request);
        request = request with { CommentIds = request.CommentIds.ToArray() };
        var requestJson = JsonSerializer.Serialize(request, Json);
        // SQLite's immediate write transaction serializes the read/check/save with other DB writers,
        // including another host. A receipt and its resume/feedback are committed together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId) ?? throw new KeyNotFoundException();
        var saved = await Find(taskId, request.RequestId, token);
        if (saved is not null)
        {
            if (saved.RequestJson != requestJson) throw new InvalidOperationException("Этот RequestId уже использован для другой передачи. Повторите точные исходные аргументы.");
            return Receipt(saved);
        }
        if (task.IsArchived) throw new InvalidOperationException("Архивную задачу можно только читать.");
        var run = await runs.GetForProjectTaskAsync(taskId, token) ?? throw new InvalidOperationException("У задачи нет текущего запуска для передачи замечаний.");
        if (run.Id != request.ExpectedRunId || run.CurrentStageExecutionId != request.StageExecutionId ||
            run.PendingInteractionId != request.InteractionId || run.Status != ProcessRunStatus.WaitingForUser)
            throw new InvalidOperationException("Ожидающее ревью изменилось. Обновите задачу перед передачей замечаний.");
        if (await db.ToolWorkRuns.AnyAsync(row => row.RunId == run.Id, token))
            throw new InvalidOperationException("Передача файловых замечаний поддержана только в обычном режиме. Tool-driven запуск не изменён.");
        if (run.CurrentStageSnapshot?.Workflow is not { RequiresApproval: true } workflow ||
            !workflow.Actions.Any(action => !action.IsApproval && action.FeedbackDocumentType == ArtifactDocumentType.EngineeringDecisions))
            throw new InvalidOperationException("Текущий этап не является настроенным внутренним ревью результата реализации.");
        var selected = await db.TaskFileComments.AsNoTracking()
            .Where(row => row.ProjectId == projectId && row.TaskId == taskId && request.CommentIds.Contains(row.Id))
            .OrderBy(row => row.Sequence).ToArrayAsync(token);
        if (selected.Length != request.CommentIds.Count)
            throw new ArgumentException("Выберите только сохранённые файловые замечания этой задачи.");
        var details = selected.Select(row => new TaskFileCommentDetail(row.Id, row.Text, row.CreatedAt,
            JsonSerializer.Deserialize<TaskFileCommentTarget>(row.TargetJson, Json) ?? throw new InvalidOperationException("Исходный контекст заметки недоступен."), row.Patch)).ToArray();
        var markdown = TaskFileReviewFormatter.Format(run.Id, details);
        var feedback = run.RecordReviewFeedback(request.StageExecutionId, markdown, details.Select(item => item.Id).ToArray());
        task.RestoreProcessRun(run);
        task.SubmitProcessUserResponse($"Пользователь передал выбранные файловые замечания во внутреннее ревью. " +
            $"Host ReviewFeedback ID: {feedback.Id}. Comment IDs: {string.Join(", ", request.CommentIds)}. " +
            "Прочитай исходный контекст в этом артефакте до работы; проверь применимость, ответь по этим ID через ReviewResolution. " +
            "Это не принятие результата и не новое разрешение на действия вне текущего этапа.");
        await runs.SaveAsync(taskId, run, token);
        saved = new TaskFileReviewSubmissionRecord { TaskId = taskId, RequestId = request.RequestId, ProjectId = projectId,
            RunId = run.Id, StageExecutionId = request.StageExecutionId, InteractionId = request.InteractionId,
            FeedbackArtifactId = feedback.Id, RequestJson = requestJson, SubmittedAt = feedback.CreatedAt };
        db.TaskFileReviewSubmissions.Add(saved);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Receipt(saved);
    }

    public async Task<TaskFileReviewReceipt?> ReadAsync(Guid projectId, Guid taskId, Guid requestId, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        if (project?.Tasks.Any(task => task.Id == taskId) != true) throw new KeyNotFoundException();
        var row = await Find(taskId, requestId, token);
        return row is null ? null : Receipt(row);
    }

    private Task<TaskFileReviewSubmissionRecord?> Find(Guid taskId, Guid requestId, CancellationToken token) =>
        db.TaskFileReviewSubmissions.AsNoTracking().SingleOrDefaultAsync(row => row.TaskId == taskId && row.RequestId == requestId, token);

    private static TaskFileReviewReceipt Receipt(TaskFileReviewSubmissionRecord row) => new(row.RequestId, row.RunId, row.StageExecutionId,
        row.InteractionId, row.FeedbackArtifactId, JsonSerializer.Deserialize<SubmitTaskFileReview>(row.RequestJson, Json)!.CommentIds, row.SubmittedAt);

    private static void Validate(SubmitTaskFileReview request)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRunId == Guid.Empty || request.StageExecutionId == Guid.Empty || request.InteractionId == Guid.Empty ||
            request.CommentIds is null || request.CommentIds.Count is < 1 or > 20 || request.CommentIds.Any(id => id == Guid.Empty) ||
            request.CommentIds.Distinct().Count() != request.CommentIds.Count)
            throw new ArgumentException("Укажите RequestId, текущие run/execution/interaction и от 1 до 20 уникальных Comment ID.");
    }
}
