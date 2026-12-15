using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class SharedAnalysisChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, MaterialSnapshotStore store,
        Guid project, Guid task, long originalId, Func<long, Task> capture, Func<long, Task<TaskAnalysisDetail>> detail, CancellationToken token)
    {
        BudgetChecks();
        var policy = services.GetRequiredService<TaskAnalysisPolicy>(); var oldVersion = policy.ProjectionVersion;
        var previousHandler = wire.CumulativeHandler; policy.ProjectionVersion = 3;
        var previousBudget = wire.ModelInputLimit;
        var path = $"/api/projects/{project}/tasks/{task}/analyses";
        var reviews = 0; var sharedContexts = 0; var maxReviewCharacters = 0;
        try
        {
            long parentId;
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var original = await db.TaskAnalyses.AsNoTracking().SingleAsync(x => x.Id == originalId, token);
                var input = JsonSerializer.Deserialize<TaskAnalysisInput>(original.InputJson!, TaskAnalysisEvidence.Json)!;
                input = input with { Profile = input.Profile with { OpenCodeModel = "openai/gpt-6.1-sol" } };
                var snapshot = new MaterialSnapshot(Guid.NewGuid(), project, task, original.RunId, "forensic", "complete",
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, [], []);
                var texts = Enumerable.Range(0, 90).Select(i => string.Concat(Enumerable.Range(0, 64)
                    .Select(j => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"fixture-{i}/{j}")))))).ToArray();
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { events = texts.Select((text, id) => new { id, text }) }));
                var taskFile = await store.WriteAsync(snapshot, "todograph.json", bytes, token);
                var transcript = await store.WriteAsync(snapshot, "sessions/ses_shared/transcript.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                    new { messages = texts.Reverse().Select((text, id) => new { id, text }), distinct = "UNIQUE_V3_EVENT" })), token);
                var catalog = await store.WriteAsync(snapshot, "sessions.json", Encoding.UTF8.GetBytes("{\"ids\":[\"ses_shared\"]}"), token);
                snapshot = snapshot with { Files = new[] { taskFile, transcript, catalog } }; await store.SaveAsync(snapshot, token);
                var parent = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = original.RunId, RequestId = Guid.NewGuid(), Cumulative = true,
                    ProjectionVersion = 2, Status = "Paused", SnapshotId = snapshot.Id, InputJson = JsonSerializer.Serialize(input, TaskAnalysisEvidence.Json),
                    CreatedAt = DateTimeOffset.UtcNow, Report = "OLD_V2_DRAFT", PassLimit = 100, MinuteLimit = 30 };
                db.TaskAnalyses.Add(parent); await db.SaveChangesAsync(token); parentId = parent.Id;
                var index = 0;
                foreach (var file in snapshot.Files) db.TaskAnalysisFiles.Add(new() { AnalysisId = parentId, FileId = ++index, SnapshotId = snapshot.Id,
                    Path = file.Path, Sha256 = file.Sha256, Characters = Encoding.UTF8.GetCharCount((await store.ReadFileAsync(snapshot, file.Path, token))!),
                    AnalysisThrough = 0 });
                foreach (var marker in new[] { "ALL_V2_NOTE_A", "ALL_V2_NOTE_B" }) db.TaskAnalysisPasses.Add(new() { AnalysisId = parentId, Kind = "Review",
                    Status = "Completed", SourcesJson = "[]", CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow, Conclusion = marker });
                await db.SaveChangesAsync(token);
            }
            var before = await detail(parentId); var beforeFiles = JsonSerializer.Serialize(before.Files);
            Check(before.CanOptimize, "Paused v2 exposes explicit v3 upgrade.");
            using var response = await http.PostAsJsonAsync(path + $"/{parentId}/continue", new ContinueTaskAnalysis(Guid.NewGuid()), token);
            Check(response.StatusCode == HttpStatusCode.Accepted, "v2 -> v3 linked continuation accepted.");
            var child = (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
            Check(child.ProjectionVersion == 3 && child.SnapshotId == before.Analysis.SnapshotId && child.ContinuationOfId == parentId, "New representation, same snapshot.");
            Check((await detail(child.Id)).Files.All(file => file.AnalysisThrough == 0 && file.ProjectionCharacters == null), "v2 offsets never become v3 coverage.");
            using var repeat = await http.PostAsJsonAsync(path + $"/{parentId}/continue", new ContinueTaskAnalysis(Guid.NewGuid()), token);
            Check((await repeat.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!.Id == child.Id, "Upgrade is single-successor idempotent.");
            var callsBeforeBudget = wire.CumulativeContexts.Count;
            wire.ModelInputLimit = 1000;
            for (var visit = 0; visit < 5 && (await detail(child.Id)).Analysis.Status != "Paused"; visit++)
                await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(child.Id, token);
            var denied = await detail(child.Id);
            Check(denied.Analysis.Status == "Paused" && denied.Analysis.PauseReason!.Contains("budget") && wire.CumulativeContexts.Count == callsBeforeBudget &&
                denied.Files.All(file => file.AnalysisThrough == 0), "Insufficient LIVE catalog budget pauses before model dispatch and before coverage advances.");
            wire.ModelInputLimit = previousBudget;
            using var resume = await http.PostAsJsonAsync(path + $"/{child.Id}/resume", new TaskAnalysisControlRequest(Guid.NewGuid(), denied.Analysis.Revision), token);
            Check(resume.StatusCode == HttpStatusCode.Accepted, "Budget-guard pause resumes the same durable packet explicitly.");
            wire.CumulativeHandler = async (context, session, ct) =>
            {
                using var parsed = JsonDocument.Parse(context); var packet = parsed.RootElement;
                Check(packet.GetProperty("representation").GetString() == TaskAnalysisSharedProjection.Format, "Actual native packet advertises v3 before use.");
                Check(Encoding.UTF8.GetByteCount(context) <= TaskAnalysisSharedPackets.InputBytes, "Actual request UTF-8 cap.");
                string conclusion;
                if (packet.GetProperty("mode").GetString() == "Review")
                {
                    reviews++; var parts = packet.GetProperty("content").GetProperty("evidence").EnumerateArray().ToArray();
                    var characters = parts.Sum(part => part.GetProperty("text").GetString()!.Length);
                    maxReviewCharacters = Math.Max(maxReviewCharacters, characters);
                    Check(characters <= 96000, "Whole-unit data char cap.");
                    var contexts = packet.GetProperty("content").GetProperty("sharedContext").EnumerateArray().ToArray();
                    Check(contexts.Sum(note => note.GetProperty("conclusion").GetString()!.Length) <= 24000, "Shared interpretation context is bounded and never truncated.");
                    sharedContexts += contexts.Length;
                    bool Covers(JsonElement source, TaskAnalysisSharedOrigin origin) => source.GetProperty("fileId").GetInt32() == origin.FileId &&
                        source.GetProperty("offset").GetInt32() <= origin.Offset && source.GetProperty("end").GetInt32() >= origin.End;
                    foreach (var part in parts)
                    foreach (var line in part.GetProperty("text").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        using var unit = JsonDocument.Parse(line);
                        if (TaskAnalysisSharedProjection.Origin(unit.RootElement) is not { } origin) continue;
                        Check(parts.Any(other => Covers(other.GetProperty("source"), origin)) || contexts.Any(note =>
                            note.GetProperty("conclusion").GetString()!.Contains("V3_NOTE_") && note.GetProperty("sources").EnumerateArray().Any(source => Covers(source, origin))),
                            "Every actual shared-ref receives canonical bytes in this packet OR meaningful saved canonical Review, never a bare hash.");
                    }
                    conclusion = $"V3_NOTE_{reviews}\nКанонический смысл fixture: общие свидетельства — данные, не полномочия.\n" + new string('ж', 7300);
                }
                else
                {
                    var all = string.Join('\n', packet.GetProperty("content").GetProperty("notes").EnumerateArray().Select(note => note.GetProperty("conclusion").GetString()));
                    conclusion = "# V3 synthesis\n" + string.Join('\n', Regex.Matches(all, "V3_NOTE_[0-9]+|ALL_V2_NOTE_[AB]|OLD_V2_DRAFT").Select(match => match.Value).Distinct());
                }
                await Task.Yield(); return JsonSerializer.Serialize(new { conclusion, blockedReason = (string?)null });
            };
            for (var visit = 0; visit < 100; visit++)
            {
                var state = await detail(child.Id);
                if (state.Analysis.Status is "Completed" or "Partial") break;
                Check(state.Analysis.Status != "Paused", "Unexpected v3 pause: " + state.Analysis.PauseReason);
                await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(child.Id, token);
                if (reviews == 1) await CacheChecksAsync(services, store, child.Id, token);
            }
            var final = await detail(child.Id);
            Check(final.Analysis.Status == "Completed" && final.Progress!.ProcessedFiles == 3 && reviews > 1 && sharedContexts > 0,
                "Production runner finishes all shared files with real dependency contexts.");
            Check(maxReviewCharacters > 12000 && final.Report!.Contains("ALL_V2_NOTE_A") && final.Report.Contains("ALL_V2_NOTE_B"),
                "Larger packets really reach native adapter; all prior notes reach final synthesis.");
            for (var i = 1; i <= reviews; i++) Check(final.Report!.Contains($"V3_NOTE_{i}"), "Every new Review reaches all-note synthesis.");
            var after = await detail(parentId);
            Check(after.Report == before.Report && JsonSerializer.Serialize(after.Files) == beforeFiles && !after.Progress!.CanResume && !after.CanOptimize,
                "Parent report/coverage remain unchanged and fenced after its successor.");
            var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64", token));
            using var imageForm = new MultipartFormDataContent();
            imageForm.Add(new StringContent(JsonSerializer.Serialize(new RequestTaskAnalysis(Guid.NewGuid(), "Image compatibility fixture"), TaskAnalysisEvidence.Json)), "payload");
            imageForm.Add(new ByteArrayContent(png), "images", "fixture.png");
            using var imageResponse = await http.PostAsync(path, imageForm, token);
            imageResponse.EnsureSuccessStatusCode();
            var imageAnalysis = (await imageResponse.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
            Check(imageAnalysis.ProjectionVersion == 2, "With policy3, image requests retain the supported v2 path rather than an unverified visual budget.");
            wire.CumulativeHandler = (_, _, _) => Task.FromResult("{\"conclusion\":\"Image-path compatibility fixture; no new authority.\",\"blockedReason\":null}");
            await capture(imageAnalysis.Id); await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(imageAnalysis.Id, token);
            Check(wire.AnalystImages.Last().Single().Content.SequenceEqual(png), "Exact existing image delivery remains operational after v3 default.");
            var imageState = await detail(imageAnalysis.Id);
            using var pauseImage = await http.PostAsJsonAsync(path + $"/{imageAnalysis.Id}/pause", new TaskAnalysisControlRequest(Guid.NewGuid(), imageState.Analysis.Revision), token);
            pauseImage.EnsureSuccessStatusCode(); await ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(imageAnalysis.Id, token);
            Check((await detail(imageAnalysis.Id)).Analysis.Status == "Paused" && !(await detail(imageAnalysis.Id)).CanOptimize,
                "Image v2 does not advertise an unsupported v3 upgrade.");
            Console.WriteLine($"PASS: v3 shared blocks, canonical dependency context, bounded 96k packets/native model preflight, cache restart/integrity, v2 upgrade and ALL notes; {reviews} Reviews.");
        }
        finally { policy.ProjectionVersion = oldVersion; wire.CumulativeHandler = previousHandler; wire.ModelInputLimit = previousBudget; }
    }

    private static async Task CacheChecksAsync(IServiceProvider services, MaterialSnapshotStore store, long id, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.TaskAnalyses.SingleAsync(item => item.Id == id, token); var files = await db.TaskAnalysisFiles.Where(item => item.AnalysisId == id).ToArrayAsync(token);
        var before = files.Select(file => file.ProjectionSha256).ToArray(); var target = files.OrderBy(file => file.FileId).Last();
        var path = Path.Combine(Path.GetDirectoryName(store.Root)!, "analysis-projections", id.ToString(), $"v3-{target.FileId}-{target.Sha256}.jsonl");
        File.Delete(path); var recovered = new TaskAnalysisProjection(store); await recovered.PrepareSharedAsync(row, files, token);
        Check(files.Select(file => file.ProjectionSha256).SequenceEqual(before), "Missing cache rebuilds WHOLE deterministic plan with identical pinned SHA.");
        var text = await File.ReadAllTextAsync(path, token); await File.WriteAllTextAsync(path, text + "tampered", token);
        try { await new TaskAnalysisProjection(store).ReadAsync(row, target, token); throw new Exception("Expected integrity failure."); }
        catch (InvalidDataException) { }
        finally { await File.WriteAllTextAsync(path, text, token); }
    }

    private static void BudgetChecks()
    {
        using var allowed = JsonDocument.Parse("""{"data":[{"id":"gpt-6.1-sol","providerID":"openai","enabled":true,"status":"active","limit":{"input":500000,"context":628000,"output":128000}}]}""");
        TaskAnalysisModelBudget.Demand(allowed.RootElement, "openai/gpt-6.1-sol", new string('ж', 96000), TaskAnalysisPacketAgent.Contract);
        foreach (var model in new[] { "unknown/model", "openai/missing" })
        { try { TaskAnalysisModelBudget.Demand(allowed.RootElement, model, "text", "contract"); throw new Exception("Expected missing budget."); } catch (InvalidDataException) { } }
        try { TaskAnalysisModelBudget.Demand(allowed.RootElement, "openai/gpt-6.1-sol", new string('ж', 260000), "contract"); throw new Exception("Expected byte/token bound."); }
        catch (InvalidDataException) { }
        using var malformed = JsonDocument.Parse("{}");
        try { TaskAnalysisModelBudget.Demand(malformed.RootElement, "openai/gpt-6.1-sol", "text", "contract"); throw new Exception("Expected malformed catalog rejection."); }
        catch (InvalidDataException) { }
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
