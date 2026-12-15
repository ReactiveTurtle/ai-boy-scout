using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>Caller owns the write transaction: pass, ranges, receipt and contiguous cursor commit together.</summary>
public static class TaskAnalysisRangeStorage
{
    public static async Task ReserveAsync(TodoGraphDbContext db, TaskAnalysisPassRecord pass,
        TaskAnalysisSlice[] slices, IReadOnlyDictionary<int, string> texts, CancellationToken token)
    {
        DemandTransaction(db);
        if (pass.Id <= 0 || pass.Kind != "Review" || slices.Length == 0 ||
            JsonSerializer.Serialize(slices, TaskAnalysisEvidence.Json) != pass.SourcesJson)
            throw new InvalidDataException("Range reservation must match the exact existing Review pass.");
        foreach (var slice in slices)
        {
            var file = await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == pass.AnalysisId && f.FileId == slice.FileId, token);
            var text = texts[slice.FileId];
            if (file.SnapshotId != slice.SnapshotId || file.Path != slice.Path || file.Sha256 != slice.SourceSha256 ||
                file.ProjectionSha256 != slice.ProjectionSha256 || file.ProjectionCharacters != slice.TotalCharacters ||
                text.Length != slice.TotalCharacters || TaskAnalysisOutputRepair.Hash(text) != slice.ProjectionSha256 ||
                slice.Offset < 0 || slice.End <= slice.Offset || slice.End > text.Length ||
                slice.Offset > 0 && text[slice.Offset - 1] != '\n' || text[slice.End - 1] != '\n')
                throw new InvalidDataException("Range pin or whole-unit boundary changed; no coverage accepted.");
            var existing = await db.TaskAnalysisRanges.SingleOrDefaultAsync(r => r.AnalysisId == pass.AnalysisId && r.FileId == slice.FileId && r.Offset == slice.Offset, token);
            if (existing != null)
            {
                if (existing.PassId != pass.Id || existing.End != slice.End || existing.SnapshotId != slice.SnapshotId ||
                    existing.SourceSha256 != slice.SourceSha256 || existing.ProjectionSha256 != slice.ProjectionSha256)
                    throw new InvalidDataException("The interval is already reserved for another immutable binding.");
                continue;
            }
            db.TaskAnalysisRanges.Add(new() { AnalysisId = pass.AnalysisId, PassId = pass.Id, FileId = slice.FileId,
                Offset = slice.Offset, End = slice.End, TotalCharacters = slice.TotalCharacters, SnapshotId = slice.SnapshotId,
                SourceSha256 = slice.SourceSha256, ProjectionSha256 = slice.ProjectionSha256 });
        }
        await db.SaveChangesAsync(token);
    }

    public static async Task ReceiptAsync(TodoGraphDbContext db, TaskAnalysisPassRecord pass, CancellationToken token, bool promote = true)
    {
        DemandTransaction(db);
        if (pass.Status != "Completed" || string.IsNullOrWhiteSpace(pass.Conclusion)) throw new InvalidDataException("A receipt requires a saved completed conclusion.");
        var hash = TaskAnalysisOutputRepair.Hash(pass.InputJson);
        var existing = await db.TaskAnalysisReceipts.SingleOrDefaultAsync(r => r.PassId == pass.Id, token);
        if (existing != null)
        {
            if (existing.AnalysisId != pass.AnalysisId || existing.Attempt != pass.Attempt || existing.InputSha256 != hash)
                throw new InvalidDataException("Completed pass identity changed.");
            return;
        }
        db.TaskAnalysisReceipts.Add(new() { AnalysisId = pass.AnalysisId, PassId = pass.Id, Attempt = pass.Attempt,
            InputSha256 = hash, AcceptedAt = pass.CompletedAt ?? DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(token);
        if (pass.Kind != "Review" || !promote) return;
        var fileIds = await db.TaskAnalysisRanges.Where(r => r.PassId == pass.Id).Select(r => r.FileId).Distinct().ToArrayAsync(token);
        if (fileIds.Length == 0) throw new InvalidDataException("Review receipt has no pinned intervals.");
        foreach (var id in fileIds)
        {
            var file = await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == pass.AnalysisId && f.FileId == id, token);
            var accepted = await (from range in db.TaskAnalysisRanges
                join receipt in db.TaskAnalysisReceipts on range.PassId equals receipt.PassId
                where range.AnalysisId == pass.AnalysisId && range.FileId == id orderby range.Offset select range).ToArrayAsync(token);
            var through = 0;
            foreach (var range in accepted)
            {
                if (range.Offset != through) break;
                through = range.End;
            }
            if (through < file.AnalysisThrough) throw new InvalidDataException("Range receipts cannot remove prior contiguous coverage.");
            file.AnalysisThrough = through;
        }
        await db.SaveChangesAsync(token);
    }

    private static void DemandTransaction(TodoGraphDbContext db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Range storage requires an explicit write transaction.");
    }
}
