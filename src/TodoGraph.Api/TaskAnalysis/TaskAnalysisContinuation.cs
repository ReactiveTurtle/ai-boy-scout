using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Materials;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ContinueTaskAnalysis(Guid RequestId);

/// <summary>An explicit, idempotent new pass of frozen evidence, never a task response or a fresh capture.</summary>
public sealed class TaskAnalysisContinuation(TodoGraphDbContext db, MaterialSnapshotStore store, TaskAnalysisPolicy? policy = null)
{
    public async Task<TaskAnalysisRecord?> RequestAsync(Guid project, Guid task, long sourceId, Guid requestId, CancellationToken token)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Нужен непустой RequestId.");
        if (policy?.NavigationEnabled == true) throw new InvalidOperationException("Сплошной анализ оставлен только архивом. Запустите новый адресный разбор истории.");
        if (!await db.Projects.AnyAsync(item => item.Id == project && item.Tasks.Any(value => value.Id == task), token)) return null;
        if (await ExistingAsync(project, task, sourceId, requestId, token) is { } saved) return saved;
        var source = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == sourceId && item.ProjectId == project && item.TaskId == task, token);
        if (source is null) return null;
        var targetVersion = await db.AgentContextImages.AnyAsync(image => image.TaskAnalysisId == sourceId, token)
            ? Math.Min(2, policy?.ProjectionVersion ?? 3) : policy?.ProjectionVersion ?? 3;
        var optimizing = source.Cumulative && source.ProjectionVersion < targetVersion && source.Status == "Paused";
        if ((!optimizing && (source.Cumulative || source.Status != "Partial" || string.IsNullOrWhiteSpace(source.Report))) || source.ActiveTaskId is not null || source.SnapshotId is null || source.InputJson is null)
            throw new InvalidOperationException("Продолжить можно только сохранённый частичный разбор с закреплённым снимком. Для нового среза запустите отдельный анализ.");
        var input = JsonSerializer.Deserialize<TaskAnalysisInput>(source.InputJson, TaskAnalysisEvidence.Json)
            ?? throw new InvalidOperationException("Закреплённый контекст анализа недоступен.");
        var files = await db.TaskAnalysisFiles.AsNoTracking().Where(item => item.AnalysisId == sourceId).ToArrayAsync(token);
        if (!optimizing && !files.Any(file => file.ReviewStatus != "Reviewed")) throw new InvalidOperationException("В этом срезе нет неразобранных файлов. Для новых материалов нужен новый анализ.");
        if (!files.Any(file => file.SnapshotId == source.SnapshotId && file.Path == "todograph.json"))
            throw new InvalidOperationException("Основной снимок не совпадает с закреплёнными файлами анализа.");
        if (await db.TaskAnalyses.AnyAsync(item => item.ActiveTaskId == task, token))
            throw new InvalidOperationException("Другой анализ задачи уже выполняется. Продолжение не запущено.");
        // Validate pinned bytes before reserving work; never silently replace a missing archive with live history.
        foreach (var group in files.GroupBy(file => file.SnapshotId))
        {
            var snapshot = await store.GetAsync(project, task, group.Key, token) ?? throw new InvalidOperationException("Снимок продолжения недоступен. Прежний отчёт сохранён; новый анализ создаётся отдельно.");
            foreach (var file in group)
            {
                if (!TaskAnalysisEvidence.TextMaterial(file.Path) || snapshot.Files.SingleOrDefault(item => item.Path == file.Path)?.Sha256 != file.Sha256)
                    throw new InvalidOperationException("Редакция закреплённого материала изменилась; прежний прогресс нельзя перенести.");
                var bytes = await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidOperationException("Закреплённый материал отсутствует.");
                if (new System.Text.UTF8Encoding(false, true).GetCharCount(bytes) != file.Characters)
                    throw new InvalidOperationException("Размер закреплённого материала изменился.");
            }
        }
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await ExistingAsync(project, task, sourceId, requestId, token) is { } winner) return winner;
        if (await db.TaskAnalyses.AnyAsync(item => item.ActiveTaskId == task, token))
            throw new InvalidOperationException("Другой анализ задачи уже выполняется. Продолжение не запущено.");
        var row = new TaskAnalysisRecord
        {
            RequestId = requestId, ProjectId = project, TaskId = task, RunId = source.RunId, ContinuationOfId = sourceId,
            ActiveTaskId = task, Source = "Manual", Status = "ChatQueued", CreatedAt = DateTimeOffset.UtcNow,
            SnapshotId = source.SnapshotId, Comment = source.Comment,
            Cumulative = policy?.CumulativeEnabled ?? true, PassLimit = policy?.PassLimit ?? 100, MinuteLimit = policy?.MinuteLimit ?? 30,
            ProjectionVersion = targetVersion,
            InputJson = JsonSerializer.Serialize(input with { PreviousPass = new(sourceId, source.Report ?? "Прежний разбор ещё не сохранил отчёт.") }, TaskAnalysisEvidence.Json),
        };
        foreach (var image in await db.AgentContextImages.AsNoTracking().Where(image => image.TaskAnalysisId == sourceId).OrderBy(image => image.Position).ToArrayAsync(token))
            row.Images.Add(new() { FileName = image.FileName, ContentType = image.ContentType, Content = image.Content, Position = image.Position });
        db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token);
        // Exact aliases and hashes are kept. Entry receipts remain independently bound to these frozen file identities.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO task_analysis_files (AnalysisId, FileId, SnapshotId, Path, Sha256, Characters, ReadThrough, ReviewStatus, ReviewNote)
            SELECT {row.Id}, FileId, SnapshotId, Path, Sha256, Characters, ReadThrough, ReviewStatus, ReviewNote FROM task_analysis_files WHERE AnalysisId = {sourceId}
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO task_analysis_entries (AnalysisId, FileId, Section, "Index", SourcePointer, Representation, RepresentationSha256, Characters, ReadThrough, ReviewStatus, ReviewNote)
            SELECT {row.Id}, FileId, Section, "Index", SourcePointer, Representation, RepresentationSha256, Characters, ReadThrough, ReviewStatus, ReviewNote FROM task_analysis_entries WHERE AnalysisId = {sourceId}
            """, token);
        if (optimizing)
        {
            foreach (var note in await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == sourceId && x.Status == "Completed").OrderBy(x => x.Id).ToArrayAsync(token))
                db.TaskAnalysisPasses.Add(new() { AnalysisId = row.Id, Kind = "Historical", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                    CompletedAt = DateTimeOffset.UtcNow, SourcesJson = JsonSerializer.Serialize(new { previousAnalysisId = sourceId, previousPassId = note.Id, note.SourcesJson }, TaskAnalysisEvidence.Json),
                    Conclusion = note.Conclusion + (note.BlockedReason == null ? "" : "\n\nПрежнее ограничение: " + note.BlockedReason),
                    BlockedReason = null }); // An old limitation is historical data, not a newly blocked v2 packet.
            await db.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        return row;
    }

    private async Task<TaskAnalysisRecord?> ExistingAsync(Guid project, Guid task, long sourceId, Guid requestId, CancellationToken token)
    {
        var exact = await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == project && item.TaskId == task && item.RequestId == requestId, token);
        if (exact is not null && exact.ContinuationOfId != sourceId) throw new InvalidOperationException("RequestId уже сохранён для другого действия. Повторите исходный запрос.");
        return exact ?? await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == project && item.TaskId == task && item.ContinuationOfId == sourceId, token);
    }
}
