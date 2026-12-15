using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class ContinuationChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Guid project, Guid task, long sourceId, long completedId, CancellationToken token)
    {
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        string Url(long id, Guid? owner = null) => $"/api/projects/{owner ?? project}/tasks/{task}/analyses/{id}/continue";
        async Task<TaskAnalysisRecord> Row(long id)
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking().SingleAsync(row => row.Id == id, token);
        }
        async Task<TaskAnalysisView> Post(Guid request)
        {
            using var response = await http.PostAsJsonAsync(Url(sourceId), new ContinueTaskAnalysis(request), token);
            Check(response.StatusCode == HttpStatusCode.Accepted, "Continuation accepted: " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
        }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var source = await db.TaskAnalyses.SingleAsync(row => row.Id == sourceId, token);
            source.Comment = "Fixture: historical focus carried to the linked pass, not a new instruction.";
            var input = JsonSerializer.Deserialize<TaskAnalysisInput>(source.InputJson!, TaskAnalysisEvidence.Json)!;
            source.InputJson = JsonSerializer.Serialize(input with { Comment = source.Comment }, TaskAnalysisEvidence.Json);
            db.AgentContextImages.Add(new() { TaskAnalysisId = sourceId, FileName = "historical.png", ContentType = "image/png", Position = 0,
                Content = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64", token)) });
            await db.SaveChangesAsync(token);
        }
        var original = await Row(sourceId); var oldJson = JsonSerializer.Serialize(original);
        var calls = wire.Calls; var createdContexts = wire.AnalystContexts.Count;
        using (var bad = await http.PostAsJsonAsync(Url(sourceId, Guid.NewGuid()), new ContinueTaskAnalysis(Guid.NewGuid()), token))
            Check(bad.StatusCode == HttpStatusCode.NotFound, "Foreign project cannot continue a task report");
        using (var bad = await http.PostAsJsonAsync(Url(completedId), new ContinueTaskAnalysis(Guid.NewGuid()), token))
            Check(bad.StatusCode == HttpStatusCode.Conflict, "Completed is not a Partial continuation");
        using (var bad = await http.PostAsJsonAsync(Url(sourceId), new ContinueTaskAnalysis(Guid.Empty), token))
            Check(bad.StatusCode == HttpStatusCode.BadRequest, "Empty request rejected");
        using (var bad = await http.PostAsJsonAsync(Url(sourceId), new { requestId = Guid.NewGuid(), comment = "Must not be appended" }, token))
            Check(bad.StatusCode == HttpStatusCode.BadRequest, "Continuation cannot silently change historical focus");

        // Fail after the new row/files/images were inserted: the transaction must retain no partial successor.
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE continuation_fixture_targets (Id INTEGER PRIMARY KEY)", token);
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO continuation_fixture_targets (Id) VALUES ({sourceId})", token);
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER continuation_fixture_failure BEFORE INSERT ON task_analysis_entries WHEN EXISTS (SELECT 1 FROM task_analyses WHERE Id=NEW.AnalysisId AND ContinuationOfId IN (SELECT Id FROM continuation_fixture_targets)) BEGIN SELECT RAISE(ABORT, 'fixture copy failure'); END", token);
        }
        var failed = false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TaskAnalysisContinuation>().RequestAsync(project, task, sourceId, Guid.NewGuid(), token);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19) { failed = true; }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(failed && !await db.TaskAnalyses.AnyAsync(row => row.ContinuationOfId == sourceId || row.ActiveTaskId == task, token), "Failed copy rolls back row/active reservation/files/images together");
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER continuation_fixture_failure", token);
            await db.Database.ExecuteSqlRawAsync("DROP TABLE continuation_fixture_targets", token);
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Post(Guid.NewGuid())));
        var child = results[0]; Check(results.All(row => row.Id == child.Id), "Concurrent requests form one successor, not branches");
        Check(child.ContinuationOfId == sourceId && child.SnapshotId == original.SnapshotId && child.Status == "ChatQueued" && child.ChatId is null && child.AutomaticCompletionRunId is null,
            "Explicit new pass starts from frozen input, not capture or original automatic trigger");
        Check(wire.Calls == calls && wire.AnalystContexts.Count == createdContexts, "POST only schedules; no model or native chat side effect");
        Check((await Post(child.RequestId)).Id == child.Id, "Lost response retry returns the same analysis");
        using (var bad = await http.PostAsJsonAsync(Url(completedId), new ContinueTaskAnalysis(child.RequestId), token))
            Check(bad.StatusCode == HttpStatusCode.Conflict, "Request identity cannot move to another source");
        using (var bad = await http.PostAsJsonAsync($"/api/projects/{project}/tasks/{task}/analyses", new RequestTaskAnalysis(child.RequestId, null), token))
            Check(bad.StatusCode == HttpStatusCode.Conflict, "New-analysis and continuation commands do not share retry identities");
        TaskAnalysisEntryRecord checkpoint;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var parentFiles = await db.TaskAnalysisFiles.AsNoTracking().Where(file => file.AnalysisId == sourceId).OrderBy(file => file.FileId).ToArrayAsync(token);
            var childFiles = await db.TaskAnalysisFiles.AsNoTracking().Where(file => file.AnalysisId == child.Id).OrderBy(file => file.FileId).ToArrayAsync(token);
            Check(parentFiles.Length == childFiles.Length && parentFiles.Zip(childFiles).All(pair => SameFile(pair.First, pair.Second)), "Exact file aliases/source hashes/raw coverage copied");
            checkpoint = await db.TaskAnalysisEntries.AsNoTracking().FirstAsync(row => row.AnalysisId == sourceId && row.ReviewStatus == "Reviewed", token);
            var copied = await db.TaskAnalysisEntries.AsNoTracking().SingleAsync(row => row.AnalysisId == child.Id && row.FileId == checkpoint.FileId && row.Section == checkpoint.Section && row.Index == checkpoint.Index, token);
            Check(copied.ReviewNote == checkpoint.ReviewNote && copied.ReadThrough == checkpoint.ReadThrough && copied.RepresentationSha256 == checkpoint.RepresentationSha256,
                "Concrete entry conclusion and exact representation carried to successor");
        }
        wire.Handler = async (peer, session, ct) =>
        {
            using var context = JsonDocument.Parse(wire.AnalystContexts.Last());
            Check(context.RootElement.GetProperty("previousPass").GetProperty("analysisId").GetInt64() == sourceId &&
                context.RootElement.GetProperty("previousPass").GetProperty("report").GetString() == original.Report,
                "Actual new analyst receives previous immutable report as data before using tools");
            var progress = Wire.Payload(await peer.Tool("analysis_progress", new() { ["fileId"] = checkpoint.FileId, ["section"] = checkpoint.Section, ["after"] = -1 }, session, ct));
            Check(progress["entries"]!.AsArray().Any(row => row?["reviewNote"]?.GetValue<string>() == checkpoint.ReviewNote), "New chat reuses prior analytical note without rereading reviewed text");
            return "# Продолжение fixture\nСохранённый вывод переиспользован; полный набор ещё не разобран. Новые события после среза не проверены.";
        };
        try { await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(child.Id, token); }
        finally { wire.Handler = null; }
        var finished = await Row(child.Id);
        Check(finished.Status == "Partial" && finished.ChatId != original.ChatId && finished.Report!.Contains($"Продолжение анализа #{sourceId}") && wire.Calls == calls + 1,
            "One new chat/turn, historical scope and honest Partial; no collector needed");
        Check(wire.AnalystImages.Last().Single().FileName == "historical.png", "Original user attachment remains available in new pass");
        Check(JsonSerializer.Serialize(await Row(sourceId)) == oldJson, "Original report/input/phase remain byte-for-byte unchanged");
        Check((await Post(Guid.NewGuid())).Id == child.Id && wire.Calls == calls + 1, "Old source never creates a second child even after completion");
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var detail = (await scope.ServiceProvider.GetRequiredService<TaskAnalysisQueue>().GetAsync(project, task, sourceId, token))!;
            Check(!detail.CanContinue && detail.ContinuationId == child.Id, "Historical detail directs to its existing successor");
            var blocker = new TaskAnalysisRecord { RequestId = Guid.NewGuid(), ProjectId = project, TaskId = task, RunId = original.RunId, ActiveTaskId = task };
            db.TaskAnalyses.Add(blocker); await db.SaveChangesAsync(token);
            using var rejected = await http.PostAsJsonAsync(Url(child.Id), new ContinueTaskAnalysis(Guid.NewGuid()), token);
            Check(rejected.StatusCode == HttpStatusCode.Conflict, "Unrelated active analysis prevents another continuation");
            db.TaskAnalyses.Remove(blocker); await db.SaveChangesAsync(token);
            var missing = new TaskAnalysisRecord { RequestId = Guid.NewGuid(), ProjectId = project, TaskId = task, RunId = original.RunId,
                Status = "Partial", SnapshotId = Guid.NewGuid(), InputJson = original.InputJson, Report = "Missing capture fixture" };
            db.TaskAnalyses.Add(missing); await db.SaveChangesAsync(token);
            db.TaskAnalysisFiles.Add(new() { AnalysisId = missing.Id, FileId = 1, SnapshotId = missing.SnapshotId.Value, Path = "todograph.json", Sha256 = new string('A', 64), Characters = 1 });
            await db.SaveChangesAsync(token);
            using var absent = await http.PostAsJsonAsync(Url(missing.Id), new ContinueTaskAnalysis(Guid.NewGuid()), token);
            Check(absent.StatusCode == HttpStatusCode.Conflict && !await db.TaskAnalyses.AnyAsync(row => row.ContinuationOfId == missing.Id, token), "Missing snapshot never recaptures live history or reserves model work");
        }
        Console.WriteLine("PASS: explicit linked Partial continuation, atomic exact progress/image transfer, concurrency/retry guards, new analyst context and immutable historical report.");
    }

    private static bool SameFile(TaskAnalysisFileRecord a, TaskAnalysisFileRecord b) => a.FileId == b.FileId && a.SnapshotId == b.SnapshotId &&
        a.Path == b.Path && a.Sha256 == b.Sha256 && a.Characters == b.Characters && a.ReadThrough == b.ReadThrough && a.ReviewStatus == b.ReviewStatus && a.ReviewNote == b.ReviewNote;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
