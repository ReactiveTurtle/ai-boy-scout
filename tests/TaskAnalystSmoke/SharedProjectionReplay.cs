using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>Real production planner, private copied evidence/SQLite, synthetic coverage notes only. No model/live DB.</summary>
static class SharedProjectionReplay
{
    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("--shared-projection <snapshot-directory> <new-output-directory>");
        var source = Path.GetFullPath(args[1]); var output = Path.GetFullPath(args[2]);
        Check(output != source && !output.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Output is outside original evidence.");
        Check(!Directory.Exists(output), "Use a new evidence directory, not an earlier result."); Directory.CreateDirectory(output);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15)); var token = timeout.Token;
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(source, "manifest.json"), token);
        var snapshot = JsonSerializer.Deserialize<MaterialSnapshot>(manifestBytes, TaskAnalysisEvidence.Json)!;
        var store = new MaterialSnapshotStore(Path.Combine(output, "snapshots"));
        await store.SaveAsync(snapshot, token);
        var files = new List<TaskAnalysisFileRecord>(); long originalCharacters = 0;
        foreach (var entry in snapshot.Files.Where(entry => TaskAnalysisEvidence.TextMaterial(entry.Path)))
        {
            var full = Path.GetFullPath(Path.Combine(source, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
            Check(full.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Pinned paths cannot escape source snapshot.");
            var bytes = await File.ReadAllBytesAsync(full, token);
            Check(bytes.LongLength == entry.Bytes && Convert.ToHexString(SHA256.HashData(bytes)) == entry.Sha256, "All source SHA and lengths match.");
            var copy = await store.WriteAsync(snapshot, entry.Path, bytes, token);
            Check(copy.Sha256 == entry.Sha256, "Private copy is byte-identical; original is not written.");
            var characters = new UTF8Encoding(false, true).GetCharCount(bytes); originalCharacters += characters;
            files.Add(new() { AnalysisId = 1, FileId = files.Count + 1, SnapshotId = snapshot.Id, Path = entry.Path, Sha256 = entry.Sha256, Characters = characters });
        }
        // Deliberately isolated schema-only simulation: no product task/run is created and no live DB is opened.
        var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite($"Data Source={Path.Combine(output, "planner.db")};Foreign Keys=False").Options;
        await using var db = new TodoGraphDbContext(options); await db.Database.EnsureCreatedAsync(token);
        var row = new TaskAnalysisRecord { Id = 1, ProjectId = snapshot.ProjectId, TaskId = snapshot.TaskId, RunId = snapshot.RunId!.Value,
            RequestId = Guid.NewGuid(), SnapshotId = snapshot.Id, ProjectionVersion = 3, Cumulative = true, Status = "Analyzing", CreatedAt = DateTimeOffset.UtcNow };
        db.TaskAnalyses.Add(row); db.TaskAnalysisFiles.AddRange(files); await db.SaveChangesAsync(token);
        var projection = new TaskAnalysisProjection(store); var clock = Stopwatch.StartNew();
        await projection.PrepareSharedAsync(row, files.ToArray(), token); await db.SaveChangesAsync(token);
        var preparationMilliseconds = clock.ElapsedMilliseconds; var known = files.Sum(file => (long)file.ProjectionCharacters!.Value);
        var input = new TaskAnalysisInput(new ProcessDto(Guid.Empty, "Offline planner fixture", false, "openai/gpt-6.1-sol", "high", "", []),
            output, snapshot.CreatedAt, false, []);
        var packets = 0; long units = 0, aliases = 0, interpretedAliases = 0, totalInputBytes = 0; var maximumInput = 0; var maximumData = 0; var maximumContext = 0;
        using var catalog = JsonDocument.Parse("""{"data":[{"id":"gpt-6.1-sol","providerID":"openai","enabled":true,"status":"active","limit":{"input":500000,"context":628000,"output":128000}}]}""");
        while (files.Any(file => file.AnalysisThrough < file.ProjectionCharacters))
        {
            var plan = await TaskAnalysisSharedPackets.ReadAsync(db, projection, row, files.ToArray(), token);
            Check(plan.Slices.Length > 0, "Canonical dependencies never deadlock a full pinned corpus.");
            var json = TaskAnalysisCumulative.PacketInput(row, "Review", new { evidence = plan.Evidence, sharedContext = plan.SharedContext }, input);
            TaskAnalysisModelBudget.Demand(catalog.RootElement, "openai/gpt-6.1-sol", json, TaskAnalysisPacketAgent.Contract);
            var data = plan.Evidence.Sum(part => part.Text.Length); var context = plan.SharedContext.Sum(note => note.Conclusion.Length);
            Check(data <= 96000 && context <= 24000, "Full production char/context caps.");
            var size = Encoding.UTF8.GetByteCount(json); maximumInput = Math.Max(maximumInput, size); totalInputBytes += size;
            maximumData = Math.Max(maximumData, data); maximumContext = Math.Max(maximumContext, context);
            foreach (var part in plan.Evidence)
            foreach (var line in part.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                units++; using var unit = JsonDocument.Parse(line);
                if (TaskAnalysisSharedProjection.Origin(unit.RootElement) is not { } origin) continue;
                aliases++;
                bool Covers(TaskAnalysisSlice slice) => slice.FileId == origin.FileId && slice.SnapshotId == origin.SnapshotId &&
                    slice.SourceSha256 == origin.SourceSha256 && slice.Offset <= origin.Offset && slice.End >= origin.End;
                var notePresent = plan.SharedContext.Any(note => note.Sources.Any(Covers));
                Check(notePresent || plan.Slices.Any(Covers), "Every alias has canonical bytes OR saved canonical interpretation in the actual model envelope.");
                if (notePresent) interpretedAliases++;
            }
            foreach (var slice in plan.Slices)
            {
                var file = files.Single(file => file.FileId == slice.FileId);
                Check(file.AnalysisThrough == slice.Offset && file.ProjectionSha256 == slice.ProjectionSha256, "No coverage gaps/overlaps.");
                file.AnalysisThrough = slice.End;
                if (slice.End == slice.TotalCharacters) await projection.VerifyCompletionAsync(row, file, token);
            }
            packets++;
            db.TaskAnalysisPasses.Add(new() { AnalysisId = 1, Kind = "Review", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow, SourcesJson = JsonSerializer.Serialize(plan.Slices, TaskAnalysisEvidence.Json),
                Conclusion = $"OFFLINE_SIMULATED_COVERAGE_{packets}: not model findings; dependency-cost fixture.\n" + new string('д', 4900) });
            await db.SaveChangesAsync(token);
            if (packets % 100 == 0) Console.WriteLine($"Production shared planner: {packets} offline packets, {files.Sum(file => (long)file.AnalysisThrough)} / {known} chars.");
        }
        var reconstructedUnits = 0L;
        foreach (var file in files)
        {
            var (text, _) = await new TaskAnalysisProjection(store).ReadAsync(row, file, token);
            reconstructedUnits += text.Count(character => character == '\n');
        }
        Check(units == reconstructedUnits && files.All(file => file.AnalysisThrough == file.ProjectionCharacters), "Every file/unit fully covered exactly once.");
        clock.Stop();
        var result = new { status = "PASS", snapshotId = snapshot.Id, files = files.Count, originalCharacters, sharedCharacters = known,
            reviewPackets = packets, units, aliases, aliasesWithSavedContext = interpretedAliases, maximumInputBytes = maximumInput,
            maximumDataCharacters = maximumData, maximumContextCharacters = maximumContext, totalInputBytes,
            preparationMilliseconds, totalMilliseconds = clock.ElapsedMilliseconds, modelCalls = 0, originalSourceWrites = 0, liveDatabaseAccesses = 0,
            limitation = "Full production planner on private byte-identical source copies; 4900-char synthetic coverage notes simulate dependency context cost, NOT semantic quality or live latency. Catalog fixture mirrors observed limits, not a new live check. Cycle100/30 unchanged." };
        await File.WriteAllTextAsync(Path.Combine(output, "shared-projection-result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine(JsonSerializer.Serialize(result));
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
