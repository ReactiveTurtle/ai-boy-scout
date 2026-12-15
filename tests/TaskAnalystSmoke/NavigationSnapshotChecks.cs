using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class NavigationSnapshotChecks
{
    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("--navigation-snapshot <existing snapshot directory>");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var ct = timeout.Token;
        var directory = Path.GetFullPath(args[1]);
        var snapshotId = Guid.Parse(Path.GetFileName(directory)); var task = Guid.Parse(Path.GetFileName(Path.GetDirectoryName(directory)!));
        var project = Guid.Parse(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(directory))!));
        var store = new MaterialSnapshotStore(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(directory)))!);
        var snapshot = await store.GetAsync(project, task, snapshotId, ct) ?? throw new Exception("Snapshot missing.");
        var output = Path.GetFullPath(Path.Combine("artifacts", "navigation-snapshot", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var services = new ServiceCollection().AddLogging().AddDbContext<TodoGraphDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(output, "test.db")}"));
        await using var provider = services.BuildServiceProvider();
        var main = snapshot.Files.Single(f => f.Path == "todograph.json"); var bytes = (await store.ReadFileAsync(snapshot, main.Path, ct))!;
        using var source = JsonDocument.Parse(bytes);
        var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = Guid.NewGuid(), RequestId = Guid.NewGuid(), Mode = TaskAnalysisNavigationMaterials.Mode,
            Status = "Paused", SnapshotId = snapshotId };
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.EnsureCreatedAsync(ct);
            db.ProcessRuns.Add(new() { Id = row.RunId, ProjectTaskId = task, ProcessId = Guid.NewGuid(), ProcessName = "Private read-only source replay" });
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(ct);
            var selected = snapshot.Files.Where(f => f.Path is "todograph.json" or "sessions.json" || f.Path.EndsWith("/transcript.json", StringComparison.Ordinal)).ToArray();
            for (var i = 0; i < selected.Length; i++)
            {
                var file = selected[i]; var content = file.Path == main.Path ? bytes : (await store.ReadFileAsync(snapshot, file.Path, ct))!;
                db.TaskAnalysisFiles.Add(new() { AnalysisId = row.Id, FileId = i + 1, SnapshotId = snapshotId, Path = file.Path, Sha256 = file.Sha256, Characters = Encoding.UTF8.GetCharCount(content) });
            }
            await db.SaveChangesAsync(ct);
        }
        using var reader = new TaskAnalysisNavigationMaterials(provider.GetRequiredService<IServiceScopeFactory>(), store);
        var seen = new HashSet<string>(); var executionLinks = new List<string>(); var sizes = new List<int>(); var page = 0;
        while (true)
        {
            var resource = await reader.ReadAsync(row, TaskAnalysisNavigationMaterials.Root(row) + "history/" + page, ct);
            var text = JsonSerializer.Serialize(resource, TaskAnalysisEvidence.Json); sizes.Add(text.Length);
            var data = JsonSerializer.SerializeToElement(resource.Data, TaskAnalysisEvidence.Json);
            foreach (var entry in data.GetProperty("transitions").EnumerateArray())
            {
                var id = entry.GetProperty("executionId").GetString()!; if (!seen.Add(id)) throw new Exception("Duplicate execution.");
                var index = int.Parse(entry.GetProperty("sourcePointer").GetString()!.Split('/')[2]);
                var original = source.RootElement.GetProperty("executions")[index];
                if (original.GetProperty("id").GetString() != id) throw new Exception("Source pointer mismatch.");
                var measured = original.GetProperty("timingVersion").GetInt32() > 0;
                foreach (var (raw, compact) in new[] { ("processingMilliseconds", "processingSeconds"), ("waitingMilliseconds", "waitingSeconds") })
                    if (measured ? entry.GetProperty(compact).GetDouble() != original.GetProperty(raw).GetDouble() / 1000 : entry.GetProperty(compact).ValueKind != JsonValueKind.Null)
                        throw new Exception("Recorded time mismatch.");
                executionLinks.Add(entry.GetProperty("materialUrl").GetString()!);
            }
            if (data.GetProperty("nextUrl").ValueKind == JsonValueKind.Null) break; page++;
        }
        if (seen.Count != source.RootElement.GetProperty("executions").GetArrayLength() || sizes.Max() > 50000) throw new Exception("Missing executions or noncompact history.");
        var detail = await reader.ReadAsync(row, executionLinks[0], ct);
        foreach (var link in detail.Links.Where(l => l.Contains("/records/"))) await reader.ReadAsync(row, link, ct);
        var sessions = await reader.ReadAsync(row, detail.Links.Single(l => l.Contains("/sessions/")), ct);
        var openedTranscripts = 0;
        foreach (var link in sessions.Links.Where(l => l.Contains("/messages/")).Take(3)) { await reader.ReadAsync(row, link, ct); openedTranscripts++; }
        if (openedTranscripts == 0) throw new Exception("Actual execution-linked transcripts unavailable.");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { status = "PASS", snapshotId, executions = seen.Count, pages = page + 1,
            historyCharacters = sizes, openedTranscripts, liveModelCalls = 0, liveWrites = 0 }, new JsonSerializerOptions { WriteIndented = true }), ct);
        Console.WriteLine($"PASS: frozen snapshot {seen.Count} executions/{page + 1} compact history pages, exact recorded timing/null, execution details and {openedTranscripts} real transcripts. No model/live writes. Evidence: {output}");
    }
}
