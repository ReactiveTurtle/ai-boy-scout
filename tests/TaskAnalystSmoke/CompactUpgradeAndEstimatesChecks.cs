using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class CompactUpgradeAndEstimatesChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Guid project, Guid task, long originalId, string path,
        Func<long, Task<TaskAnalysisDetail>> detail, Func<long, bool, Task> pump, CancellationToken token)
    {
        long sourceId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var original = await db.TaskAnalyses.AsNoTracking().SingleAsync(x => x.Id == originalId, token);
            var source = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = original.RunId, RequestId = Guid.NewGuid(), Cumulative = true,
                ProjectionVersion = 1, Status = "Paused", SnapshotId = original.SnapshotId, InputJson = original.InputJson,
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-3), BudgetStartedAt = DateTimeOffset.UtcNow.AddDays(-2), Report = "V1 preserved draft", PassLimit = 100, MinuteLimit = 30 };
            db.TaskAnalyses.Add(source); await db.SaveChangesAsync(token); sourceId = source.Id;
            foreach (var file in await db.TaskAnalysisFiles.AsNoTracking().Where(x => x.AnalysisId == originalId).ToArrayAsync(token))
                db.TaskAnalysisFiles.Add(new() { AnalysisId = sourceId, FileId = file.FileId, SnapshotId = file.SnapshotId, Path = file.Path, Sha256 = file.Sha256,
                    Characters = file.Characters, ProjectionCharacters = file.Characters, ProjectionSha256 = new string('A', 64), AnalysisThrough = Math.Min(100, file.Characters) });
            for (var index = 0; index < 3; index++)
                db.TaskAnalysisPasses.Add(new() { AnalysisId = sourceId, Kind = "Review", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow.AddDays(-2),
                    CompletedAt = index < 2 ? DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(index) : DateTimeOffset.UtcNow,
                    CycleStartedAt = index < 2 ? DateTimeOffset.UtcNow.Date.AddDays(-2) : DateTimeOffset.UtcNow.Date,
                    ProcessingMilliseconds = 5000 + index * 1000, Conclusion = $"V1_NOTE_{index}_END", SourcesJson = JsonSerializer.Serialize(new[] {
                        new TaskAnalysisSlice(1, original.SnapshotId!.Value, "todograph.json", new string('A',64), new string('B',64), 0, 10000, 100000) }, TaskAnalysisEvidence.Json) });
            await db.SaveChangesAsync(token);
        }
        var old = await detail(sourceId); var estimate = old.Progress!.Estimate!;
        Check(old.CanOptimize && estimate.Samples == 3 && estimate.RemainingHighSeconds > 0 && estimate.CycleRemainingSeconds == null,
            "Old paused work exposes explicit optimization, recent measured rate and no ticking paused-cycle countdown");
        Check(estimate.RemainingHighSeconds < 86400, "Days of pause/queue time do not become model time");
        var oldFiles = JsonSerializer.Serialize(old.Files);
        using var accepted = await http.PostAsJsonAsync(path + $"/{sourceId}/continue", new ContinueTaskAnalysis(Guid.NewGuid()), token);
        Check(accepted.StatusCode == HttpStatusCode.Accepted, "Explicit v1 paused upgrade accepted");
        var child = (await accepted.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
        var childDetail = await detail(child.Id);
        Check(child.ProjectionVersion == 2 && child.SnapshotId == old.Analysis.SnapshotId && child.ContinuationOfId == sourceId &&
            childDetail.Files.All(x => x.AnalysisThrough == 0 && x.ProjectionCharacters == null), "Linked v2 successor pins source but never copies v1 projection offsets");
        using var retried = await http.PostAsJsonAsync(path + $"/{sourceId}/continue", new ContinueTaskAnalysis(Guid.NewGuid()), token);
        Check((await retried.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!.Id == child.Id, "Optimization creates only one successor across retries");
        await pump(child.Id, false);
        var completed = await detail(child.Id);
        for (var index = 0; index < 3; index++) Check(completed.Report!.Contains($"V1_NOTE_{index}_END"), "Every previous packet conclusion participates as historical data");
        var after = await detail(sourceId);
        Check(after.Report == old.Report && JsonSerializer.Serialize(after.Files) == oldFiles && !after.Progress!.CanResume && !after.CanOptimize,
            "Old notes/report/source coverage are immutable; parent cannot resume behind its optimized successor");
        using var forbidden = await http.PostAsJsonAsync(path + $"/{sourceId}/resume", new TaskAnalysisControlRequest(Guid.NewGuid(), after.Analysis.Revision), token);
        Check(forbidden.StatusCode == HttpStatusCode.Conflict, "API also fences legacy resume after successor, not just UI");
        Console.WriteLine("PASS: exact v1 -> linked v2 upgrade, ALL prior notes, fresh projection coverage, rate-based ETA excluding manual pauses and idempotent parent fencing.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
