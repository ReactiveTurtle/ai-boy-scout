using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Materials;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>The host pins analysis/lease; model arguments can select only integer aliases within that analysis.</summary>
public sealed partial class TaskAnalysisTools(IServiceScopeFactory scopes, MaterialSnapshotStore store, long analysisId, string owner) : IDisposable
{
    // Calls are serialized by the native bridge. Retain only the current verified file, not every task transcript.
    // Otherwise every 16K fragment would reload/hash a potentially 128 MB file (quadratic evidence I/O).
    private int? cachedFileId;
    private string? cachedText;
    private JsonDocument? cachedJson;

    public async Task<object> FilesAsync(int after, CancellationToken token)
    {
        if (after < 0) throw new ArgumentException("after не может быть отрицательным.");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await DemandAsync(db, token);
        var rows = await db.TaskAnalysisFiles.AsNoTracking().Where(item => item.AnalysisId == analysisId && item.FileId > after)
            .OrderBy(item => item.FileId).Take(21).ToArrayAsync(token);
        return new { files = rows.Take(20).Select(item => new { item.FileId, item.SnapshotId, item.Path, item.Sha256,
            item.Characters, item.ReadThrough, item.ReviewStatus, item.ReviewNote }), nextAfter = rows.Length > 20 ? (int?)rows[19].FileId : null };
    }

    public async Task<object> ReadAsync(int fileId, int offset, int length, CancellationToken token)
    {
        if (offset < 0 || length is < 1 or > 16384) throw new ArgumentException("Допустимы offset >= 0 и length от 1 до 16384.");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var analysis = await DemandAsync(db, token);
        var file = await db.TaskAnalysisFiles.AsNoTracking().SingleOrDefaultAsync(item => item.AnalysisId == analysisId && item.FileId == fileId, token)
            ?? throw new ArgumentException("Неизвестный alias материала.");
        if (!TaskAnalysisEvidence.TextMaterial(file.Path)) throw new UnauthorizedAccessException("Этот тип материала недоступен.");
        var text = await TextAsync(analysis, file, token);
        if (text.Length != file.Characters || offset > text.Length) throw new ArgumentException("Недопустимая позиция в материале.");
        var end = offset + Math.Min(length, text.Length - offset);
        // Only a contiguous read prefix counts. Jumping to the end cannot manufacture a fully-read receipt.
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = await db.TaskAnalysisFiles.Where(item => item.AnalysisId == analysisId && item.FileId == fileId &&
                db.TaskAnalyses.Any(row => row.Id == analysisId && row.Status == "Analyzing" && row.LeaseOwner == owner && row.LeaseUntil > now))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReadThrough,
                item => offset <= item.ReadThrough && end > item.ReadThrough ? end : item.ReadThrough), token);
        if (changed != 1) throw new UnauthorizedAccessException("Доступ анализатора отозван.");
        return new { fileId, file.SnapshotId, file.Path, file.Sha256, offset, end, totalCharacters = text.Length,
            text = text[offset..end], note = "Получение фрагмента не является подтверждением содержательного разбора." };
    }

    public async Task<object> EntriesAsync(int fileId, string section, string executionId, int index, int offset, int length, CancellationToken token)
    {
        if (index < 0 || offset < 0 || length is < 1 or > 16384) throw new ArgumentException("Нужны index/offset >= 0, length от 1 до 16384.");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var analysis = await DemandAsync(db, token);
        var file = await db.TaskAnalysisFiles.AsNoTracking().SingleOrDefaultAsync(item => item.AnalysisId == analysisId && item.FileId == fileId, token)
            ?? throw new ArgumentException("Неизвестный alias материала.");
        await TextAsync(analysis, file, token);
        cachedJson ??= JsonDocument.Parse(cachedText!);
        var page = TaskAnalysisEntries.Read(cachedJson.RootElement, file.Path, section, executionId, index, offset, length);
        var progress = page.Entry is { } entry ? await RecordEntryReadAsync(db, file, section, entry, token) : null;
        await DemandAsync(db, token); // Parsing a large source must not outlive the caller's lease.
        return new { fileId, file.SnapshotId, file.Path, file.Sha256, representation = TaskAnalysisEntries.Representation, page, progress,
            note = "Проекция: offsets относятся к представлению записи, sourcePointer — к исходному JSON. Inline base64 заменён ссылками. " +
                "Сохраняется только непрерывное чтение записи; разбор отметьте отдельно. Raw file ReadThrough/ReviewStatus не изменяются; выборка не доказывает полный разбор файла." };
    }

    private async Task<string> TextAsync(TaskAnalysisRecord analysis, TaskAnalysisFileRecord file, CancellationToken token)
    {
        if (cachedFileId != file.FileId)
        {
            cachedFileId = null; cachedText = null; cachedJson?.Dispose(); cachedJson = null;
            cachedText = new UTF8Encoding(false, true).GetString(await VerifiedBytesAsync(analysis, file, token));
            if (cachedText.Length != file.Characters) throw new InvalidDataException("Размер закреплённого материала изменился.");
            cachedFileId = file.FileId;
        }
        return cachedText!;
    }

    public void Dispose() { cachedJson?.Dispose(); cachedJson = null; cachedText = null; cachedFileId = null; }

    public async Task<object> ReviewAsync(int fileId, string status, string note, CancellationToken token)
    {
        if (status is not ("Reviewed" or "Blocked") || string.IsNullOrWhiteSpace(note) || note.Length > 4000)
            throw new ArgumentException("Нужны Reviewed/Blocked и конкретный вывод либо причина (1–4000 символов).");
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var analysis = await DemandAsync(db, token);
        if (status == "Reviewed")
        {
            var file = await db.TaskAnalysisFiles.AsNoTracking().SingleOrDefaultAsync(item => item.AnalysisId == analysisId &&
                item.FileId == fileId && item.ReadThrough == item.Characters, token)
                ?? throw new ArgumentException("Материал ещё не прочитан целиком.");
            await VerifiedBytesAsync(analysis, file, token); // Recheck once before review, not once per fragment.
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = await db.TaskAnalysisFiles.Where(item => item.AnalysisId == analysisId && item.FileId == fileId &&
                (status == "Blocked" || item.ReadThrough == item.Characters) &&
                db.TaskAnalyses.Any(row => row.Id == analysisId && row.Status == "Analyzing" && row.LeaseOwner == owner && row.LeaseUntil > now))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReviewStatus, status).SetProperty(item => item.ReviewNote, note.Trim()), token);
        if (changed != 1) throw new ArgumentException("Материал отсутствует, доступ отозван или файл ещё не прочитан целиком. Не выдавайте collected за reviewed.");
        return new { fileId, reviewStatus = status, note = note.Trim() };
    }

    private async Task<byte[]> VerifiedBytesAsync(TaskAnalysisRecord analysis, TaskAnalysisFileRecord file, CancellationToken token)
    {
        if (!TaskAnalysisEvidence.TextMaterial(file.Path)) throw new UnauthorizedAccessException("Этот тип материала недоступен.");
        var snapshot = await store.GetAsync(analysis.ProjectId, analysis.TaskId, file.SnapshotId, token)
            ?? throw new InvalidDataException("Сохранённый снимок недоступен.");
        if (snapshot.Files.SingleOrDefault(item => item.Path == file.Path)?.Sha256 != file.Sha256)
            throw new InvalidDataException("Редакция материала изменилась.");
        return await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidDataException("Материал отсутствует.");
    }

    private async Task<TaskAnalysisRecord> DemandAsync(TodoGraphDbContext db, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return await db.TaskAnalyses.AsNoTracking().SingleOrDefaultAsync(row => row.Id == analysisId && row.Status == "Analyzing" &&
            row.LeaseOwner == owner && row.LeaseUntil > now, token) ?? throw new UnauthorizedAccessException("Доступ анализатора отозван.");
    }
}
