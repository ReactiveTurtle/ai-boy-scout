using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class RangeFullReplay
{
    public static async Task RunAsync(IServiceProvider services, Wire wire, Chats chats, MaterialSnapshotStore store,
        Guid project, Guid task, Guid run, string root, string sourceDirectory, CancellationToken token)
    {
        var source = Path.GetFullPath(sourceDirectory);
        var manifest = JsonSerializer.Deserialize<MaterialSnapshot>(await File.ReadAllTextAsync(Path.Combine(source, "manifest.json"), token), TaskAnalysisEvidence.Json)!;
        var copy = manifest with { ProjectId = project, TaskId = task, RunId = run };
        foreach (var entry in manifest.Files.Where(f => TaskAnalysisEvidence.TextMaterial(f.Path)))
        {
            var path = Path.GetFullPath(Path.Combine(source, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
            Check(path.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Pinned path cannot escape immutable snapshot.");
            var bytes = await File.ReadAllBytesAsync(path, token);
            Check(Convert.ToHexString(SHA256.HashData(bytes)) == entry.Sha256 && bytes.LongLength == entry.Bytes, "Actual original SHA/length, not fixture substitution.");
            await store.WriteAsync(copy, entry.Path, bytes, token);
        }
        await store.SaveAsync(copy, token);
        var rootChat = await chats.CreateAsync(new("Full private controlled range replay", root, null), token);
        long id;
        await using (var s = services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), SnapshotId = copy.Id,
                ChatId = rootChat.ChatId, Cumulative = true, CumulativeInitialized = true, ProjectionVersion = 3, Status = "Paused", CreatedAt = DateTimeOffset.UtcNow,
                InputJson = JsonSerializer.Serialize(new TaskAnalysisInput(new ProcessDto(Guid.NewGuid(), "Controlled full corpus", false, "openai/gpt-6.1-sol", "high", null, []), root, manifest.CreatedAt, true, []), TaskAnalysisEvidence.Json) };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token); id = row.Id;
            var index = 0;
            foreach (var entry in manifest.Files.Where(f => TaskAnalysisEvidence.TextMaterial(f.Path)))
            {
                var bytes = await store.ReadFileAsync(copy, entry.Path, token);
                db.TaskAnalysisFiles.Add(new() { AnalysisId = id, FileId = ++index, SnapshotId = copy.Id, Path = entry.Path, Sha256 = entry.Sha256, Characters = new UTF8Encoding(false, true).GetCharCount(bytes!) });
            }
            await db.SaveChangesAsync(token);
            var prepared = await db.TaskAnalysisFiles.Where(f => f.AnalysisId == id).ToArrayAsync(token);
            await services.GetRequiredService<TaskAnalysisProjection>().PrepareSharedAsync(row, prepared, token);
            await db.SaveChangesAsync(token);
            await s.ServiceProvider.GetRequiredService<TaskAnalysisRangeControl>().EnableAsync(project, task, id, new(Guid.NewGuid(), row.Revision), token);
        }
        long units = 0, dataCharacters = 0; int reviews = 0; var emitted = new HashSet<string>();
        wire.CumulativeHandler = (context, _, ct) =>
        {
            using var doc = JsonDocument.Parse(context); var packet = doc.RootElement;
            if (packet.GetProperty("mode").GetString() != "Review") return Task.FromResult(JsonSerializer.Serialize(new { conclusion = "CONTROLLED full-corpus ALL-note synthesis; NOT model findings.", blockedReason = (string?)null }));
            var content = packet.GetProperty("content"); var evidence = content.GetProperty("evidence").EnumerateArray().ToArray();
            var contexts = content.GetProperty("sharedContext").EnumerateArray().ToArray();
            Check(evidence.Sum(e => e.GetProperty("text").GetString()!.Length) <= 96000 && contexts.Sum(c => c.GetProperty("conclusion").GetString()!.Length) <= 24000, "Actual variable canonical contexts/caps before adapter invocation.");
            bool Covers(JsonElement s, TaskAnalysisSharedOrigin o) => s.GetProperty("fileId").GetInt32() == o.FileId && s.GetProperty("snapshotId").GetGuid() == o.SnapshotId &&
                s.GetProperty("sourceSha256").GetString() == o.SourceSha256 && s.GetProperty("offset").GetInt32() <= o.Offset && s.GetProperty("end").GetInt32() >= o.End;
            foreach (var e in evidence)
            {
                var binding = e.GetProperty("source"); var offset = binding.GetProperty("offset").GetInt32();
                foreach (var line in e.GetProperty("text").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    lock (emitted) Check(emitted.Add(binding.GetProperty("fileId").GetInt32() + ":" + offset), "No duplicated source unit across any slots/cycles.");
                    Interlocked.Increment(ref units); Interlocked.Add(ref dataCharacters, line.Length + 1); offset += line.Length + 1;
                    using var unit = JsonDocument.Parse(line);
                    if (TaskAnalysisSharedProjection.Origin(unit.RootElement) is { } origin)
                        Check(evidence.Any(p => Covers(p.GetProperty("source"), origin)) || contexts.Any(n => n.GetProperty("sources").EnumerateArray().Any(s => Covers(s, origin))), "Every alias receives canonical bytes or accepted source-bound note, never a bare hash.");
                }
                Check(offset == binding.GetProperty("end").GetInt32(), "Whole-unit input exactly spans the reserved source range.");
            }
            var number = Interlocked.Increment(ref reviews);
            return Task.FromResult(JsonSerializer.Serialize(new { conclusion = "CONTROLLED Review " + number + "; not semantic findings. " + new string('д', 3000 + number % 4 * 1200), blockedReason = (string?)null }));
        };
        var cycles = new List<int>();
        for (var visit = 0; visit < 1500; visit++)
        {
            await using var s = services.CreateAsyncScope(); var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token);
            if (row.Status is "Completed" or "Partial") { cycles.Add(row.BudgetPasses); break; }
            if (row.Status == "Paused")
            {
                if (visit > 0) { Check(row.BudgetPasses == 100, "Only explicit fixture100-call cycles, no error hidden by resume: " + row.PauseReason); cycles.Add(row.BudgetPasses); }
                await s.ServiceProvider.GetRequiredService<TaskAnalysisControl>().ApplyAsync(project, task, id, "resume", new(Guid.NewGuid(), row.Revision), token);
            }
            await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(id, token);
            if (visit % 50 == 0) Console.WriteLine($"Full production range replay: visit{visit}, reviews{reviews}, units{units}.");
        }
        await using (var s = services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.TaskAnalyses.SingleAsync(a => a.Id == id, token);
            var files = await db.TaskAnalysisFiles.Where(f => f.AnalysisId == id).ToArrayAsync(token);
            Check(row.Status == "Completed" && files.Length == 832 && units == 25841 && dataCharacters == 39602293 && files.All(f => f.AnalysisThrough == f.ProjectionCharacters), "Actual full832/25841/39602293 across production planner/native adapter/storage, no holes or reread.");
            var passes = await db.TaskAnalysisPasses.Where(p => p.AnalysisId == id).ToArrayAsync(token);
            var rootPass = passes.Single(p => p.ParentPassId == null && p.Kind == "Synthesis");
            foreach (var review in passes.Where(p => p.Kind == "Review"))
            {
                var seen = new HashSet<long>(); var current = review;
                while (current.ParentPassId != null) { Check(seen.Add(current.Id), "No synthesis cycle."); current = passes.Single(p => p.Id == current.ParentPassId); }
                Check(current.Id == rootPass.Id, "EVERY Review leaf contributes to final synthesis exactly once.");
            }
            await File.WriteAllTextAsync(Path.Combine(root, "range-full-result.json"), JsonSerializer.Serialize(new { status = "PASS", id, files = files.Length, units, dataCharacters, reviews, cycles,
                liveModelCalls = 0, sourceWrites = 0, limitation = "Full production/native-adapter/storage controlled replay with variable synthetic conclusions; NOT real model semantics/latency." }), token);
        }
        Console.WriteLine("PASS full production range replay832files/25841units/39602293chars, canonical contexts,100budgetcycles,ALL-note synthesis; actual modelcalls0.");
    }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
