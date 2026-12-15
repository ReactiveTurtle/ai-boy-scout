using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class RangeStorageChecks
{
    public static async Task RunAsync(IServiceProvider services, Guid project, Guid task, Guid run, string root, CancellationToken token)
    {
        TodoGraphDbContext Open(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        long id; var snapshot = Guid.NewGuid();
        var lines = new[] { "{\"text\":\"первый\"}\n", "{\"text\":\"second\"}\n", "{\"text\":\"third\"}\n" }; var text = string.Concat(lines);
        var sha = TaskAnalysisOutputRepair.Hash(text); var texts = new Dictionary<int, string> { [1] = text };
        TaskAnalysisSlice Slice(int start, int end) => new(1, snapshot, "private.json", new string('A', 64), sha, start, end, text.Length);
        TaskAnalysisPassRecord Pass(long analysis, TaskAnalysisSlice slice) => new() { AnalysisId = analysis, Kind = "Review", InputJson = "{\"fixture\":true}",
            SourcesJson = JsonSerializer.Serialize(new[] { slice }, TaskAnalysisEvidence.Json), CreatedAt = DateTimeOffset.UtcNow };
        using (var scope = services.CreateScope())
        {
            var db = Open(scope); var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(),
                Status = "Paused", Cumulative = true, ProjectionVersion = 3, CreatedAt = DateTimeOffset.UtcNow, Report = "Preserved serial report", BudgetPasses = 39 };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token); id = row.Id;
            db.TaskAnalysisPasses.Add(new() { AnalysisId = id, Kind = "Historical", Status = "Completed", Conclusion = "ALL former notes retained", InputJson = "{}",
                OriginalAnswer = "unchanged-original", OriginalAnswerAttempt = 0, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
            var before = JsonSerializer.Serialize(await db.TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token));
            var notes = JsonSerializer.Serialize(await db.TaskAnalysisPasses.AsNoTracking().Where(p => p.AnalysisId == id).ToArrayAsync(token));
            var migrations = (await db.Database.GetAppliedMigrationsAsync(token)).ToArray();
            var own = Array.FindIndex(migrations, m => m.EndsWith("AddTaskAnalysisRanges", StringComparison.Ordinal));
            Check(own > 0, "Own additive migration is present in private database.");
            await db.GetService<IMigrator>().MigrateAsync(migrations[own - 1], token);
            await db.Database.MigrateAsync(token); db.ChangeTracker.Clear();
            Check(JsonSerializer.Serialize(await db.TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token)) == before &&
                JsonSerializer.Serialize(await db.TaskAnalysisPasses.AsNoTracking().Where(p => p.AnalysisId == id).ToArrayAsync(token)) == notes,
                "Own migration down/up keeps serial identity/budget/notes/originals unchanged; no opt-in.");
            db.TaskAnalysisFiles.Add(new() { AnalysisId = id, FileId = 1, SnapshotId = snapshot, Path = "private.json", Sha256 = new string('A', 64),
                Characters = text.Length, ProjectionCharacters = text.Length, ProjectionSha256 = sha }); await db.SaveChangesAsync(token);
        }
        var a = Slice(0, lines[0].Length); var b = Slice(a.End, a.End + lines[1].Length); var c = Slice(b.End, text.Length);
        async Task<long> Reserve(TaskAnalysisSlice slice)
        {
            using var scope = services.CreateScope(); var db = Open(scope); await using var tx = await db.Database.BeginTransactionAsync(token);
            var pass = Pass(id, slice); db.TaskAnalysisPasses.Add(pass); await db.SaveChangesAsync(token);
            await TaskAnalysisRangeStorage.ReserveAsync(db, pass, [slice], texts, token); await tx.CommitAsync(token); return pass.Id;
        }
        var first = await Reserve(a); var second = await Reserve(b); var third = await Reserve(c);
        async Task Accept(long passId, bool commit = true)
        {
            using var scope = services.CreateScope(); var db = Open(scope); await using var tx = await db.Database.BeginTransactionAsync(token);
            var pass = await db.TaskAnalysisPasses.SingleAsync(p => p.Id == passId, token); pass.Status = "Completed"; pass.Conclusion = "CONTROLLED receipt " + passId;
            pass.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token); await TaskAnalysisRangeStorage.ReceiptAsync(db, pass, token);
            if (commit) await tx.CommitAsync(token);
        }
        await Accept(second);
        using (var scope = services.CreateScope())
        {
            var db = Open(scope);
            Check((await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == id, token)).AnalysisThrough == 0 && await db.TaskAnalysisReceipts.CountAsync(token) == 1,
                "Out-of-order accepted range survives reopen without skipping the earlier hole.");
        }
        await Accept(first);
        await Accept(third, commit: false);
        using (var scope = services.CreateScope())
        {
            var db = Open(scope);
            Check((await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == id, token)).AnalysisThrough == b.End &&
                (await db.TaskAnalysisPasses.SingleAsync(p => p.Id == third, token)).Status == "Pending", "Crash/rollback cannot leave phantom note/receipt/coverage.");
        }
        await Accept(third); await Accept(third);
        using (var scope = services.CreateScope())
        {
            var db = Open(scope); var receipts = await db.TaskAnalysisReceipts.Where(r => r.AnalysisId == id).OrderBy(r => r.Id).ToArrayAsync(token);
            Check(receipts.Select(r => r.PassId).SequenceEqual(new[] { second, first, third }) && (await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == id, token)).AnalysisThrough == text.Length,
                "Receipt cursor follows actual commit order; duplicate acceptance is idempotent and full coverage exact.");
        }
        await Reject(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token); var partial = Slice(1, a.End); var pass = Pass(id, partial);
            db.TaskAnalysisPasses.Add(pass); await db.SaveChangesAsync(token); await TaskAnalysisRangeStorage.ReserveAsync(db, pass, [partial], texts, token);
        });
        await Reject(async db =>
        {
            var pass = Pass(id, a); db.TaskAnalysisPasses.Add(pass); await db.SaveChangesAsync(token);
            db.TaskAnalysisRanges.Add(new() { AnalysisId = id, FileId = 1, PassId = pass.Id, Offset = 1, End = a.End, TotalCharacters = text.Length,
                SnapshotId = snapshot, SourceSha256 = new string('A', 64), ProjectionSha256 = sha }); await db.SaveChangesAsync(token);
        });
        await Reject(async db => { await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE task_analysis_ranges SET \"End\"={text.Length} WHERE \"PassId\"={first}", token); });
        await Reject(async db =>
        {
            db.TaskAnalysisReceipts.Add(new() { AnalysisId = id + 1000, PassId = first, Attempt = 0, InputSha256 = sha, AcceptedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
        });
        await Reject(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token); var pass = await db.TaskAnalysisPasses.SingleAsync(p => p.Id == first, token);
            pass.InputJson = "changed"; await TaskAnalysisRangeStorage.ReceiptAsync(db, pass, token);
        });
        using (var scope = services.CreateScope())
        {
            var db = Open(scope); var row = await db.TaskAnalyses.SingleAsync(a => a.Id == id, token);
            Check(row.ExecutionVersion == 1 && row.ConcurrencyLimit == 1 && row.BudgetPasses == 39 && row.Report == "Preserved serial report", "Storage alone neither changes execution nor consumes calls.");
        }
        await File.WriteAllTextAsync(Path.Combine(root, "range-storage-result.json"), JsonSerializer.Serialize(new { status = "PASS", id, wholeUnits = 3,
            outOfOrder = true, noHoles = true, migrationRoundtrip = true, rollback = true, immutablePins = true, liveModelCalls = 0 }), token);
        Console.WriteLine("PASS: production range storage, own migration down/up, immutable pins/overlap constraints, out-of-order durable receipts and crash/reopen without cursor holes; serial unchanged.");

        async Task Reject(Func<TodoGraphDbContext, Task> operation)
        {
            using var scope = services.CreateScope(); var db = Open(scope);
            try { await operation(db); } catch (Exception error) when (error is InvalidDataException or DbUpdateException or Microsoft.Data.Sqlite.SqliteException) { return; }
            throw new Exception("Expected range storage rejection.");
        }
    }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
