using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisControlRequest(Guid RequestId, int ExpectedRevision);
public sealed record TaskAnalysisNote(long Id, string Kind, string Conclusion, string? BlockedReason, string[] Sources, string? ChatUrl)
{
    public long? CompletionSequence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TaskAnalysisRepairProvenance? OutputRepair { get; init; }
}
public sealed record TaskAnalysisRepairProvenance(string OriginalAnswerUrl, string OriginalAnswerSha256, string? ChatUrl);
public sealed record TaskAnalysisOriginalAnswer(long AnalysisId, long PassId, int? Attempt, string Sha256, string Answer, string? ChatUrl);
public sealed record TaskAnalysisNotes(IReadOnlyList<TaskAnalysisNote> Items, long? NextCursor)
{
    public long? NextCompletionCursor { get; init; }
}

public sealed class TaskAnalysisControl(TodoGraphDbContext db, TaskAnalysisPolicy? policy = null)
{
    public async Task<TaskAnalysisView?> ApplyAsync(Guid project, Guid task, long id, string action, TaskAnalysisControlRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRevision < 0) throw new ArgumentException("Нужны непустой RequestId и актуальная версия анализа.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var row = await db.TaskAnalyses.SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == project && x.TaskId == task, token);
        if (row is null) return null;
        if (row.Mode != TaskAnalysisNavigationMaterials.Mode && (!row.Cumulative || policy?.NavigationEnabled == true))
            throw new InvalidOperationException("Это архив прежнего сплошного анализа. Запустите новый адресный разбор истории.");
        if (row.ControlRequestId == request.RequestId)
        {
            if (row.ControlAction != action) throw new InvalidOperationException("RequestId уже относится к другому действию.");
            return TaskAnalysisView.From(row);
        }
        if (row.Revision != request.ExpectedRevision) throw new InvalidOperationException("Состояние анализа изменилось. Обновите данные перед новым действием.");
        var previousStatus = row.Status;
        var previousReason = row.PauseReason;
        if (action == "pause" && row.Status == "Analyzing")
        {
            row.PauseRequested = true; row.Status = "Pausing"; row.PauseReason = "Останавливаем текущий пакет по запросу пользователя…";
        }
        else if (action == "resume" && row.Status == "Paused")
        {
            if (row.Mode == TaskAnalysisNavigationMaterials.Mode && await db.TaskAnalysisPasses.AnyAsync(p => p.AnalysisId == id && p.Kind == "Navigation" && (p.Status == "OutcomeUnknown" || p.Status == "CreatingChat" || p.Status == "Rejected"), token))
                throw new InvalidOperationException("Исход шага требует отдельного восстановления. Возобновление не создаёт слепой повтор.");
            if (await db.TaskAnalyses.AnyAsync(x => x.ContinuationOfId == id, token)) throw new InvalidOperationException("У анализа уже есть связанное продолжение. Откройте его вместо повторного запуска прежней очереди.");
            if (await db.TaskAnalyses.AnyAsync(x => x.ActiveTaskId == task && x.Id != id, token)) throw new InvalidOperationException("Другой анализ задачи уже выполняется.");
            row.Status = "Analyzing"; row.ActiveTaskId = task; row.PauseRequested = false; row.PauseReason = null;
            row.BudgetPasses = 0; row.BudgetStartedAt = DateTimeOffset.UtcNow;
        }
        else throw new InvalidOperationException("Действие недоступно в текущем состоянии анализа.");
        row.ControlRequestId = request.RequestId; row.ControlAction = action; row.Revision++;
        if (await db.TaskAnalyses.Where(x => x.Id == id && x.Revision == request.ExpectedRevision && x.Status == previousStatus)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, row.Status).SetProperty(x => x.ActiveTaskId, row.ActiveTaskId)
                    .SetProperty(x => x.PauseRequested, row.PauseRequested).SetProperty(x => x.PauseReason, row.PauseReason)
                    .SetProperty(x => x.BudgetPasses, row.BudgetPasses).SetProperty(x => x.BudgetStartedAt, row.BudgetStartedAt)
                     .SetProperty(x => x.ControlRequestId, row.ControlRequestId).SetProperty(x => x.ControlAction, row.ControlAction)
                      .SetProperty(x => x.ExecutionEpoch, x => x.ExecutionVersion == 2 || x.Mode == TaskAnalysisNavigationMaterials.Mode ? x.ExecutionEpoch + 1 : x.ExecutionEpoch)
                    .SetProperty(x => x.Revision, row.Revision), token) != 1)
            throw new InvalidOperationException("Состояние анализа изменилось; действие не применено.");
        if (action == "resume" && previousReason == TaskAnalysisOutputRepair.LegacyValidationReason)
        {
            // Only this explicit legacy-validation resume authorizes reading the immediately rejected attempt.
            var rejected = await db.TaskAnalysisPasses.Where(x => x.AnalysisId == id && x.Status != "Completed")
                .OrderBy(x => x.Id).FirstOrDefaultAsync(token);
            if (rejected is { Status: "Interrupted", ChatId: not null, OriginalAnswer: null, OutputRepairState: null, Attempt: > 0 })
                await db.TaskAnalysisPasses.Where(x => x.Id == rejected.Id && x.Status == "Interrupted" && x.Attempt == rejected.Attempt &&
                        x.OriginalAnswer == null && x.OutputRepairState == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.OutputRepairState, "RecoverOriginal")
                        .SetProperty(x => x.OriginalAnswerAttempt, rejected.Attempt - 1), token);
        }
        await transaction.CommitAsync(token);
        return TaskAnalysisView.From(row);
    }

    public async Task<TaskAnalysisNotes?> NotesAsync(Guid project, Guid task, long id, long? after, CancellationToken token, long? afterCompletion = null)
    {
        if (after < 0) throw new ArgumentException("Недопустимый курсор.");
        if (afterCompletion < 0 || after != null && afterCompletion != null) throw new ArgumentException("Укажите один вид курсора.");
        if (!await db.TaskAnalyses.AnyAsync(x => x.Id == id && x.ProjectId == project && x.TaskId == task, token)) return null;
        if (afterCompletion != null)
        {
            var accepted = await (from receipt in db.TaskAnalysisReceipts join pass in db.TaskAnalysisPasses on receipt.PassId equals pass.Id
                where receipt.AnalysisId == id && receipt.Id > afterCompletion && pass.Status == "Completed" orderby receipt.Id
                select new { receipt.Id, Pass = pass }).Take(21).ToArrayAsync(token);
            return new(accepted.Take(20).Select(x => new TaskAnalysisNote(x.Pass.Id, x.Pass.Kind, x.Pass.Conclusion!, x.Pass.BlockedReason,
                Sources(x.Pass.Kind, x.Pass.SourcesJson), x.Pass.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null)
                { CompletionSequence = x.Id, OutputRepair = x.Pass.OriginalAnswer == null || x.Pass.OutputRepairState != "Completed" ? null : new(TaskAnalysisOutputRepair.OriginalUrl(id, x.Pass.Id, project, task),
                    TaskAnalysisOutputRepair.Hash(x.Pass.OriginalAnswer), x.Pass.OutputRepairChatId is { } repair ? $"/api/opencode/chats/{repair}" : null) }).ToArray(), null)
                { NextCompletionCursor = accepted.Length > 20 ? accepted[19].Id : null };
        }
        var notes = await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == id && x.Status == "Completed" && (after == null || x.Id > after))
            .OrderBy(x => x.Id).Take(21).ToArrayAsync(token);
        return new(notes.Take(20).Select(x => new TaskAnalysisNote(x.Id, x.Kind, x.Conclusion!, x.BlockedReason,
            Sources(x.Kind, x.SourcesJson), x.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null)
            { OutputRepair = x.OriginalAnswer == null || x.OutputRepairState != "Completed" ? null : new(TaskAnalysisOutputRepair.OriginalUrl(id, x.Id, project, task),
                TaskAnalysisOutputRepair.Hash(x.OriginalAnswer), x.OutputRepairChatId is { } repair ? $"/api/opencode/chats/{repair}" : null) }).ToArray(), notes.Length > 20 ? notes[19].Id : null);
    }

    public async Task<TaskAnalysisOriginalAnswer?> OriginalAsync(Guid project, Guid task, long id, long passId, CancellationToken token)
    {
        var pass = await db.TaskAnalysisPasses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == passId && x.AnalysisId == id &&
            x.OriginalAnswer != null && db.TaskAnalyses.Any(a => a.Id == id && a.ProjectId == project && a.TaskId == task), token);
        return pass?.OriginalAnswer is not { } answer ? null : new(id, passId, pass.OriginalAnswerAttempt, TaskAnalysisOutputRepair.Hash(answer),
            answer, pass.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null);
    }

    private static string[] Sources(string kind, string json)
    {
        if (kind == "Navigation") return JsonSerializer.Deserialize<AnalysisNavigationState>(json, TaskAnalysisEvidence.Json)!.Opened;
        if (kind == "Review") return JsonSerializer.Deserialize<TaskAnalysisSlice[]>(json, TaskAnalysisEvidence.Json)!.Select(x =>
            $"{x.SnapshotId}/{x.Path} · SHA {x.SourceSha256} · проекция {x.ProjectionSha256} [{x.Offset}, {x.End})").ToArray();
        if (kind == "Synthesis") return JsonSerializer.Deserialize<long[]>(json)!.Select(x => $"Сохранённое заключение #{x}").ToArray();
        return ["Историческое заключение прежнего прохода: " + json];
    }
}
