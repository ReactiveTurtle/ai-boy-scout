using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>GET-only replay of an existing snapshot. No model, live analysis, product tests or live database access.</summary>
static class SnapshotReplayChecks
{
    public static async Task RunAsync(string[] args)
    {
        if (args.Length is not (4 or 6) || !Uri.TryCreate(args[1], UriKind.Absolute, out var taskUrl) || !taskUrl.IsLoopback ||
            taskUrl.Scheme != "http" || !Guid.TryParse(args[2], out var snapshotId) || !Guid.TryParse(args[3], out var executionId))
            throw new ArgumentException("--replay-snapshot <loopback task URL> <existing snapshot GUID> <execution GUID>");
        string? installedApiSha256 = null;
        if (args.Length == 6)
        {
            if (args[4] != "--installed-api") throw new ArgumentException("Expected --installed-api <published DLL>.");
            installedApiSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(args[5])));
            if (installedApiSha256 != Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(TaskAnalysisTools).Assembly.Location))))
                throw new Exception("Test API assembly does not match installed API bytes; do not claim installed scenario verified.");
        }
        var path = taskUrl.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length != 4 || path[0] != "projects" || path[2] != "tasks" ||
            !Guid.TryParse(path[1], out var projectId) || !Guid.TryParse(path[3], out var taskId)) throw new ArgumentException("Invalid task URL.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "opencode", "analysis-entries-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var endpoint = taskUrl.GetLeftPart(UriPartial.Authority) + $"/api/projects/{projectId}/tasks/{taskId}/material-snapshots/{snapshotId}";
        using var http = new HttpClient();
        var snapshot = await http.GetFromJsonAsync<MaterialSnapshot>(endpoint, TaskAnalysisEvidence.Json, token) ?? throw new Exception("Snapshot missing.");
        if (snapshot.Id != snapshotId || snapshot.ProjectId != projectId || snapshot.TaskId != taskId || snapshot.Status is not ("complete" or "partial"))
            throw new Exception("Snapshot ownership/status mismatch.");
        var archivePath = Path.Combine(root, "snapshot.zip");
        using (var response = await http.GetAsync(endpoint + "/download", HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            await using var output = File.Create(archivePath); await response.Content.CopyToAsync(output, token);
        }
        await using (var input = File.OpenRead(archivePath))
            if (input.Length != snapshot.ArchiveBytes || Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != snapshot.ArchiveSha256)
                throw new Exception("Snapshot ZIP integrity failed.");
        var store = new MaterialSnapshotStore(Path.Combine(root, "snapshots"));
        var directory = store.DirectoryFor(projectId, taskId, snapshotId);
        ZipFile.ExtractToDirectory(archivePath, directory);
        var downloaded = await store.GetAsync(projectId, taskId, snapshotId, token) ?? throw new Exception("Manifest missing.");
        // The ZIP manifest is captured before ArchiveSha256 is stamped; content hashes remain authoritative.
        if (downloaded.Id != snapshotId || downloaded.Files.Count != snapshot.Files.Count) throw new Exception("Manifest mismatch.");
        var services = new ServiceCollection().AddLogging().AddDbContext<TodoGraphDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(root, "replay.db")}"));
        await using var provider = services.BuildServiceProvider();
        const string owner = "isolated-snapshot-replay";
        var taskFile = snapshot.Files.Single(file => file.Path == "todograph.json");
        var taskBytes = await store.ReadFileAsync(downloaded, taskFile.Path, token) ?? throw new Exception("Task source missing.");
        using var taskData = JsonDocument.Parse(taskBytes);
        var execution = taskData.RootElement.GetProperty("executions").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == executionId);
        var sessionId = execution.GetProperty("openCodeSessionId").GetString()!;
        var transcript = snapshot.Files.Single(file => file.Path == $"sessions/{sessionId}/transcript.json");
        var transcriptBytes = await store.ReadFileAsync(downloaded, transcript.Path, token) ?? throw new Exception("Transcript missing.");
        var fileRows = new[] { Row(1, taskFile, taskBytes), Row(2, transcript, transcriptBytes) };
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.EnsureCreatedAsync(token);
            var run = new ProcessRunRecord { Id = Guid.NewGuid(), ProjectTaskId = taskId, ProcessId = Guid.NewGuid(), ProcessName = "Isolated snapshot replay", Status = ProcessRunStatus.Running };
            db.ProcessRuns.Add(run);
            db.TaskAnalyses.Add(new() { Id = 1, RequestId = Guid.NewGuid(), ProjectId = projectId, TaskId = taskId, RunId = run.Id,
                Status = "Analyzing", SnapshotId = snapshotId, LeaseOwner = owner, LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() });
            db.TaskAnalysisFiles.AddRange(fileRows); await db.SaveChangesAsync(token);
        }
        using var tools = new TaskAnalysisTools(provider.GetRequiredService<IServiceScopeFactory>(), store, 1, owner);
        var calls = 0; var pointers = new List<object>(); var outputCharacters = 0; var inlineReferences = 0;
        foreach (var section in new[] { "executions", "definitions", "artifacts", "logs" }) await Read(1, section, executionId.ToString());
        await Read(2, "messages", "");
        const string checkpointNote = "Технический replay: текст выдан, но содержательный модельный разбор не запускался. Это checkpoint проверки хранения, не подтверждение качества задачи.";
        await tools.EntryReviewAsync(2, "messages", 0, "Blocked", checkpointNote, token);
        using (var restored = new TaskAnalysisTools(provider.GetRequiredService<IServiceScopeFactory>(), store, 1, owner))
        {
            var checkpoint = JsonSerializer.SerializeToElement(await restored.ProgressAsync(2, "messages", -1, token), TaskAnalysisEvidence.Json).GetProperty("entries")[0];
            if (checkpoint.GetProperty("readThrough").GetInt32() != checkpoint.GetProperty("characters").GetInt32() ||
                checkpoint.GetProperty("reviewStatus").GetString() != "Blocked" || checkpoint.GetProperty("reviewNote").GetString() != checkpointNote)
                throw new Exception("Restored tools lost the exact entry checkpoint or substantive-review boundary.");
        }
        int entryReceipts;
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            if (await db.TaskAnalysisFiles.AnyAsync(file => file.ReadThrough != 0 || file.ReviewStatus != "Pending", token)) throw new Exception("Projection changed source coverage.");
            entryReceipts = await db.TaskAnalysisEntries.CountAsync(token);
            if (entryReceipts != pointers.Count || await db.TaskAnalysisEntries.AnyAsync(entry => entry.ReadThrough != entry.Characters, token))
                throw new Exception("Fully issued projections did not persist exact complete read receipts.");
        }
        // Re-read/hash downloaded originals after projection. Live snapshot was only accessed by GET.
        await store.ReadFileAsync(downloaded, taskFile.Path, token); await store.ReadFileAsync(downloaded, transcript.Path, token);
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", snapshotId, executionId, sessionId,
            calls, outputCharacters, inlineReferences, entryReceipts, restoredCheckpoint = true, sourceCharacters = fileRows.Sum(row => row.Characters), installedApiSha256, records = pointers,
            scope = "Production analysis_entries, existing snapshot via GET, isolated SQLite/lease; no model or live writes. Timing cause remains unknown." }, new JsonSerializerOptions(TaskAnalysisEvidence.Json) { WriteIndented = true }), token);
        Console.WriteLine($"PASS: existing snapshot/execution replay, {calls} bounded calls, {entryReceipts} durable entry receipts/restored checkpoint, source coverage unchanged.");
        Console.WriteLine("Evidence: " + root);

        TaskAnalysisFileRecord Row(int id, MaterialFile file, byte[] bytes) => new() { AnalysisId = 1, FileId = id, SnapshotId = snapshotId,
            Path = file.Path, Sha256 = file.Sha256, Characters = Encoding.UTF8.GetString(bytes).Length };
        async Task Read(int fileId, string section, string filter)
        {
            var index = 0; var offset = 0; var text = new StringBuilder();
            while (true)
            {
                using var result = JsonSerializer.SerializeToDocument(await tools.EntriesAsync(fileId, section, filter, index, offset, 16384, token), TaskAnalysisEvidence.Json);
                calls++; var page = result.RootElement.GetProperty("page"); var entry = page.GetProperty("entry");
                if (entry.ValueKind != JsonValueKind.Null)
                {
                    var fragment = entry.GetProperty("text").GetString()!; outputCharacters += fragment.Length; text.Append(fragment);
                    var complete = entry.GetProperty("end").GetInt32() == entry.GetProperty("totalCharacters").GetInt32();
                    if (complete)
                    {
                        using var record = JsonDocument.Parse(text.ToString());
                        if (text.ToString().Contains("data:image/png;base64,", StringComparison.OrdinalIgnoreCase)) throw new Exception("Inline image escaped projection.");
                        inlineReferences += text.ToString().Split("[inline-base64 omitted;", StringSplitOptions.None).Length - 1;
                        pointers.Add(new { fileId, section, sourcePointer = entry.GetProperty("sourcePointer").GetString(), characters = text.Length });
                        text.Clear();
                    }
                }
                var next = page.GetProperty("next"); if (next.ValueKind == JsonValueKind.Null) break;
                var nextIndex = next.GetProperty("index").GetInt32(); var nextOffset = next.GetProperty("offset").GetInt32();
                if (nextIndex < index || nextIndex == index && nextOffset <= offset) throw new Exception("Non-progressing cursor.");
                index = nextIndex; offset = nextOffset;
            }
        }
    }
}
