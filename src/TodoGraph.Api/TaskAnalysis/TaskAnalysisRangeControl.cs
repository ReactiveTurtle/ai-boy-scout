using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>Explicit paused-only same-ID adoption. No model call, no new budget and no implicit resume.</summary>
public sealed class TaskAnalysisRangeControl(TodoGraphDbContext db, TaskAnalysisProjection projection, TaskAnalysisPacketAgent agent, TaskAnalysisPolicy? policy = null)
{
    public async Task<TaskAnalysisView?> EnableAsync(Guid project, Guid task, long id, TaskAnalysisControlRequest request, CancellationToken token, int concurrency = 4)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedRevision < 0 || concurrency is < 1 or > 4) throw new ArgumentException("Нужны идентификатор, версия и от1до4слотов.");
        if (policy?.NavigationEnabled == true) throw new InvalidOperationException("Прежний сплошной анализ доступен только как архив; новый анализ исследует историю по ссылкам.");
        var row = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.ProjectId == project && a.TaskId == task, token);
        if (row == null) return null;
        if (row.ControlRequestId == request.RequestId && row.ControlAction == "enable-parallel") return TaskAnalysisView.From(row);
        if (row.Revision != request.ExpectedRevision || row.Status != "Paused" || row.ActiveTaskId != null || row.ExecutionVersion != 1 ||
            !row.Cumulative || !row.CumulativeInitialized || row.ProjectionVersion != 3 || row.InputJson == null ||
            row.LeaseUntil > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() || await db.AgentContextImages.AnyAsync(i => i.TaskAnalysisId == id, token) ||
            await db.TaskAnalyses.AnyAsync(a => a.ContinuationOfId == id, token))
            throw new InvalidOperationException("Переход доступен только на проверенной паузе текстового v3 без активного владельца/продолжения.");
        var passes = await db.TaskAnalysisPasses.AsNoTracking().Where(p => p.AnalysisId == id).OrderBy(p => p.Id).ToArrayAsync(token);
        if (passes.Any(p => p.Status is "CreatingChat" or "OutcomeUnknown" || p.OutputRepairState is "CreatingChat" or "Failed" or "RecoverOriginal"))
            throw new InvalidOperationException("Исход создания чата или уплотнения требует отдельного восстановления; новый вызов не создан.");
        foreach (var chat in passes.SelectMany(p => new[] { p.ChatId, p.OutputRepairChatId }).Append(row.ChatId).Where(c => c != null).Select(c => c!.Value).Distinct())
            if (await agent.IsActiveAsync(chat, token)) throw new InvalidOperationException("Есть активный native turn анализа. Дождитесь подтверждённой остановки; переход не выполнен.");
        var files = await db.TaskAnalysisFiles.AsNoTracking().Where(f => f.AnalysisId == id).OrderBy(f => f.FileId).ToArrayAsync(token);
        if (files.Length == 0 || files.Any(f => f.ProjectionCharacters == null || f.ProjectionSha256 == null))
            throw new InvalidOperationException("Сначала завершите штатную подготовку v3-проекции. Переход не изменяет неизвестный coverage.");
        await projection.PrepareSharedAsync(row, files, token);
        var texts = new Dictionary<int, string>();
        foreach (var file in files) texts.Add(file.FileId, (await projection.ReadAsync(row, file, token)).Text);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        if (await db.TaskAnalyses.Where(a => a.Id == id && a.Revision == request.ExpectedRevision && a.Status == "Paused" && a.ActiveTaskId == null && a.ExecutionVersion == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.ExecutionVersion, 2).SetProperty(a => a.ConcurrencyLimit, concurrency)
                .SetProperty(a => a.ExecutionEpoch, a => a.ExecutionEpoch + 1).SetProperty(a => a.Revision, a => a.Revision + 1)
                .SetProperty(a => a.ControlAction, "enable-parallel").SetProperty(a => a.ControlRequestId, request.RequestId), token) != 1)
            throw new InvalidOperationException("Анализ изменился во время проверки; переход не выполнен.");
        foreach (var pass in passes.Where(p => p.Kind == "Review"))
            await TaskAnalysisRangeStorage.ReserveAsync(db, pass, JsonSerializer.Deserialize<TaskAnalysisSlice[]>(pass.SourcesJson, TaskAnalysisEvidence.Json)!, texts, token);
        foreach (var pass in passes.Where(p => p.Status == "Completed")) await TaskAnalysisRangeStorage.ReceiptAsync(db, pass, token, promote: false);
        foreach (var file in files)
        {
            var accepted = await (from r in db.TaskAnalysisRanges join receipt in db.TaskAnalysisReceipts on r.PassId equals receipt.PassId
                where r.AnalysisId == id && r.FileId == file.FileId orderby r.Offset select r).ToArrayAsync(token);
            var end = 0;
            foreach (var range in accepted) { if (range.Offset != end) throw new InvalidDataException("Исторический coverage содержит пробел."); end = range.End; }
            if (end != file.AnalysisThrough) throw new InvalidDataException("Исторический through не совпал с Review receipts; история не заменена.");
        }
        await tx.CommitAsync(token);
        db.ChangeTracker.Clear(); return TaskAnalysisView.From(await db.TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token));
    }
}
