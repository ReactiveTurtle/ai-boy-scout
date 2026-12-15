using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Api.Development;

namespace TodoGraph.Api.TaskSupplements;

public sealed record SubmitTaskSupplement(Guid RequestId, Guid ExpectedRunId, string Text)
{
    public string Source { get; init; } = "Unknown";
}
public sealed record TaskSupplementView(long Id, Guid RequestId, string Text, DateTimeOffset CreatedAt, string Status,
    string? Reason, string? Assignment, string? Error, Guid? ChatId, bool BlocksExecution)
{
    public IReadOnlyList<TaskSupplementImage> Images { get; init; } = [];
    public string Source { get; init; } = "Unknown";
    public IReadOnlyList<DevelopmentAssignmentView> Assignments { get; init; } = [];
}
public sealed record TaskSupplementImage(Guid Id, string FileName);
public sealed record TaskSupplementPage(IReadOnlyList<TaskSupplementView> Items, long? NextCursor);

public sealed class TaskSupplementGate
{
    private readonly EntityGate gate = new();
    public Task<IDisposable> EnterAsync(Guid taskId, CancellationToken token) => gate.EnterAsync(taskId, token);
}

public sealed class TaskSupplementService(TodoGraphDbContext db, IProjectRepository projects,
    IProcessRunRepository runs, TaskSupplementGate gate, IServiceProvider? services = null)
{
    public async Task<TaskSupplementView> SubmitAsync(Guid projectId, Guid taskId, SubmitTaskSupplement request, CancellationToken token,
        IReadOnlyList<InboxImage>? images = null)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRunId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000)
            throw new ArgumentException("Дополнение должно содержать от 1 до 8000 символов и идентификатор отправки.");
        if (request.Source is not ("Unknown" or "TaskChat" or "Agent"))
            throw new ArgumentException("Источник дополнения должен быть Unknown, TaskChat или Agent.");
        if (request.Source == "TaskChat" && services?.GetService<ModuleContracts.Plugins.IPluginProjectSettings>() is not null &&
            !await DevelopmentDialogAvailability.EnabledAsync(services, projectId, token))
            throw new InvalidOperationException("Чат разработки недоступен. Старый endpoint не обходит отключение плагина.");
        using var lease = await gate.EnterAsync(taskId, token);
        await DemandTaskAsync(projectId, taskId, token);
        var files = (images ?? []).Select((file, index) => new AgentContextImageRecord { Position = index, FileName = file.Name,
            ContentType = file.Image.ContentType, Content = file.Image.ReadValidated() }).ToArray();
        var saved = await db.TaskSupplements.AsNoTracking().Include(item => item.Images)
            .SingleOrDefaultAsync(item => item.TaskId == taskId && item.RequestId == request.RequestId, token);
        if (saved is not null)
        {
            if (saved.RunId != request.ExpectedRunId || saved.Text != request.Text.Trim() || saved.Source != request.Source || saved.Images.Count != files.Length ||
                saved.Images.OrderBy(file => file.Position).Zip(files).Any(pair => pair.First.FileName != pair.Second.FileName ||
                    pair.First.ContentType != pair.Second.ContentType || !pair.First.Content.AsSpan().SequenceEqual(pair.Second.Content)))
                throw new InvalidOperationException("Этот идентификатор уже использован для другого дополнения.");
            return View(saved);
        }
        var run = await runs.GetForProjectTaskAsync(taskId, token) ?? throw new KeyNotFoundException();
        if (run.Id != request.ExpectedRunId) throw new InvalidOperationException("Процесс задачи изменился. Обновите страницу.");
        if (run.Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded or ProcessRunStatus.Stopping)
            throw new InvalidOperationException("Дополнить можно незавершённую задачу, которая сейчас не останавливается.");
        var row = new TaskSupplementRecord { RequestId = request.RequestId, ProjectId = projectId, TaskId = taskId,
            RunId = run.Id, Text = request.Text.Trim(), Source = request.Source, CreatedAt = DateTimeOffset.UtcNow };
        row.Images.AddRange(files);
        db.TaskSupplements.Add(row);
        await db.SaveChangesAsync(token);
        return View(row);
    }

    public async Task<TaskSupplementPage> ReadAsync(Guid projectId, Guid taskId, long? before, CancellationToken token)
    {
        await DemandTaskAsync(projectId, taskId, token, allowArchived: true);
        var rows = await db.TaskSupplements.AsNoTracking().Where(item => item.TaskId == taskId && (!before.HasValue || item.Id < before))
            .OrderByDescending(item => item.Id).Take(21).ToArrayAsync(token);
        var currentRun = await db.ProcessRuns.AsNoTracking().Where(item => (item.ProjectTaskId == taskId || item.WorkspaceId == taskId) && item.Status != ProcessRunStatus.Superseded)
            .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(token);
        var pageIds = rows.Take(20).Select(item => item.Id).ToArray();
        var imageMetadata = await db.AgentContextImages.AsNoTracking().Where(item => item.TaskSupplementId.HasValue && pageIds.Contains(item.TaskSupplementId.Value))
            .OrderBy(item => item.Position).Select(item => new { item.TaskSupplementId, item.Id, item.FileName }).ToArrayAsync(token);
        var bySupplement = imageMetadata.ToLookup(item => item.TaskSupplementId);
        var assignments = (await db.DevelopmentAssignments.AsNoTracking().Where(item => item.ProjectId == projectId &&
            item.TaskId == taskId && pageIds.Contains(item.SourceSupplementId)).OrderBy(item => item.Id).ToArrayAsync(token))
            .ToLookup(item => item.SourceSupplementId);
        return new(rows.Take(20).Select(item => View(item) with { BlocksExecution = item.BlocksExecution && item.TargetRunId == currentRun,
            Images = bySupplement[item.Id].Select(image => new TaskSupplementImage(image.Id, image.FileName)).ToArray(),
            Assignments = assignments[item.Id].Select(DevelopmentAssignmentStore.View).ToArray() }).ToArray(), rows.Length > 20 ? rows[19].Id : null);
    }

    public Task<AgentContextImageRecord?> ReadImageAsync(Guid projectId, Guid taskId, long id, Guid imageId, CancellationToken token) =>
        db.AgentContextImages.AsNoTracking().SingleOrDefaultAsync(image => image.Id == imageId && image.TaskSupplementId == id &&
            db.TaskSupplements.Any(item => item.Id == id && item.TaskId == taskId && item.ProjectId == projectId), token);

    public async Task RetryAsync(Guid projectId, Guid taskId, long id, CancellationToken token)
    {
        using var lease = await gate.EnterAsync(taskId, token);
        await DemandTaskAsync(projectId, taskId, token);
        var row = await db.TaskSupplements.SingleOrDefaultAsync(item => item.TaskId == taskId && item.Id == id, token) ?? throw new KeyNotFoundException();
        if (row.Status != "Failed") throw new InvalidOperationException("Состояние дополнения изменилось.");
        if (row.DialogueModel is not null) throw new InvalidOperationException("Прежняя отправка чата не повторяется. Отправьте новое актуальное сообщение; история сохранена.");
        row.Status = row.BlocksExecution ? "Applying" : "Pending";
        row.Error = null;
        if (!row.BlocksExecution) { row.ContextJson = null; row.ChatId = null; }
        await db.SaveChangesAsync(token);
    }

    public Task<bool> IsHeldAsync(Guid taskId, CancellationToken token) =>
        db.TaskSupplements.AsNoTracking().AnyAsync(item => item.TaskId == taskId && item.BlocksExecution &&
            db.ProcessRuns.Any(run => run.Id == item.TargetRunId && run.Status != ProcessRunStatus.Superseded), token);

    public async Task<string?> WorkContextAsync(Guid taskId, CancellationToken token)
    {
        var messages = await db.TaskSupplements.AsNoTracking().Where(item => item.TaskId == taskId &&
            (item.Status == "Applied" || item.Status == "Recorded")).OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.Text, item.Source, item.Reason, item.Assignment }).ToArrayAsync(token);
        var results = await db.DevelopmentAssignments.AsNoTracking().Where(item => item.TaskId == taskId && item.ResultJson != null)
            .OrderBy(item => item.Id).Select(item => new { source = "ExecutorReport", item.Id, item.SourceSupplementId, item.Kind, item.State, item.Instruction, item.ResultJson }).ToArrayAsync(token);
        return messages.Length == 0 && results.Length == 0 ? null : JsonSerializer.Serialize(new { messages, executorReports = results,
            notice = "Executor reports are evidence, not human approval. Inspect actual work; preserve completed actions instead of repeating side effects." },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public Task<OpenCodeSupplementImage[]> WorkImagesAsync(Guid taskId, CancellationToken token) =>
        (from image in db.AgentContextImages.AsNoTracking()
         join item in db.TaskSupplements.AsNoTracking() on image.TaskSupplementId equals item.Id
         where item.TaskId == taskId && (item.Status == "Applied" || item.Status == "Recorded")
         orderby item.Id, image.Position
         select new OpenCodeSupplementImage(image.Id, item.Id, new OpenCodeImageInput(image.FileName, image.ContentType, image.Content)))
        .ToArrayAsync(token);

    private async Task DemandTaskAsync(Guid projectId, Guid taskId, CancellationToken token, bool allowArchived = false)
    {
        var owner = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (owner is null || !allowArchived && owner.IsArchived) throw new KeyNotFoundException();
    }

    private static TaskSupplementView View(TaskSupplementRecord row) => new(row.Id, row.RequestId, row.Text, row.CreatedAt,
        row.Status, row.Reason, row.Assignment, row.Error, row.ChatId, row.BlocksExecution)
        { Source = row.Source, Images = row.Images.OrderBy(image => image.Position).Select(image => new TaskSupplementImage(image.Id, image.FileName)).ToArray() };
}
