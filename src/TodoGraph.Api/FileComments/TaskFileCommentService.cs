using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.FileComments;

public sealed class TaskFileCommentService(TodoGraphDbContext db, IProjectRepository projects,
    IProcessRunRepository runs, IGitDiffReader diff)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TaskFileCommentDetail> AddAsync(Guid projectId, Guid taskId, SubmitTaskFileComment request, CancellationToken token)
    {
        Validate(request);
        var (project, task) = await DemandTask(projectId, taskId, token);
        var text = request.Text.Trim();
        var saved = await FindRequest(taskId, request.RequestId, token);
        if (saved is not null) return Replay(saved, request, text);
        if (task.IsArchived) throw new InvalidOperationException("Архивную задачу можно только читать.");
        var run = await runs.GetForProjectTaskAsync(taskId, token);
        if (run?.Id != request.ExpectedRunId) throw new InvalidOperationException("Процесс задачи изменился. Обновите страницу.");
        var directory = run?.WorkingDirectory ?? run?.WorktreePath ?? task.WorktreePath;
        var snapshot = await diff.ReadAsync(project.FullPath, directory, task.ParentBranch, false, token);
        if (snapshot.State != "Ready" || snapshot.Version is null)
            throw new InvalidOperationException("Diff сейчас недоступен. Комментарий не сохранён; перечитайте изменения.");
        var file = snapshot.Files.SingleOrDefault(item => item.Id == request.FileId);
        if (file?.Version is null || file.Version != request.ExpectedVersion)
            throw new InvalidOperationException("Версия файла или база Diff изменилась. Перечитайте файл перед сохранением комментария.");
        var target = new TaskFileCommentTarget(run?.Id, snapshot.CapturedAt, snapshot.BaseRef!, snapshot.BaseCommit!, snapshot.Version,
            file.Id, file.Path, file.OldPath, file.Status, file.Source, file.Kind, file.Message, file.Version,
            request.Line is { } line ? TaskFileCommentLineValidator.Read(file, line) : null);
        var targetJson = JsonSerializer.Serialize(target, Json);
        var id = Guid.NewGuid(); var createdAt = DateTimeOffset.UtcNow;
        // Git is observed before this short transaction. This insert checks task/run atomically,
        // but cannot prevent an external editor/Git process from changing content after the observation.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO task_file_comments (Id, RequestId, ProjectId, TaskId, Text, TargetJson, Patch, CreatedAt)
            SELECT {id}, {request.RequestId}, {projectId}, {taskId}, {text}, {targetJson}, {file.Patch}, {createdAt}
            FROM project_tasks AS task
            WHERE task.Id = {taskId} AND task.ProjectId = {projectId} AND task.IsArchived = 0
              AND (SELECT run.Id FROM process_runs AS run
                   WHERE run.ProjectTaskId = task.Id AND run.Status <> 'Superseded') IS {request.ExpectedRunId}
            ON CONFLICT(TaskId, RequestId) DO NOTHING
            """, token);
        saved = await FindRequest(taskId, request.RequestId, token);
        if (saved is null) throw new InvalidOperationException("Задача или её процесс изменились. Комментарий не сохранён; обновите страницу.");
        var result = Replay(saved, request, text);
        if (changed == 1)
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET UpdatedAt = {createdAt} WHERE Id = {taskId}", token);
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<TaskFileCommentPage> ReadAsync(Guid projectId, Guid taskId, long? before, CancellationToken token)
    {
        if (before is <= 0) throw new ArgumentException("Курсор истории должен быть положительным.");
        await DemandTask(projectId, taskId, token);
        // History needs metadata and text, not 50 potentially large patches. The detail GET loads one patch explicitly.
        var rows = await db.TaskFileComments.AsNoTracking().Where(row => row.ProjectId == projectId && row.TaskId == taskId &&
            (!before.HasValue || row.Sequence < before)).OrderByDescending(row => row.Sequence).Take(51)
            .Select(row => new { row.Sequence, row.Id, row.Text, row.CreatedAt, row.TargetJson }).ToArrayAsync(token);
        return new(rows.Take(50).Select(row => new TaskFileCommentView(row.Id, row.Text, row.CreatedAt, Target(row.TargetJson))).ToArray(),
            rows.Length > 50 ? rows[49].Sequence : null);
    }

    public async Task<TaskFileCommentDetail?> ReadOneAsync(Guid projectId, Guid taskId, Guid id, CancellationToken token)
    {
        await DemandTask(projectId, taskId, token);
        var row = await db.TaskFileComments.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.TaskId == taskId && row.Id == id, token);
        return row is null ? null : Detail(row);
    }

    private Task<TaskFileCommentRecord?> FindRequest(Guid taskId, Guid requestId, CancellationToken token) =>
        db.TaskFileComments.AsNoTracking().SingleOrDefaultAsync(row => row.TaskId == taskId && row.RequestId == requestId, token);

    private async Task<(Project Project, ProjectTask Task)> DemandTask(Guid projectId, Guid taskId, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        return task is null ? throw new KeyNotFoundException() : (project!, task);
    }

    private static TaskFileCommentTarget Target(string json) => JsonSerializer.Deserialize<TaskFileCommentTarget>(json, Json)
        ?? throw new InvalidOperationException("Сохранённый контекст комментария недоступен.");
    private static TaskFileCommentDetail Detail(TaskFileCommentRecord row) => new(row.Id, row.Text, row.CreatedAt, Target(row.TargetJson), row.Patch);
    private static TaskFileCommentDetail Replay(TaskFileCommentRecord row, SubmitTaskFileComment request, string text)
    {
        var detail = Detail(row);
        if (detail.Text != text || detail.Target.RunId != request.ExpectedRunId || detail.Target.FileId != request.FileId || detail.Target.FileVersion != request.ExpectedVersion ||
            detail.Target.Line?.Side != request.Line?.Side || detail.Target.Line?.Number != request.Line?.Number)
            throw new InvalidOperationException("Этот RequestId уже использован для другого комментария. Сохраните исходные аргументы запроса.");
        return detail;
    }

    private static void Validate(SubmitTaskFileComment request)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRunId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000)
            throw new ArgumentException("Укажите RequestId и текст комментария от 1 до 8000 символов.");
        if (request.Line is { } line && (line.Side is not ("Old" or "New") || line.Number <= 0))
            throw new ArgumentException("Укажите сторону Old/New и положительный номер строки файла, не номер строки patch.");
        var version = request.ExpectedVersion;
        if (string.IsNullOrEmpty(request.FileId) || request.FileId.Length > 32768 || version?.Id is null || version.Id.Length != 67 ||
            !version.Id.StartsWith("v1:", StringComparison.Ordinal) || !version.Id[3..].All(Uri.IsHexDigit) ||
            version.Kind is not ("ContentFingerprint" or "MetadataOnly"))
            throw new ArgumentException("Укажите точный fileId и version из показанного сервером Diff.");
    }
}
