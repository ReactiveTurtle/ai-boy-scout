using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed partial class TaskAnalysisTools
{
    public async Task<object> ProgressAsync(int fileId, string section, int after, CancellationToken token)
    {
        if (after < -1) throw new ArgumentException("Начните after=-1, затем используйте nextAfter.");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await DemandAsync(db, token);
        var file = await FileAsync(db, fileId, token); TaskAnalysisEntries.DemandSection(file.Path, section);
        var rows = await db.TaskAnalysisEntries.AsNoTracking().Where(row => row.AnalysisId == analysisId && row.FileId == fileId &&
            row.Section == section && row.Index > after).OrderBy(row => row.Index).Take(21).ToArrayAsync(token);
        return new { fileId, file.SnapshotId, file.Path, file.Sha256, section, entries = rows.Take(20), nextAfter = rows.Length > 20 ? (int?)rows[19].Index : null,
            note = "Только сохранённый прогресс текстовых записей; пустая выборка не означает отсутствие исходных данных. " +
                "Reviewed — вывод о представлении записи, не о файле/картинке. Pending продолжайте с ReadThrough; прочитанную запись ещё нужно содержательно разобрать." };
    }

    public async Task<object> EntryReviewAsync(int fileId, string section, int index, string status, string note, CancellationToken token)
    {
        if (index < 0 || status is not ("Reviewed" or "Blocked") || string.IsNullOrWhiteSpace(note) || note.Length > 4000)
            throw new ArgumentException("Нужны index >= 0, Reviewed/Blocked и конкретный вывод/причина (1–4000 символов).");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var analysis = await DemandAsync(db, token);
        var file = await FileAsync(db, fileId, token); TaskAnalysisEntries.DemandSection(file.Path, section);
        var row = await db.TaskAnalysisEntries.AsNoTracking().SingleOrDefaultAsync(row => row.AnalysisId == analysisId && row.FileId == fileId &&
            row.Section == section && row.Index == index, token) ?? throw new ArgumentException("Запись ещё не выдавалась инструментом.");
        if (status == "Reviewed")
        {
            if (row.ReadThrough != row.Characters) throw new ArgumentException("Текстовое представление записи ещё не прочитано целиком.");
            // Independently recheck original bytes AND the current renderer before accepting a substantive review.
            await VerifiedBytesAsync(analysis, file, token);
            await TextAsync(analysis, file, token);
            cachedJson ??= JsonDocument.Parse(cachedText!);
            var entry = TaskAnalysisEntries.Read(cachedJson.RootElement, file.Path, section, "", index, 0, 1).Entry;
            if (entry is null || entry.Index != index || row.Representation != TaskAnalysisEntries.Representation ||
                row.SourcePointer != entry.SourcePointer || row.RepresentationSha256 != entry.RepresentationSha256 || row.Characters != entry.TotalCharacters)
                throw new InvalidDataException("Источник или представление записи изменились; прежний прогресс не подтверждает новый разбор.");
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = await db.TaskAnalysisEntries.Where(item => item.AnalysisId == analysisId && item.FileId == fileId && item.Section == section && item.Index == index &&
                item.RepresentationSha256 == row.RepresentationSha256 && (status == "Blocked" || item.ReadThrough == item.Characters) &&
                db.TaskAnalyses.Any(analysis => analysis.Id == analysisId && analysis.Status == "Analyzing" && analysis.LeaseOwner == owner && analysis.LeaseUntil > now))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReviewStatus, status).SetProperty(item => item.ReviewNote, note.Trim()), token);
        if (changed != 1) throw new UnauthorizedAccessException("Доступ отозван либо прогресс записи изменился.");
        return new { fileId, section, index, file.SnapshotId, file.Path, file.Sha256, row.SourcePointer, row.Representation, row.RepresentationSha256,
            reviewStatus = status, note = note.Trim() };
    }

    private async Task<TaskAnalysisEntryRecord> RecordEntryReadAsync(TodoGraphDbContext db, TaskAnalysisFileRecord file, string section, AnalysisEntryFragment entry, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var representation = TaskAnalysisEntries.Representation;
        var initial = entry.Offset == 0 ? entry.End : 0;
        // The lease predicate covers insertion AND update atomically. A tail read never fills a missing prefix.
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO task_analysis_entries (AnalysisId, FileId, Section, "Index", SourcePointer, Representation, RepresentationSha256, Characters, ReadThrough, ReviewStatus)
            SELECT {analysisId}, {file.FileId}, {section}, {entry.Index}, {entry.SourcePointer}, {representation}, {entry.RepresentationSha256}, {entry.TotalCharacters}, {initial}, 'Pending'
            WHERE EXISTS (SELECT 1 FROM task_analyses WHERE Id = {analysisId} AND Status = 'Analyzing' AND LeaseOwner = {owner} AND LeaseUntil > {now})
            ON CONFLICT (AnalysisId, FileId, Section, "Index") DO UPDATE SET ReadThrough =
                CASE WHEN {entry.Offset} <= ReadThrough AND {entry.End} > ReadThrough THEN {entry.End} ELSE ReadThrough END
            WHERE SourcePointer = excluded.SourcePointer AND Representation = excluded.Representation AND RepresentationSha256 = excluded.RepresentationSha256 AND Characters = excluded.Characters
            """, token);
        if (changed != 1) throw new InvalidOperationException("Доступ отозван или представление изменилось; старый прогресс не переносится на другой источник/формат.");
        return await db.TaskAnalysisEntries.AsNoTracking().SingleAsync(row => row.AnalysisId == analysisId && row.FileId == file.FileId && row.Section == section && row.Index == entry.Index, token);
    }

    private Task<TaskAnalysisFileRecord> FileAsync(TodoGraphDbContext db, int fileId, CancellationToken token) =>
        db.TaskAnalysisFiles.AsNoTracking().SingleAsync(item => item.AnalysisId == analysisId && item.FileId == fileId, token);
}
