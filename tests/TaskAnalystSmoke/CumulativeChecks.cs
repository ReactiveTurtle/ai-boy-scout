using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Domain.Processes;

static class CumulativeChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Wire wire, Chats chats, MaterialSnapshotStore store,
        Guid project, Guid task, Guid run, Func<long, Task> capture, Func<long, Task<TaskAnalysisDetail>> detail, string root, bool browser, CancellationToken token)
    {
        var policy = services.GetRequiredService<TaskAnalysisPolicy>(); policy.CumulativeEnabled = true;
        var path = $"/api/projects/{project}/tasks/{task}/analyses";
        TaskAnalysisRunner Runner() => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        var facts = new List<string>();
        Task<string> Reply(string context, string session, CancellationToken ct)
        {
            using var input = JsonDocument.Parse(context);
            var data = input.RootElement; string conclusion;
            if (data.GetProperty("mode").GetString() == "Review")
            {
                var marker = "FACT_" + (facts.Count + 1) + "_END"; facts.Add(marker);
                var sources = data.GetProperty("content").GetProperty("evidence").EnumerateArray().ToArray();
                if (data.GetProperty("representation").GetString() == TaskAnalysisCompactProjection.Format)
                    foreach (var evidence in sources)
                    foreach (var line in evidence.GetProperty("text").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    { using var unit = JsonDocument.Parse(line); Check(unit.RootElement.GetProperty("format").GetString() == TaskAnalysisCompactProjection.Format, "Every v2 model packet contains whole typed units, never partial JSON"); }
                Check(sources.Length > 0 && sources.All(x => x.GetProperty("source").GetProperty("end").GetInt32() >= x.GetProperty("source").GetProperty("offset").GetInt32()), "Host pins packet boundaries");
                conclusion = marker + ": проверен переданный текст; ожидание человека не считается автоматически потерей времени. Источники: " +
                    string.Join(", ", sources.Select(x => x.GetProperty("source").GetProperty("fileId").GetInt32()));
            }
            else conclusion = "# Общий анализ\n\n" + string.Join("\n", data.GetProperty("content").GetProperty("notes").EnumerateArray().Select(x => x.GetProperty("conclusion").GetString()));
            return Task.FromResult(JsonSerializer.Serialize(new { conclusion, blockedReason = (string?)null }));
        }
        wire.CumulativeHandler = Reply;
        async Task<TaskAnalysisView> Submit(int limit = 100)
        {
            policy.PassLimit = limit;
            using var response = await http.PostAsJsonAsync(path, new RequestTaskAnalysis(Guid.NewGuid(), "Проверьте причину повторного согласования, это не разрешение изменений."), token);
            Check(response.StatusCode == HttpStatusCode.Accepted, "Cumulative request accepted");
            var row = (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
            Check(row.Cumulative, "New requests use cumulative mode"); await capture(row.Id); return row;
        }
        async Task<TaskAnalysisView> Control(long id, string action, Guid? request = null, int? revision = null)
        {
            using var response = await http.PostAsJsonAsync(path + $"/{id}/{action}", new TaskAnalysisControlRequest(request ?? Guid.NewGuid(), revision ?? (await detail(id)).Analysis.Revision), token);
            Check(response.StatusCode == HttpStatusCode.Accepted, action + " accepted: " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
        }
        async Task Pump(long id, bool resumeBudget = false)
        {
            for (var step = 0; step < 200; step++)
            {
                var current = await detail(id);
                if (current.Analysis.Status is "Completed" or "Partial") return;
                if (current.Analysis.Status == "Paused")
                {
                    Check(resumeBudget, "Unexpected pause: " + current.Analysis.PauseReason);
                    await Control(id, "resume");
                }
                await Runner().ProcessAsync(id, token);
            }
            throw new Exception("Cumulative queue did not finish in bounded fixture visits.");
        }
        string original;
        await using (var scope = services.CreateAsyncScope())
        {
            original = JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessRuns.AsNoTracking().SingleAsync(x => x.Id == run, token));
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.ProcessArtifacts.Add(new() { Id = Guid.NewGuid(), ProcessRunId = run, Kind = ProcessArtifactKind.Markdown,
                StageExecutionId = await db.ProcessRunStageExecutions.Where(x => x.ProcessRunId == run).OrderBy(x => x.Sequence).Select(x => x.Id).FirstAsync(token),
                Name = "Large unique evidence fixture", ContentType = "text/markdown", CreatedAt = DateTimeOffset.UtcNow,
                Content = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"{i:D4}: {new string((char)('a' + i % 26), 1000)}")) });
            db.TaskSupplements.Add(new() { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(),
                Text = "Fixture: источник supplement недоступен materials reader; не путать с непрочитанным текстом.", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
        }

        var first = await Submit(); var firstFacts = facts.Count;
        await Pump(first.Id);
        var completed = await detail(first.Id);
        Check(completed.Analysis.Status == "Completed" && completed.Progress!.ProcessedFiles == completed.Progress.TotalFiles && completed.Progress.SavedConclusions > 1,
            "ALL pinned files are processed before completion, regardless of missing-source gaps");
        Check(completed.Analysis.ProjectionVersion == 2 && completed.Progress!.UnmeasuredFiles == 0 && completed.Progress.Estimate!.State == "Completed",
            "New requests use prepared versioned normalized work; complete queue has a zero remaining estimate");
        // The durable derived cache is outside the immutable snapshot and pinned to the DB projection hash.
        var pinnedFile = completed.Files[0];
        var preparedPath = Path.Combine(Path.GetDirectoryName(store.Root)!, "analysis-projections", first.Id.ToString(), $"v2-{pinnedFile.FileId}-{pinnedFile.Sha256}.jsonl");
        var preparedText = await File.ReadAllTextAsync(preparedPath, token);
        await File.WriteAllTextAsync(preparedPath, preparedText + "tampered", token);
        try
        {
            await new TaskAnalysisProjection(store).ReadAsync(new() { Id = first.Id, ProjectId = project, TaskId = task, ProjectionVersion = 2 }, pinnedFile, token);
            throw new Exception("Expected derived-cache integrity failure.");
        }
        catch (InvalidDataException) { }
        finally { await File.WriteAllTextAsync(preparedPath, preparedText, token); }
        Check(completed.Gaps.Any(x => x.Status == "missing"), "Missing sources are retained independently from completed available-text coverage");
        foreach (var fact in facts.Skip(firstFacts)) Check(completed.Report!.Contains(fact), "Final synthesis includes every review note, not last-N history");
        Check(completed.Files.All(x => x.ReadThrough == 0 && x.ReviewStatus == "Pending"), "Projection review does not manufacture raw/image review receipts");
        var notes = (await http.GetFromJsonAsync<TaskAnalysisNotes>(path + $"/{first.Id}/notes", token))!;
        Check(notes.Items.Count > 0 && notes.Items.All(x => x.Sources.Length > 0), "Separate task-linked conclusions expose immutable evidence references");
        var calls = wire.CumulativeContexts.Count; await Runner().ProcessAsync(first.Id, token);
        Check(wire.CumulativeContexts.Count == calls, "Terminal analysis does not restart itself");

        var budget = await Submit(1); await Runner().ProcessAsync(budget.Id, token); await Runner().ProcessAsync(budget.Id, token);
        var paused = await detail(budget.Id);
        Check(paused.Analysis.Status == "Paused" && paused.Analysis.CompletedAt is null && paused.Progress!.SavedConclusions >= 1,
            "Budget exhaustion is a durable pause, not a completed/handed-off partial audit");
        await using (var fairnessScope = services.CreateAsyncScope())
        {
            var db = fairnessScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var big = await db.TaskAnalysisFiles.AsNoTracking().SingleAsync(x => x.AnalysisId == budget.Id && x.FileId == 1, token);
            var next = await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == budget.Id && x.Kind == "Review" && x.Status != "Completed").SingleAsync(token);
            var slices = JsonSerializer.Deserialize<TaskAnalysisSlice[]>(next.SourcesJson, TaskAnalysisEvidence.Json)!;
            Check(big.AnalysisThrough < big.ProjectionCharacters && slices.Any(x => x.FileId != 1) && paused.Progress!.CurrentFileId == slices[0].FileId,
                "A giant task file cannot starve session evidence; DTO reports the actual scheduled source, not the first incomplete file");
        }
        var requestId = Guid.NewGuid(); var revision = paused.Analysis.Revision;
        await Control(budget.Id, "resume", requestId, revision); await Runner().ProcessAsync(budget.Id, token);
        var afterPass = await detail(budget.Id);
        await Control(budget.Id, "resume", requestId, revision);
        Check((await detail(budget.Id)).Progress!.BudgetPasses == afterPass.Progress!.BudgetPasses, "Lost accepted resume retry never grants another budget");
        using (var stale = await http.PostAsJsonAsync(path + $"/{budget.Id}/pause", new TaskAnalysisControlRequest(Guid.NewGuid(), revision), token))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale control cannot affect a newer analysis turn");
        await Control(budget.Id, "pause"); await Runner().ProcessAsync(budget.Id, token);
        Check((await detail(budget.Id)).Analysis.PauseReason == "Анализ приостановлен пользователем.",
            "Pause before the next worker visit has a completed pause reason, not an indefinitely stopping caption");
        await Pump(budget.Id, resumeBudget: true);

        // Host shutdown after native completion, before packet receipt: restart consumes exact saved response.
        var restart = await Submit();
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            wire.CumulativeAfterAnswer = host.Cancel;
            try { await Runner().ProcessAsync(restart.Id, host.Token); throw new Exception("Host shutdown expected."); }
            catch (OperationCanceledException) when (host.IsCancellationRequested) { }
            finally { wire.CumulativeAfterAnswer = null; }
        }
        calls = wire.CumulativeContexts.Count; var created = chats.Created;
        await Runner().ProcessAsync(restart.Id, token);
        Check(wire.CumulativeContexts.Count == calls && chats.Created == created && (await detail(restart.Id)).Progress!.SavedConclusions == 1,
            "Restart reuses pending packet/chat/message and saved native answer exactly once");
        await using (var timingScope = services.CreateAsyncScope())
            Check((await timingScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalysisPasses.AsNoTracking().SingleAsync(x => x.AnalysisId == restart.Id && x.Status == "Completed", token)).ProcessingMilliseconds == null,
                "Recovered native answer is not mistaken for a new near-instant model throughput sample");
        await Pump(restart.Id);

        // A prose progress answer is not a packet result: no cursor advancement or completed audit.
        var invalid = await Submit();
        wire.CumulativeHandler = (_, _, _) => Task.FromResult("История ещё не проверена; требуется проверка остальных исполнений.");
        await Runner().ProcessAsync(invalid.Id, token);
        var invalidResult = await detail(invalid.Id);
        Check(invalidResult.Analysis.Status == "Paused" && invalidResult.Progress!.ProcessedCharacters == 0 && invalidResult.Progress.SavedConclusions == 0 &&
            invalidResult.Analysis.CompletedAt is null, "Plain unfinished prose cannot complete a packet or finish the task audit");
        wire.CumulativeHandler = Reply; await Control(invalid.Id, "resume"); await Pump(invalid.Id);

        var userPause = await Submit(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.CumulativeHandler = async (_, _, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
        var processing = Runner().ProcessAsync(userPause.Id, token); await entered.Task.WaitAsync(token);
        var interrupts = wire.Interrupts; await Control(userPause.Id, "pause"); await processing;
        Check((await detail(userPause.Id)).Analysis.Status == "Paused" && wire.Interrupts > interrupts && (await detail(userPause.Id)).Progress!.SavedConclusions == 0,
            "User pause interrupts the owned packet and rejects unreviewed/stale output");
        wire.CumulativeHandler = Reply; await Control(userPause.Id, "resume"); await Pump(userPause.Id);

        // Explicit upgrade from a legacy Partial preserves the report and every previous note, including beyond one API page.
        long legacyId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var source = await db.TaskAnalyses.AsNoTracking().SingleAsync(x => x.Id == first.Id, token);
            var legacy = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), Status = "Partial",
                SnapshotId = source.SnapshotId, InputJson = source.InputJson, Report = "Immutable legacy report", CreatedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow };
            db.TaskAnalyses.Add(legacy); await db.SaveChangesAsync(token); legacyId = legacy.Id;
            var files = await db.TaskAnalysisFiles.AsNoTracking().Where(x => x.AnalysisId == first.Id).ToArrayAsync(token);
            foreach (var file in files) db.TaskAnalysisFiles.Add(new() { AnalysisId = legacyId, FileId = file.FileId, SnapshotId = file.SnapshotId,
                Path = file.Path, Sha256 = file.Sha256, Characters = file.Characters });
            for (var index = 0; index < 25; index++) db.TaskAnalysisEntries.Add(new() { AnalysisId = legacyId, FileId = 1, Section = "logs", Index = index,
                SourcePointer = "/fixture/" + index, Representation = "json-entry-v1", RepresentationSha256 = new string('A', 64), Characters = 1, ReadThrough = 1,
                ReviewStatus = "Reviewed", ReviewNote = $"HIST_{index}_END: fixture историческая заметка, не новое независимое подтверждение." });
            await db.SaveChangesAsync(token);
        }
        using var linkedResponse = await http.PostAsJsonAsync(path + $"/{legacyId}/continue", new ContinueTaskAnalysis(Guid.NewGuid()), token);
        Check(linkedResponse.StatusCode == HttpStatusCode.Accepted, "Explicit legacy continuation starts a cumulative successor");
        var linked = (await linkedResponse.Content.ReadFromJsonAsync<TaskAnalysisView>(cancellationToken: token))!;
        Check(linked.Cumulative && linked.ContinuationOfId == legacyId && linked.SnapshotId == completed.Analysis.SnapshotId, "Linked upgrade pins the old snapshot");
        await Pump(linked.Id);
        var linkedResult = await detail(linked.Id);
        for (var index = 0; index < 25; index++) Check(linkedResult.Report!.Contains($"HIST_{index}_END"), "Synthesis includes EVERY preserved historical conclusion");
        Check((await detail(legacyId)).Report == "Immutable legacy report", "Legacy report is never rewritten");
        var noteHead = (await http.GetFromJsonAsync<TaskAnalysisNotes>(path + $"/{linked.Id}/notes", token))!;
        Check(noteHead.Items.Count == 20 && noteHead.NextCursor != null, "Conclusion API paginates beyond twenty notes without dropping history");
        var noteTail = (await http.GetFromJsonAsync<TaskAnalysisNotes>(path + $"/{linked.Id}/notes?after={noteHead.NextCursor}", token))!;
        Check(noteTail.Items.Count > 0 && noteTail.Items.All(x => x.Id > noteHead.NextCursor), "Conclusion cursor follows exact persisted note IDs");

        using (var foreign = await http.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task}/analyses/{userPause.Id}/resume", new TaskAnalysisControlRequest(Guid.NewGuid(), 0), token))
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Controls validate project/task ownership");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(original == JsonSerializer.Serialize(await db.ProcessRuns.AsNoTracking().SingleAsync(x => x.Id == run, token)), "Cumulative analysis never changes task state/question/approval");
            Check(await db.TaskAnalyses.CountAsync(x => x.TaskId == task, token) == 7, "Only explicit legacy upgrade creates a successor; budget/host/user continuation keeps its ID");
        }
        await CompactUpgradeAndEstimatesChecks.RunAsync(services, http, project, task, first.Id, path, detail, Pump, token);
        await SharedAnalysisChecks.RunAsync(services, http, wire, store, project, task, first.Id, capture, detail, token);
        await OutputRepairChecks.RunAsync(services, http, wire, chats, project, task, first.Id, detail, root, browser, token);
        if (browser) await CumulativeBrowserChecks.RunAsync(services, http, wire, project, task, path, root, token);
        await File.WriteAllTextAsync(Path.Combine(root, "cumulative-result.json"), JsonSerializer.Serialize(new { status = "PASS", first.Id, files = completed.Progress!.TotalFiles,
            conclusions = completed.Progress.SavedConclusions, sameIdBudgetResume = true, readyPacketRecovery = true, userPause = true, allNotesSynthesized = true,
            limitation = "Controlled native/model adapter; real HTTP/SQLite/worker and separate persisted conclusions. No live user analysis." }), token);
        Console.WriteLine("PASS: cumulative full-text queue, ALL-note synthesis, separate task-bound conclusions, same-ID budget/user pause/resume and exact restart recovery.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
