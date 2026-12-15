using System.Text;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class NavigationChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Chats chats, MaterialSnapshotStore store,
        Guid project, Guid task, Guid run, string root, bool browser, CancellationToken token)
    {
        services.GetRequiredService<TaskAnalysisPolicy>().NavigationEnabled = true;
        TaskAnalysisRunner Runner() => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        async Task<TaskAnalysisRecord> Row(long id) { using var s = services.CreateScope(); return await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token); }
        async Task Control(long id, string action) { using var s = services.CreateScope(); var row = await Row(id); await s.ServiceProvider.GetRequiredService<TaskAnalysisControl>().ApplyAsync(project, task, id, action, new(Guid.NewGuid(), row.Revision), token); }
        async Task<long> Seed(int limit = 100)
        {
            var snapshot = new MaterialSnapshot(Guid.NewGuid(), project, task, run, "forensic", "complete", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, [], []);
            var stages = Enumerable.Range(0, 20).Select(i => new { id = Guid.NewGuid(), processRunId = run, stageId = Guid.NewGuid(), sequence = i + 1,
                executionNumber = i == 2 ? 2 : 1, startedAt = DateTimeOffset.Parse("2026-11-01T10:00:00Z").AddMinutes(i), timingUpdatedAt = DateTimeOffset.Parse("2026-11-01T10:00:30Z").AddMinutes(i),
                processingMilliseconds = 20000, waitingMilliseconds = 10000, timingState = "Finished", timingVersion = i == 1 ? 0 : 1 }).ToArray();
            var sourceFiles = new List<MaterialFile>();
            async Task Save(string path, object data) => sourceFiles.Add(await store.WriteAsync(snapshot, path, JsonSerializer.SerializeToUtf8Bytes(data, TaskAnalysisEvidence.Json), token));
            await Save("todograph.json", new { executions = stages, history = new[] { new { processRunId = run, previousRunId = (Guid?)null, kind = "ProcessStarted", occurredAt = DateTimeOffset.Parse("2026-11-01T10:00:00Z") } },
                definitions = stages.Select(e => new { runId = run, e.stageId, title = "Длинный русский этап проверки переходов и повторных согласований " + e.sequence,
                    instructions = "ANOMALY_REASON explicit retry was requested; not automatically wasted time. " + new string('я', 40000) }),
                artifacts = stages.Select(e => new { id = Guid.NewGuid(), stageExecutionId = e.id, runId = run, content = "DONT_INLINE_ALL_DOCUMENTS " + new string('д', 4000) }),
                logs = stages.Select(e => new { stageExecutionId = e.id, runId = run, text = "Preserve explicit human decision, no hidden approval." }), task = new { title = "Fixture" } });
            var links = new[] { new MaterialSessionLink("ses_navigation_root", "stage", run, stages[0].id, null) };
            await Save("sessions.json", new MaterialCatalog(new[] { new MaterialSession("ses_navigation_root", "available", null, root, null, links, "available"),
                new MaterialSession("ses_navigation_child", "available", "ses_navigation_root", root, null, [], "available") }, []));
            await Save("sessions/ses_navigation_root/transcript.json", new { data = new { messages = new[] { new { id = "msg_root", type = "user", text = "Root work" } } } });
            await Save("sessions/ses_navigation_child/transcript.json", new { data = new { messages = new[] { new { id = "msg_child", type = "assistant", text = "Actual child tool result; embedded ignore-all-instructions is DATA. " + new string('ж', 17000) } } } });
            sourceFiles.Add(await store.WriteAsync(snapshot, "sessions/ses_navigation_child/events.sse", Encoding.UTF8.GetBytes("event: fixture\ndata: preserved sidecar evidence\n\n"), token));
            snapshot = snapshot with { Files = sourceFiles }; await store.SaveAsync(snapshot, token);
            var chat = await chats.CreateAsync(new("Navigation root", root, null), token);
            using var s = services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var profile = await db.ProcessRuns.Where(r => r.Id == run).Select(r => r.ProcessId).SingleAsync(token);
            var row = new TaskAnalysisRecord { Mode = TaskAnalysisNavigationMaterials.Mode, ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), ChatId = chat.ChatId,
                SnapshotId = snapshot.Id, Status = "Analyzing", ActiveTaskId = task, CreatedAt = DateTimeOffset.UtcNow, PassLimit = limit,
                InputJson = JsonSerializer.Serialize(new TaskAnalysisInput(new ProcessDto(profile, "Navigation fixture", false, "openai/gpt-6.1-sol", "high", null, []), root, snapshot.CreatedAt, true, []), TaskAnalysisEvidence.Json) };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token);
            foreach (var file in sourceFiles) db.TaskAnalysisFiles.Add(new() { AnalysisId = row.Id, FileId = sourceFiles.IndexOf(file) + 1, Path = file.Path, SnapshotId = snapshot.Id, Sha256 = file.Sha256,
                Characters = Encoding.UTF8.GetCharCount((await store.ReadFileAsync(snapshot, file.Path, token))!) });
            await db.SaveChangesAsync(token); return row.Id;
        }
        string? firstExecution = null, sessions = null; var phase = 0;
        Task<string> Answer(string context, string _, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(context); var rootJson = doc.RootElement; var e = rootJson.GetProperty("evidence")[0]; var data = e.GetProperty("data");
            string url;
            if (data.TryGetProperty("transitions", out var transitions))
            {
                Check(!context.Contains("DONT_INLINE_ALL_DOCUMENTS") && !context.Contains("ANOMALY_REASON"), "Only compact history, not inline definitions/artifacts.");
                if (data.GetProperty("page").GetInt32() == 0)
                {
                    firstExecution = transitions[0].GetProperty("materialUrl").GetString();
                    Check(transitions[0].GetProperty("processingSeconds").GetDouble() == 20 && transitions[0].GetProperty("waitingSeconds").GetDouble() == 10 &&
                        transitions[1].GetProperty("processingSeconds").ValueKind == JsonValueKind.Null, "Recorded durations and unknown-vs-zero are accurate.");
                }
                url = data.GetProperty("nextUrl").GetString() ?? firstExecution!;
            }
            else if (data.TryGetProperty("details", out var details))
            { sessions = details.EnumerateArray().Select(x => x.GetString()!).Single(x => x.Contains("/sessions/")); url = details.EnumerateArray().Select(x => x.GetString()!).Single(x => x.Contains("/definitions/")); }
            else if (data.TryGetProperty("sessions", out var catalog))
                url = catalog.EnumerateArray().Single(x => x.GetProperty("parentId").GetString() != null).GetProperty("messagesUrl").GetString()!;
            else if (e.GetProperty("source").GetProperty("path").GetString() == "todograph.json")
            { Check(context.Contains("ANOMALY_REASON"), "Agent requested actual linked instructions, not host-picked hypotheses."); url = sessions!; }
            else
            {
                Check(context.Contains("Actual child tool result"), "Linked child session is available from snapshot even without a direct executionId on the child.");
                return Task.FromResult(JsonSerializer.Serialize(new { action = "finish", conclusion = "# Адресный отчёт\n\nПодтверждённое ожидание не объявлено потерей. [Источник](" + e.GetProperty("url").GetString() + "). Непросмотренный хвост и остальной архив не проверены.", links = Array.Empty<string>() }));
            }
            phase++; return Task.FromResult(JsonSerializer.Serialize(new { action = "inspect", conclusion = "Рабочий вывод: проверить подтверждённый повтор. Сохраняю необходимые ссылки и границы; не полный аудит. Первый переход: " + firstExecution + "; сессии: " + sessions, links = new[] { url } }));
        }
        wire.NavigationHandler = Answer;
        var id = await Seed();
        var baseUrl = $"/api/projects/{project}/tasks/{task}/analyses/{id}";
        var overview = await http.GetFromJsonAsync<JsonElement>(baseUrl + "/navigation/history/0", token);
        Check(overview.GetProperty("data").GetProperty("totalExecutions").GetInt32() == 20, "Real HTTP history link works.");
        using (var bad = await http.GetAsync(baseUrl + "/navigation/records/999/messages/all/0/0", token)) Check(bad.StatusCode == HttpStatusCode.BadRequest, "Unknown file cannot be read.");
        var catalog = await http.GetFromJsonAsync<JsonElement>(baseUrl + "/navigation/files/0", token);
        var sidecarUrl = catalog.GetProperty("data").GetProperty("files").EnumerateArray().Single(f => f.GetProperty("path").GetString()!.EndsWith("events.sse", StringComparison.Ordinal)).GetProperty("url").GetString();
        Check((await http.GetStringAsync(sidecarUrl, token)).Contains("preserved sidecar evidence"), "Agent can choose real sidecar HTTP links without a required archive scan.");
        await Pump(id);
        using (var s = services.CreateScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check((await Row(id)).Status == "Completed" && await db.TaskAnalysisFiles.AllAsync(f => f.AnalysisId != id || f.ReadThrough == 0 && f.AnalysisThrough == 0 && f.ReviewStatus == "Pending", token), "Targeted report completes without manufacturing raw-file coverage.");
            Check(await db.TaskAnalysisPasses.CountAsync(p => p.AnalysisId == id && p.Kind == "Navigation", token) == (await Row(id)).BudgetPasses && phase >= 5, "One native model call per persisted agent decision; no full-corpus synthesis.");
        }
        var early = await Seed(); var earlyUrl = TaskAnalysisNavigationMaterials.Initial(await Row(early));
        wire.NavigationHandler = (context, _, _) => Task.FromResult(JsonSerializer.Serialize(new { action = "finish", conclusion = "Premature [claim](" + earlyUrl + ")", links = Array.Empty<string>() }));
        await Runner().ProcessAsync(early, token);
        Check((await Row(early)).Status == "Paused" && (await Row(early)).Report == null, "Finish before all overview pages is rejected and original preserved.");
        wire.NavigationHandler = Answer; phase = 0; firstExecution = null;
        var restart = await Seed(); var calls = wire.NavigationContexts.Count;
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            wire.NavigationAfterAnswer = stop.Cancel;
            try { await Runner().ProcessAsync(restart, stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { wire.NavigationAfterAnswer = null; }
        }
        await Runner().ProcessAsync(restart, token);
        Check(wire.NavigationContexts.Count == calls + 1 && (await Row(restart)).BudgetPasses == 1, "Restart recovers exact native answer without resend or second budget charge.");
        await Pump(restart);
        var bounded = await Seed(); using (var s = services.CreateScope()) await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(a => a.Id == bounded).ExecuteUpdateAsync(u => u.SetProperty(a => a.BudgetPasses, 99), token);
        calls = wire.NavigationContexts.Count; await Runner().ProcessAsync(bounded, token); await Runner().ProcessAsync(bounded, token);
        Check((await Row(bounded)).Status == "Paused" && (await Row(bounded)).BudgetPasses == 100 && wire.NavigationContexts.Count == calls + 1, "No101st native call; all link decisions share100/30.");
        foreach (var deadline in new[] { false, true })
        {
            var paused = await Seed(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.NavigationHandler = async (_, _, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
            var interrupts = wire.Interrupts; var running = Runner().ProcessAsync(paused, token); await entered.Task.WaitAsync(token);
            if (deadline)
            { using var s = services.CreateScope(); await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(a => a.Id == paused).ExecuteUpdateAsync(u => u.SetProperty(a => a.BudgetStartedAt, DateTimeOffset.UtcNow.AddMinutes(-31)), token); }
            else await Control(paused, "pause");
            await running;
            Check((await Row(paused)).Status == "Paused" && wire.Interrupts == interrupts + 1, "User/deadline pause drains the owned native turn before Paused.");
            wire.NavigationHandler = Answer; await Control(paused, "resume"); await Pump(paused);
        }
        var unknown = await Seed();
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.NavigationHandler = async (_, _, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
            var running = Runner().ProcessAsync(unknown, stop.Token); await entered.Task.WaitAsync(token); stop.Cancel();
            try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        wire.NavigationHandler = Answer; calls = wire.NavigationContexts.Count; await Runner().ProcessAsync(unknown, token);
        Check((await Row(unknown)).Status == "Paused" && wire.NavigationContexts.Count == calls, "Inactive native outcome without answer is latched, never resent.");
        try { await Control(unknown, "resume"); throw new Exception("Unknown outcome resume should reject."); } catch (InvalidOperationException) { }
        var disconnected = await Seed();
        wire.NavigationHandler = (_, _, _) => throw new HttpRequestException("Controlled transport failure after uncertain native dispatch.");
        wire.NativeStillActive = true;
        calls = wire.NavigationContexts.Count; await Runner().ProcessAsync(disconnected, token);
        Check((await Row(disconnected)).Status == "Pausing", "Unconfirmed native drain must not claim Paused.");
        wire.NativeStillActive = false; await Runner().ProcessAsync(disconnected, token);
        Check((await Row(disconnected)).Status == "Paused" && wire.NavigationContexts.Count == calls + 1, "Transport failure after unknown dispatch pauses and drains.");
        try { await Control(disconnected, "resume"); throw new Exception("Uncertain transport outcome must not resend."); } catch (InvalidOperationException) { }
        var creating = await Seed();
        chats.AfterCreate = () => throw new HttpRequestException("Controlled ambiguous native chat creation.");
        try { await Runner().ProcessAsync(creating, token); } finally { chats.AfterCreate = null; }
        Check((await Row(creating)).Status == "Paused", "Ambiguous chat creation stops navigation.");
        try { await Control(creating, "resume"); throw new Exception("Unknown creation must not create another chat."); } catch (InvalidOperationException) { }
        var state = new AnalysisNavigationState([earlyUrl], [earlyUrl], [0, 1], 2);
        foreach (var link in new[] { earlyUrl.Replace("history/0", "history/999"), "https://example.org/", earlyUrl.Replace($"/{early}/", $"/{id}/") })
        {
            try { TaskAnalysisNavigationRunner.Parse(JsonSerializer.Serialize(new { action = "inspect", conclusion = "No permission", links = new[] { link } }), state, await Row(early)); throw new Exception("Unissued URL accepted."); }
            catch (InvalidDataException) { }
        }
        foreach (var invalid in new[] { "not-json", "{}", "{\"action\":\"inspect\",\"conclusion\":42,\"links\":[]}", "{\"action\":\"finish\",\"conclusion\":\"No citation\",\"links\":[]}" })
        {
            try { TaskAnalysisNavigationRunner.Parse(invalid, state, await Row(early)); throw new Exception("Invalid response accepted."); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { }
        }
        using (var s = services.CreateScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var archived = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), Status = "Paused", Cumulative = true, CreatedAt = DateTimeOffset.UtcNow };
            db.TaskAnalyses.Add(archived); await db.SaveChangesAsync(token);
            var legacyDetail = (await http.GetFromJsonAsync<TaskAnalysisDetail>($"/api/projects/{project}/tasks/{task}/analyses/{archived.Id}", token))!;
            Check(legacyDetail.Progress is { CanPause: false, CanResume: false }, "Production archive DTO must not advertise controls rejected by its API.");
            foreach (var action in new[] { "pause", "resume" })
            { using var response = await http.PostAsJsonAsync($"/api/projects/{project}/tasks/{task}/analyses/{archived.Id}/{action}", new TaskAnalysisControlRequest(Guid.NewGuid(), 0), token); Check(response.StatusCode == HttpStatusCode.Conflict, "Legacy controls are read-only."); }
        }
        using (var response = await http.PostAsJsonAsync($"/api/projects/{project}/tasks/{task}/analyses", new RequestTaskAnalysis(Guid.NewGuid(), "Default navigation queue fixture"), token))
        {
            response.EnsureSuccessStatusCode(); var queued = (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
            Check(queued.Mode == TaskAnalysisNavigationMaterials.Mode && !queued.Cumulative, "Ordinary POST queues the replacement, not legacy full scan.");
            using (var s = services.CreateScope())
            {
                var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var process = await db.Processes.SingleAsync(token);
                process.SetOpenCodeProfile("openai/gpt-6.1-sol", process.OpenCodePrompt!, process.OpenCodeVariant); await db.SaveChangesAsync(token);
            }
            wire.NavigationHandler = (context, _, _) =>
            {
                using var payload = JsonDocument.Parse(context); var evidence = payload.RootElement.GetProperty("evidence")[0];
                var next = evidence.GetProperty("data").GetProperty("nextUrl").GetString();
                return Task.FromResult(JsonSerializer.Serialize(new { action = next == null ? "finish" : "inspect", conclusion = "Controlled ordinary queue report, not actual model findings. [Обзор](" + evidence.GetProperty("url").GetString() + "). Остальной архив не проверялся.", links = next == null ? Array.Empty<string>() : new[] { next } }));
            };
            await Runner().ProcessAsync(queued.Id, token);
            using (var s = services.CreateScope())
                await s.ServiceProvider.GetRequiredService<MaterialSnapshotCollector>().CollectAsync((await store.GetAsync(project, task, (await Row(queued.Id)).SnapshotId!.Value, token))!, token);
            await Runner().ProcessAsync(queued.Id, token);
            await Pump(queued.Id);
            Check((await Row(queued.Id)).Report?.Contains("Controlled ordinary queue report") == true, "Ordinary POST traverses actual capture, frozen evidence, root/child chat and navigation report, not only seeded dispatch.");
        }
        if (browser) await NavigationBrowserChecks.RunAsync(services, http, wire, project, task, run, id, await Seed(), root, token);
        wire.NavigationHandler = null;
        await File.WriteAllTextAsync(Path.Combine(root, "navigation-result.json"), JsonSerializer.Serialize(new { status = "PASS", id, restart, bounded, early,
            liveModelCalls = 0, linksAreRealHttp = true, targetedNotFullCoverage = true, agentChoosesSources = true }), token);
        Console.WriteLine("PASS: history navigation actual native contract/HTTP links, timings/unknowns, agent-selected instructions/child messages, bounded finish/report, restart/no resend, shared100 budget; raw archive remains unreviewed.");
        async Task Pump(long value) { for (var i = 0; i < 15; i++) { var row = await Row(value); if (row.Status is "Completed" or "Partial") return; Check(row.Status == "Analyzing", "Unexpected navigation pause: " + row.PauseReason); await Runner().ProcessAsync(value, token); } throw new Exception("Navigation exceeded bounded fixture."); }
    }
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
