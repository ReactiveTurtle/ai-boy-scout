using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class EntryProgressStorageChecks
{
    public static async Task RunAsync(IServiceProvider provider, string root, long sourceAnalysisId, CancellationToken token)
    {
        const string owner = "entry-progress-storage-fixture";
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var store = new MaterialSnapshotStore(Path.Combine(root, "isolated-progress-store"));
        long id;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var original = await db.TaskAnalyses.AsNoTracking().SingleAsync(row => row.Id == sourceAnalysisId, token);
            var snapshot = new MaterialSnapshot(Guid.NewGuid(), original.ProjectId, original.TaskId, original.RunId, "forensic", "complete",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, [], []);
            var text = JsonSerializer.Serialize(new { data = new { messages = Enumerable.Range(0, 25).Select(index => new { id = "msg_" + index,
                text = index == 1 ? new string('я', 20000) : "Historical DATA " + index }) } });
            var file = await store.WriteAsync(snapshot, "sessions/ses_progress_fixture/transcript.json", Encoding.UTF8.GetBytes(text), token);
            await store.SaveAsync(snapshot with { Files = new[] { file } }, token);
            var otherSnapshot = snapshot with { Id = Guid.NewGuid() };
            var other = await store.WriteAsync(otherSnapshot, file.Path, Encoding.UTF8.GetBytes(text), token);
            await store.SaveAsync(otherSnapshot with { Files = new[] { other } }, token);
            var row = new TaskAnalysisRecord { RequestId = Guid.NewGuid(), ProjectId = original.ProjectId, TaskId = original.TaskId, RunId = original.RunId,
                Status = "Analyzing", SnapshotId = snapshot.Id, LeaseOwner = owner, LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token); id = row.Id;
            db.TaskAnalysisFiles.AddRange(new TaskAnalysisFileRecord { AnalysisId = id, FileId = 1, SnapshotId = snapshot.Id, Path = file.Path, Sha256 = file.Sha256, Characters = text.Length },
                new TaskAnalysisFileRecord { AnalysisId = id, FileId = 2, SnapshotId = otherSnapshot.Id, Path = other.Path, Sha256 = other.Sha256, Characters = text.Length });
            await db.SaveChangesAsync(token);
        }
        TaskAnalysisTools NewTools() => new(scopes, store, id, owner);
        JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, TaskAnalysisEvidence.Json);
        int total;
        using (var tools = NewTools())
        {
            var initial = Json(await tools.EntriesAsync(1, "messages", "", 1, 0, 100, token));
            total = initial.GetProperty("page").GetProperty("entry").GetProperty("totalCharacters").GetInt32();
            await tools.EntriesAsync(1, "messages", "", 1, total - 1, 1, token);
        }
        using (var restored = NewTools())
        {
            var saved = Json(await restored.ProgressAsync(1, "messages", -1, token)).GetProperty("entries")[0];
            Check(saved.GetProperty("readThrough").GetInt32() == 100, "Fresh tools resumes partial prefix and ignores tail-only receipt");
            await Denied(() => restored.EntryReviewAsync(1, "messages", 1, "Reviewed", "Not fully read", token));
            for (var offset = 100; offset < total;)
                offset = Json(await restored.EntriesAsync(1, "messages", "", 1, offset, 16384, token)).GetProperty("page").GetProperty("entry").GetProperty("end").GetInt32();
            const string note = "Fixture: msg_1 contains a long historical text; no runtime result is inferred from it.";
            await restored.EntryReviewAsync(1, "messages", 1, "Reviewed", note, token);
            for (var index = 0; index < 25; index++) if (index != 1) await restored.EntriesAsync(1, "messages", "", index, 0, 16384, token);
            var page = Json(await restored.ProgressAsync(1, "messages", -1, token));
            var next = Json(await restored.ProgressAsync(1, "messages", page.GetProperty("nextAfter").GetInt32(), token));
            Check(page.GetProperty("entries").GetArrayLength() == 20 && next.GetProperty("entries").GetArrayLength() == 5 &&
                next.GetProperty("nextAfter").ValueKind == JsonValueKind.Null && next.GetProperty("entries")[0].GetProperty("index").GetInt32() == 20,
                "Entry progress pagination has no missing or duplicate original indices");
            Check(Json(await restored.ProgressAsync(2, "messages", -1, token)).GetProperty("entries").GetArrayLength() == 0,
                "Identical path/content in a different pinned snapshot does not inherit receipts");
            await Denied(() => restored.EntryReviewAsync(2, "messages", 1, "Reviewed", "Foreign source", token));
        }
        using (var third = NewTools())
        {
            var saved = Json(await third.ProgressAsync(1, "messages", -1, token)).GetProperty("entries")[1];
            Check(saved.GetProperty("reviewStatus").GetString() == "Reviewed" && saved.GetProperty("reviewNote").GetString()!.Contains("msg_1"),
                "A second restored tools instance gets substantive note without reissuing the reviewed text");
        }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.TaskAnalysisEntries.Where(row => row.AnalysisId == id && row.FileId == 1 && row.Index == 0)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.RepresentationSha256, "renderer-drift-fixture"), token);
        }
        using (var changed = NewTools())
        {
            await Denied(() => changed.EntriesAsync(1, "messages", "", 0, 0, 16384, token));
            await Denied(() => changed.EntryReviewAsync(1, "messages", 0, "Reviewed", "Wrong representation", token));
            await changed.EntryReviewAsync(1, "messages", 0, "Blocked", "Fixture: renderer hash changed; former receipt cannot accept current representation.", token);
        }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.TaskAnalysisFiles.Where(file => file.AnalysisId == id).AllAsync(file => file.ReadThrough == 0 && file.ReviewStatus == "Pending", token),
                "Entry reading and review never fabricate raw whole-file completion");
            await db.TaskAnalyses.Where(row => row.Id == id).ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseUntil, 0L), token);
        }
        using (var revoked = NewTools())
        {
            await Denied(() => revoked.ProgressAsync(1, "messages", -1, token));
            await Denied(() => revoked.EntryReviewAsync(1, "messages", 1, "Reviewed", "Revoked lease", token));
            await Denied(() => revoked.EntriesAsync(1, "messages", "", 0, 0, 1, token));
        }
        Console.WriteLine("PASS: durable entry checkpoints/review notes, restoration without rereading, pagination, source/renderer/lease fencing; raw scope unchanged.");
    }

    private static async Task Denied(Func<Task<object>> action)
    {
        try { await action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException) { return; }
        throw new Exception("Expected entry progress rejection.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
