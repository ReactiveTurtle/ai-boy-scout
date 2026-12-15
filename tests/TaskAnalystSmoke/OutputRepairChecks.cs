using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class OutputRepairChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Chats chats, Guid project, Guid task,
        long templateId, Func<long, Task<TaskAnalysisDetail>> detail, string root, bool browser, CancellationToken token)
    {
        var previous = wire.CumulativeHandler; var previousRepair = wire.RepairHandler;
        var path = $"/api/projects/{project}/tasks/{task}/analyses";
        Task Tick(long id, CancellationToken? ct = null) => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services).ProcessAsync(id, ct ?? token);
        async Task Control(long id, string action)
        {
            using var reply = await http.PostAsJsonAsync(path + $"/{id}/{action}", new TaskAnalysisControlRequest(Guid.NewGuid(), (await detail(id)).Analysis.Revision), token);
            reply.EnsureSuccessStatusCode();
        }
        async Task<TaskAnalysisPassRecord> Pass(long id)
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalysisPasses.AsNoTracking().SingleAsync(x => x.AnalysisId == id, token);
        }
        async Task<long> Seed(int limit = 100, string? reason = null)
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var template = await db.TaskAnalyses.AsNoTracking().SingleAsync(x => x.Id == templateId, token);
            var input = JsonSerializer.Deserialize<TaskAnalysisInput>(template.InputJson!, TaskAnalysisEvidence.Json)!;
            input = input with { Profile = input.Profile with { OpenCodeModel = "openai/gpt-6.1-sol" } };
            var chat = await chats.CreateAsync(new("Repair fixture", input.Directory, null), token);
            var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = template.RunId, RequestId = Guid.NewGuid(),
                SnapshotId = template.SnapshotId, ChatId = chat.ChatId, Status = reason == null ? "Analyzing" : "Paused",
                ActiveTaskId = reason == null ? task : null, PauseReason = reason, Cumulative = true, CumulativeInitialized = true, ProjectionVersion = 3,
                InputJson = JsonSerializer.Serialize(input, TaskAnalysisEvidence.Json), CreatedAt = DateTimeOffset.UtcNow,
                BudgetStartedAt = DateTimeOffset.UtcNow, PassLimit = limit, MinuteLimit = 30 };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token);
            var file = new TaskAnalysisFileRecord { AnalysisId = row.Id, FileId = 1, SnapshotId = template.SnapshotId!.Value,
                Path = "fixture.json", Sha256 = new string('A', 64), ProjectionSha256 = new string('B', 64), Characters = 100, ProjectionCharacters = 100 };
            db.TaskAnalysisFiles.Add(file);
            var sources = new[] { new TaskAnalysisSlice(1, file.SnapshotId, file.Path, file.Sha256, file.ProjectionSha256, 0, 20, 100) };
            db.TaskAnalysisPasses.Add(new() { AnalysisId = row.Id, Kind = "Review", ChatId = chat.ChatId, Status = reason == null ? "Pending" : "Interrupted",
                Attempt = reason == null ? 0 : 1, CreatedAt = DateTimeOffset.UtcNow,
                SourcesJson = JsonSerializer.Serialize(sources, TaskAnalysisEvidence.Json),
                InputJson = JsonSerializer.Serialize(new { representation = TaskAnalysisSharedProjection.Format, mode = "Review", secretRawEvidence = "RAW_PACKET_NEVER_REPEAT" }) });
            await db.SaveChangesAsync(token); return row.Id;
        }
        string Raw(int length, string? blocked = null) => JsonSerializer.Serialize(new { conclusion = "ORIGINAL_CITATION_msg_543; " + new string('ж', length - "ORIGINAL_CITATION_msg_543; ".Length - 3) + "END", blockedReason = blocked });
        string Compact(string? blocked = null) => JsonSerializer.Serialize(new { conclusion = "ORIGINAL_CITATION_msg_543; факт и ограничение сохранены.", blockedReason = blocked });
        async Task CheckSuccess(long id, string raw)
        {
            var pass = await Pass(id); var state = await detail(id);
            Check(pass.Status == "Completed" && pass.OutputRepairState == "Completed" && pass.OriginalAnswer == raw && state.Progress!.ProcessedCharacters == 20,
                "Original preserved and only validated repair advances exact coverage once.");
            var notes = (await http.GetFromJsonAsync<TaskAnalysisNotes>(path + $"/{id}/notes", token))!;
            var provenance = notes.Items.Single().OutputRepair!;
            var original = (await http.GetFromJsonAsync<TaskAnalysisOriginalAnswer>(provenance.OriginalAnswerUrl, token))!;
            Check(original.Answer == raw && original.Sha256 == TaskAnalysisOutputRepair.Hash(raw) && provenance.OriginalAnswerSha256 == original.Sha256,
                "Ownership-checked original GET and note SHA preserve exact untruncated answer.");
            using var foreign = await http.GetAsync(provenance.OriginalAnswerUrl.Replace(project.ToString(), Guid.NewGuid().ToString()), token);
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Foreign project cannot read original.");
            await Control(id, "pause"); await Tick(id);
        }
        try
        {
            wire.RepairHandler = (context, _, _) =>
            {
                Check(!context.Contains("RAW_PACKET_NEVER_REPEAT") && !context.Contains("secretRawEvidence"), "Repair input excludes original evidence payload.");
                using var input = JsonDocument.Parse(context); var original = input.RootElement.GetProperty("originalAnswer");
                Check(input.RootElement.GetProperty("sourceBindings").GetArrayLength() == 1 && original.GetProperty("conclusion").GetString()!.Length > 8000,
                    "Repair gets saved answer plus pinned bindings.");
                return Task.FromResult(Compact(original.GetProperty("blockedReason").GetString()));
            };
            foreach (var length in new[] { 8114, 12901 })
            {
                var raw = Raw(length); var id = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(raw);
                var reviews = wire.CumulativeContexts.Count; var repairs = wire.RepairContexts.Count;
                await Tick(id); Check((await Pass(id)).OriginalAnswer == raw && (await detail(id)).Progress!.ProcessedCharacters == 0, "Raw saved before coverage or repair.");
                Check((await detail(id)).Progress!.Phase == "OutputRepair", "Current repair phase visible through real API.");
                if (browser && length == 8114)
                {
                    var fixture = Path.Combine(root, "output-repair-browser-fixture.json");
                    await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = http.BaseAddress + $"projects/{project}/tasks/{task}",
                        analysisId = id, output = root }), token);
                    var start = new ProcessStartInfo("node") { UseShellExecute = false };
                    start.ArgumentList.Add("tests/TaskAnalystSmoke/output-repair-browser.cjs"); start.ArgumentList.Add(fixture);
                    using var chrome = Process.Start(start)!;
                    try { await chrome.WaitForExitAsync(token); }
                    finally { if (!chrome.HasExited) chrome.Kill(entireProcessTree: true); }
                    Check(chrome.ExitCode == 0, "Visible Chrome repair scenario passed.");
                }
                else await Tick(id);
                Check(wire.CumulativeContexts.Count == reviews + 1 && wire.RepairContexts.Count == repairs + 1 && (await detail(id)).Progress!.BudgetPasses == 2,
                    "One raw review plus exactly one separately budgeted formatting dispatch.");
                await CheckSuccess(id, raw);
            }
            // One-call budget pauses with original intact, then resumes just the repair on the SAME pass.
            var budgetId = await Seed(1); var budgetRaw = Raw(12901, "Исходное ограничение"); wire.CumulativeHandler = (_, _, _) => Task.FromResult(budgetRaw);
            await Tick(budgetId); var before = await Pass(budgetId); var rawCalls = wire.CumulativeContexts.Count;
            await Tick(budgetId); Check((await detail(budgetId)).Analysis.Status == "Paused" && (await Pass(budgetId)).OriginalAnswer == budgetRaw, "Budget1 pauses before repair.");
            await Control(budgetId, "resume"); await Tick(budgetId);
            Check((await Pass(budgetId)).Id == before.Id && wire.CumulativeContexts.Count == rawCalls && (await detail(budgetId)).Progress!.BudgetPasses == 1, "Resume reserves repair only, never rereads packet.");
            await CheckSuccess(budgetId, budgetRaw);

            // Legacy packet543 shape: only exact old validation pause + explicit resume can recover attempt0.
            var legacy = await Seed(reason: TaskAnalysisOutputRepair.LegacyValidationReason); var rejected = await Pass(legacy); var legacyRaw = Raw(12901);
            wire.Answers[Chats.Native(rejected.ChatId!.Value) + $"/msg_analysis_packet_{legacy}_{rejected.Id}_0"] = legacyRaw;
            var calls = wire.CumulativeContexts.Count; await Control(legacy, "resume"); await Tick(legacy);
            Check((await Pass(legacy)).OriginalAnswer == legacyRaw && (await Pass(legacy)).OriginalAnswerAttempt == 0 && wire.CumulativeContexts.Count == calls,
                "Explicit legacy resume recovers only rejected attempt0 without another raw dispatch.");
            await Tick(legacy); await CheckSuccess(legacy, legacyRaw);

            var timed = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(Raw(8114)); await Tick(timed);
            await using (var scope = services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(x => x.Id == timed)
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.BudgetStartedAt, DateTimeOffset.UtcNow.AddMinutes(-31)), token);
            var timedCalls = wire.RepairContexts.Count; await Tick(timed);
            Check((await detail(timed)).Analysis.Status == "Paused" && wire.RepairContexts.Count == timedCalls && (await Pass(timed)).OriginalAnswer != null,
                "Expired30-minute cycle cannot dispatch repair or lose original.");

            var pinned = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(Raw(12901)); await Tick(pinned);
            var pinnedPass = await Pass(pinned); pinnedPass.OutputRepairInputJson = TaskAnalysisOutputRepair.Input(pinnedPass);
            foreach (var mutate in new Action<TaskAnalysisPassRecord>[] { p => p.OriginalAnswerAttempt++, p => p.SourcesJson = "[]", p => p.OriginalAnswer += " " })
            {
                var copy = new TaskAnalysisPassRecord { Id = pinnedPass.Id, AnalysisId = pinnedPass.AnalysisId, InputJson = pinnedPass.InputJson,
                    SourcesJson = pinnedPass.SourcesJson, OriginalAnswer = pinnedPass.OriginalAnswer, OriginalAnswerAttempt = pinnedPass.OriginalAnswerAttempt,
                    OutputRepairInputJson = pinnedPass.OutputRepairInputJson };
                mutate(copy);
                try { TaskAnalysisOutputRepair.DemandPinnedInput(copy); throw new Exception("Expected changed pin rejection."); } catch (InvalidDataException) { }
            }
            await Control(pinned, "pause"); await Tick(pinned);

            // A normal user pause must NOT authorize recovery of an earlier (possibly late) oversized answer.
            var manual = await Seed(reason: "Анализ приостановлен пользователем."); var manualPass = await Pass(manual);
            wire.Answers[Chats.Native(manualPass.ChatId!.Value) + $"/msg_analysis_packet_{manual}_{manualPass.Id}_0"] = Raw(12901);
            wire.CumulativeHandler = (_, _, _) => Task.FromResult(Compact()); calls = wire.CumulativeContexts.Count;
            await Control(manual, "resume"); await Tick(manual);
            Check((await Pass(manual)).OriginalAnswer == null && (await Pass(manual)).Status == "Completed" && wire.CumulativeContexts.Count == calls + 1,
                "Ordinary user resume dispatches the current attempt, never recovers arbitrary late attempt0.");
            await Control(manual, "pause"); await Tick(manual);

            // Restart after native repair completion but before receipt consumes the stable saved answer, without a second call/budget.
            var restart = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(Raw(8114)); await Tick(restart);
            using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wire.CumulativeAfterAnswer = host.Cancel;
                try { await Tick(restart, host.Token); throw new Exception("Expected host cancellation."); }
                catch (OperationCanceledException) when (host.IsCancellationRequested) { }
                finally { wire.CumulativeAfterAnswer = null; }
            }
            var repairCalls = wire.RepairContexts.Count; await Tick(restart);
            Check(wire.RepairContexts.Count == repairCalls && (await detail(restart)).Progress!.BudgetPasses == 2 && (await Pass(restart)).ProcessingMilliseconds == null,
                "Recovered repair consumes no new model call/budget or fake instant timing sample.");
            await CheckSuccess(restart, (await Pass(restart)).OriginalAnswer!);

            foreach (var bad in new[] { "not JSON", Raw(12901), Compact("ALTERED") })
            {
                var id = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(Raw(8114)); await Tick(id);
                wire.RepairHandler = (_, _, _) => Task.FromResult(bad); await Tick(id); repairCalls = wire.RepairContexts.Count;
                Check((await detail(id)).Analysis.Status == "Paused" && (await Pass(id)).OutputRepairState == "Failed" && (await detail(id)).Progress!.ProcessedCharacters == 0,
                    "Invalid/oversized/altered-blockedReason repair fails without advancing coverage.");
                await Control(id, "resume"); await Tick(id);
                Check(wire.RepairContexts.Count == repairCalls && (await detail(id)).Analysis.Status == "Paused", "Failed repair never loops on resume.");
            }
            // A late compact result is fenced by a user pause and is never accepted after resume.
            var paused = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult(Raw(8114)); await Tick(paused);
            wire.RepairHandler = async (_, _, _) => { await Control(paused, "pause"); return Compact(); };
            await Tick(paused); await Tick(paused);
            Check((await detail(paused)).Analysis.Status == "Paused" && (await detail(paused)).Progress!.ProcessedCharacters == 0 && (await Pass(paused)).OriginalAnswer != null,
                "Late repair cannot pass user-pause CAS, original retained.");
            repairCalls = wire.RepairContexts.Count; await Control(paused, "resume"); await Tick(paused);
            Check(wire.RepairContexts.Count == repairCalls && (await detail(paused)).Analysis.Status == "Paused", "Late repair not silently reused after user pause.");

            var malformed = await Seed(); wire.CumulativeHandler = (_, _, _) => Task.FromResult("{\"conclusion\":\"short\",\"blockedReason\":null,\"extra\":true}");
            await Tick(malformed); Check((await Pass(malformed)).OriginalAnswer == null && (await detail(malformed)).Analysis.Status == "Paused", "Invalid original is not laundered into output repair.");
            await Control(malformed, "resume"); await Tick(malformed);
            Check((await Pass(malformed)).OriginalAnswer == null && (await detail(malformed)).Analysis.Status == "Paused", "Legacy recovery refuses non-length validation errors without raw resend.");
            Console.WriteLine("PASS: durable output repair8114/12901, no raw reread, exact provenance GET, budgets, explicit legacy recovery, restart, failure and user-pause fencing.");
        }
        finally { wire.CumulativeHandler = previous; wire.RepairHandler = previousRepair; wire.CumulativeAfterAnswer = null; }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
