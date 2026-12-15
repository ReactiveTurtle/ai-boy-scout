using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], "ai-process-refresh-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>().AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>().AddScoped<ProcessRunRefresher>();
    builder.Services.AddHostedService<ProcessRefreshWorker>();
    var transport = new RefreshTransport();
    using var modelHttp = new HttpClient(transport);
    var assessor = new RecordingRefreshClient(new OpenCodeProcessRefreshClient(modelHttp,
        Options.Create(new OpenCodeServerOptions()), builder.Environment));
    builder.Services.AddSingleton<IProcessRefreshClient>(assessor);
    var stageTransport = new StageTransport();
    using var stageHttp = new HttpClient(stageTransport);
    var stageClient = new OpenCodeSessionClient(stageHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(stageClient);
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var project = Project.Create("AI refresh fixture", root);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

    var fixture = await CreateFixture("continue after changed hashes");
    transport.Mode = "held";
    using (var response = await caller.PostAsJsonAsync(Endpoint(fixture.TaskId) + "/refresh", new { expectedRunId = fixture.RunId, mode = ProcessRefreshMode.Ai }))
    {
        Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Check((await response.Content.ReadFromJsonAsync<ProcessRunDto>())!.Refresh is { IsActive: true }, "Start did not return an active queued operation.");
    }
    await transport.AssessmentEntered.Task.WaitAsync(TimeSpan.FromSeconds(20));
    var assessing = await Read(fixture.TaskId);
    Check(assessing.Refresh is { Status: "Assessing", SessionId: not null, ChatUrl: not null } &&
        assessing.Refresh.SessionId.StartsWith("ses_refresh") && assessing.Refresh.ChatUrl == OpenCodeChatLinks.ForSession(assessing.Refresh.SessionId),
        "A concurrent page reload cannot see the real update chat before the model finishes.");
    Check(assessing.Refresh!.Progress is { Phase: "Decision", PlannedSubagents: 0, PlannedSessions: 1, CreatedSessions: 1, TotalsFinal: true },
        "Direct assessment did not expose durable zero-subagent/single-session progress through HTTP.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var saved = (await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().GetLatestAsync(fixture.TaskId, default))!;
        Check(OpenCodeChatLinks.FromStored(saved.ChatUrl) == assessing.Refresh!.ChatUrl && saved.IsActive, "Update chat/state was only in memory.");
        Check(saved.Progress is { Phase: "Decision", CreatedSessions: 1 } &&
            (await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().GetAssessmentAsync(saved.Id, default)).Progress is not null,
            "A fresh repository could not load the progress checkpoint.");
    }
    using (var duplicate = await caller.PostAsJsonAsync(Endpoint(fixture.TaskId) + "/refresh", new { expectedRunId = fixture.RunId, mode = ProcessRefreshMode.Ai }))
        Check((await duplicate.Content.ReadFromJsonAsync<ProcessRunDto>())!.Refresh!.Id == assessing.Refresh!.Id, "Duplicate request started another assessment.");
    using (var wrongMode = await caller.PostAsJsonAsync(Endpoint(fixture.TaskId) + "/refresh", new { expectedRunId = fixture.RunId, mode = ProcessRefreshMode.MatchingStage }))
        Check(wrongMode.StatusCode == HttpStatusCode.Conflict, "An ordinary request silently joined the active AI assessment.");
    using (var invalidMode = await caller.PostAsJsonAsync(Endpoint(fixture.TaskId) + "/refresh", new { expectedRunId = fixture.RunId, mode = 99 }))
        Check(invalidMode.StatusCode == HttpStatusCode.BadRequest, "Unknown refresh mode was accepted.");
    transport.AssessmentRelease.SetResult();
    await WaitForRefresh(fixture.TaskId);
    transport.Mode = "valid";
    Console.WriteLine("PASS: start returns promptly; held model exposes durable Assessing state and chat to a new request, duplicate reuses it, assessment outlives the initiating HTTP request.");
    var after = await Read(fixture.TaskId);
    Check(after.Refresh?.Progress is { Phase: "Applying", CreatedSessions: 1 }, "Completed refresh lost its counters/checkpoint.");
    Check(after.Refresh?.Timing is { State: ProcessStageTimingState.Finished }, "Completed refresh has no durable end/timing.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var chronology = await scope.ServiceProvider.GetRequiredService<ITaskTimelineReader>().ReadContextAsync(fixture.TaskId, default);
        Check(chronology.Events.Single(item => item.Kind == "ProcessRefresh").Refresh is { Status: "Completed", Timing: not null } &&
            chronology.Timing.MeasuredRefreshes == 1, "Successful process replacement lost the old run's assessment event/time.");
    }
    Check(after.CurrentStageId == fixture.SelectedStageId && after.StageExecutions.Count == 1 && after.CurrentStageId != after.Stages[0].StageId,
        "AI-selected non-first Stage was not used.");
    Check(after.TaskLog.Single().Kind == "ProcessRefreshed" && after.TaskLog[0].Text.Contains("Requirements approved") &&
        after.TaskLog[0].Text.Contains("ses_refresh"), "Decision/evidence/session was not recorded.");
    var imported = after.Artifacts.Single(item => item.Content == "# Approved requirements v2");
    Check(imported.Id != fixture.DocumentId && imported.SourceSystem == "TodoGraph" && imported.SourceId == fixture.DocumentId.ToString() &&
        imported.SourceArtifactId is not null && after.Artifacts.Any(item => item.Id == imported.SourceArtifactId), "Document provenance/edition chain was lost.");
    var inheritedComments = await Comments(fixture.TaskId, after.Id);
    Check(inheritedComments.Single().Id == fixture.CommentId && inheritedComments[0].ArtifactId == imported.Id && inheritedComments[0].Anchor?.StartLine == 1,
        "Review comment IDs/anchors were not retained on the imported edition.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var savedProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!;
        var task = savedProject.Tasks.Single(item => item.Id == fixture.TaskId);
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(fixture.TaskId, default))!;
        Check(task.WorktreePath == fixture.Directory && task.WorktreeBranch == "feature/existing" &&
            run.DirectoryForExecution(run.CurrentStageExecutionId!.Value, root) == fixture.Directory, "Selected Stage lost the existing worktree/directory.");
        Check(run.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback).ReviewDetails!.CommentIds.Contains(fixture.CommentId),
            "Submitted review metadata was lost.");
    }
    Check(transport.ToolsDenied && transport.ModelWasConfigured && transport.LastInput.GetProperty("history").GetProperty("comments").GetArrayLength() == 1 &&
        transport.LastInput.GetProperty("previousState").GetProperty("currentUserPrompt").GetString() == "Review the implementation?" &&
        transport.LastInput.GetProperty("history").GetProperty("events").GetRawText().Contains("Requirements approved"),
        "The assessment lacked task evidence, unresolved question or configured model/tool restrictions.");
    var history = (await caller.GetFromJsonAsync<ProcessRunDto[]>(Endpoint(fixture.TaskId) + "/history"))!;
    Check(history.Single().Id == fixture.RunId && history[0].Status == ProcessRunStatus.Superseded &&
        history[0].Artifacts.Any(item => item.Id == fixture.DocumentId) && history[0].TaskLog.Any(item => item.Text == "Requirements approved"),
        "Old run was not preserved.");
    Console.WriteLine("PASS: changed hashes -> AI-selected later Stage, recorded explanation, preserved documents/edition links/review IDs/worktree and original history.");
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessRefreshOperations
            .Where(item => item.ProjectTaskId == fixture.TaskId && item.Status == "Completed").ExecuteDeleteAsync();
    var legacyLink = (await Read(fixture.TaskId)).Refresh;
    Check(legacyLink is { Id: 0, Status: "Completed", ChatUrl: not null, StartedAt: null } && legacyLink.SessionId == assessing.Refresh!.SessionId,
        "An update completed before operation-state persistence lost its existing chat link or invented a timestamp.");
    Console.WriteLine("PASS: earlier completed refresh exposes its actual saved chat from the immutable decision log without inventing timing data.");

    // Exercise the real worker and actual outgoing OpenCode Stage context, not a hand-built input.
    using (var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), stageClient,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>()))
    {
        stageTransport.ExpectedDocumentId = imported.Id;
        await worker.StartAsync(default);
        try
        {
            var watch = Stopwatch.StartNew();
            while ((after = await Read(fixture.TaskId)).Status != ProcessRunStatus.WaitingForUser)
            {
                Check(after.Status != ProcessRunStatus.Blocked && watch.Elapsed < TimeSpan.FromSeconds(20), $"Worker did not resume: {after.Status}: {after.Error}");
                await Task.Delay(30);
            }
        }
        finally { await worker.StopAsync(default); }
    }
    Check(stageTransport.Directory == fixture.Directory && stageTransport.Context.Contains("Requirements approved") &&
        stageTransport.ReviewContext.Contains(fixture.CommentId.ToString()) &&
        !stageTransport.Context.Contains("Complete task chronology") &&
        !stageTransport.Context.Contains("# Draft requirements") && stageTransport.Context.Contains("Execution-start handoff") &&
        stageTransport.WorkReceivedCurrentEdition && after.Artifacts.Any(item => item.SourceArtifactId == imported.Id && item.Content == "# Verified requirements v3"),
        "A non-final selected Stage lost its assessed handoff/current documents/comments or received the full historical payload.");
    Console.WriteLine("PASS: real selected-Stage worker receives the assessed handoff, current editions and exact review comments without the full historical payload; preserved directory and document revision still work.");

    // Repeated migration must retain both original comments and comments added after the first import.
    var latest = after.Artifacts.Single(item => item.Content == "# Verified requirements v3");
    using var addedResponse = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{fixture.TaskId}/process-runs/{after.Id}/artifacts/{latest.Id}/comments",
        new { text = "New review after refresh", anchor = (object?)null });
    Check(addedResponse.IsSuccessStatusCode, "Could not comment on the imported/revised document.");
    await ChangeDefinition(fixture.ProcessId);
    using (var second = await caller.PostAsJsonAsync(Endpoint(fixture.TaskId) + "/refresh", new { expectedRunId = after.Id, mode = ProcessRefreshMode.Ai }))
        Check(second.IsSuccessStatusCode, await second.Content.ReadAsStringAsync());
    await WaitForRefresh(fixture.TaskId);
    var twice = await Read(fixture.TaskId);
    var twiceComments = await Comments(fixture.TaskId, twice.Id);
    Check(twiceComments.Length == 2 && twiceComments.Any(item => item.Id == fixture.CommentId) &&
        twiceComments.All(item => twice.Artifacts.Any(artifact => artifact.Id == item.ArtifactId)), "Repeated refresh lost comments or retained stale document IDs.");
    using (var stopped = await caller.PostAsync(Endpoint(fixture.TaskId) + "/stop", null)) Check(stopped.IsSuccessStatusCode, "Stop failed.");
    Console.WriteLine("PASS: repeated refresh keeps original and newly-added review comments attached to usable document IDs.");

    foreach (var mode in new[] { "json", "unknown-stage", "missing-field", "null-field", "model-error", "http-error", "timeout", "catalog-race", "run-race", "comment-race" })
    {
        var failed = await CreateFixture(mode);
        transport.Mode = mode;
        transport.DuringAssessment = mode switch
        {
            "catalog-race" => () => ChangeDefinition(failed.ProcessId),
            "run-race" => async () =>
            {
                await using var scope = app.Services.CreateAsyncScope();
                var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
                var run = (await runs.GetForProjectTaskAsync(failed.TaskId, default))!;
                var sequence = run.TaskLog.Last().Sequence;
                run.ResumeStopped();
                await runs.SaveResumedAsync(failed.TaskId, run, sequence, default);
            },
            "comment-race" => async () =>
            {
                await using var scope = app.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(failed.RunId, failed.DocumentId, "Concurrent comment", null, default);
            },
            _ => null,
        };
        using var response = await Refresh(failed);
        var actual = await Read(failed.TaskId);
        Check(response.IsSuccessStatusCode && actual.Refresh is { ChatUrl: not null, Error: not null } &&
            actual.Refresh.Status == (mode is "http-error" or "timeout" ? "Interrupted" : "Failed") && actual.Id == failed.RunId &&
            actual.Status == (mode == "run-race" ? ProcessRunStatus.Running : ProcessRunStatus.Stopped) &&
            actual.CurrentStageId == failed.SelectedStageId &&
            (await caller.GetFromJsonAsync<ProcessRunDto[]>(Endpoint(failed.TaskId) + "/history"))!.Length == 0,
            $"{mode}: failure/stale assessment created a replacement or wrong HTTP status: {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Console.WriteLine($"PASS: {mode} rejects migration without restarting at the beginning or losing the old run.");
        if (mode == "json")
        {
            var previousAttempt = actual.Refresh!.Id;
            transport.Mode = "valid";
            using var retry = await Refresh(failed);
            var retried = await Read(failed.TaskId);
            Check(retry.IsSuccessStatusCode && retried.Refresh is { Status: "Completed", ChatUrl: not null } && retried.Refresh.Id > previousAttempt,
                "Failed update cannot be retried with a separately persisted chat/state.");
        }
    }
    transport.DuringAssessment = null;
    foreach (var mode in new[] { "create-ack-lost", "before-send", "lost-submit-completed", "lost-submit-busy", "read-failure-completed", "read-failure-busy", "idle-interrupted", "legacy-completed", "legacy-busy", "stale-continuation" })
    {
        var continuing = await CreateFixture(mode);
        transport.Mode = mode switch { "legacy-completed" or "stale-continuation" => "lost-submit-completed", "legacy-busy" => "lost-submit-busy", _ => mode };
        using (var queued = await Refresh(continuing)) Check(queued.IsSuccessStatusCode, "Could not start interrupted fixture.");
        var paused = (await Read(continuing.TaskId)).Refresh!;
        Check(paused is { Status: "Interrupted", CanContinue: true }, $"{mode}: interruption cannot continue.");
        var sessionsBefore = transport.SessionCreates;
        var postsBefore = transport.ModelPosts;
        var originalsBefore = transport.OriginalPosts;
        var continuationsBefore = transport.ContinuationPosts;
        string? savedInput;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>();
            savedInput = (await store.GetAssessmentAsync(paused.Id, default)).InputJson;
            Check(savedInput is not null, "Assessment input was not checkpointed before dispatch.");
            if (mode.StartsWith("legacy-"))
            {
                transport.MakeLegacy(paused.SessionId!);
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (mode == "legacy-completed")
                {
                    await db.GetService<IMigrator>().MigrateAsync("20261110145826_AddProcessRefreshOperations");
                    db.ChangeTracker.Clear();
                    await db.Database.MigrateAsync();
                }
                await db.ProcessRefreshOperations.Where(item => item.Id == paused.Id)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "Failed")
                        .SetProperty(item => item.Error, "Нет связи с OpenCode. Прежняя работа сохранена; повторите обновление после восстановления связи.")
                        .SetProperty(item => item.InputJson, (string?)null).SetProperty(item => item.MessageId, (string?)null));
            }
        }
        if (mode == "stale-continuation") await ChangeDefinition(continuing.ProcessId);
        transport.Mode = "valid";
        var resumeUri = Endpoint(continuing.TaskId) + "/refresh/continue";
        using (var wrong = await caller.PostAsJsonAsync(resumeUri, new { expectedRunId = continuing.RunId, expectedRefreshId = paused.Id + 1000 }))
            Check(wrong.StatusCode == HttpStatusCode.Conflict, "A stale update ID was accepted for continuation.");
        using (var resumed = mode == "before-send"
            ? await caller.PostAsJsonAsync(Endpoint(continuing.TaskId) + "/refresh", new { expectedRunId = continuing.RunId, mode = ProcessRefreshMode.Ai })
            : await caller.PostAsJsonAsync(resumeUri, new { expectedRunId = continuing.RunId, expectedRefreshId = paused.Id }))
        {
            Check(resumed.IsSuccessStatusCode, await resumed.Content.ReadAsStringAsync());
            Check((await resumed.Content.ReadFromJsonAsync<ProcessRunDto>())!.Refresh!.Id == paused.Id, "Continue created a new operation.");
        }
        if (mode.EndsWith("-busy"))
        {
            using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while ((await Read(continuing.TaskId)).Refresh?.Status != "Assessing") await Task.Delay(30, waiting.Token);
            await Task.Delay(500);
            using var duplicate = await caller.PostAsJsonAsync(resumeUri, new { expectedRunId = continuing.RunId, expectedRefreshId = paused.Id });
            Check(duplicate.IsSuccessStatusCode && (await duplicate.Content.ReadFromJsonAsync<ProcessRunDto>())!.Refresh!.Id == paused.Id,
                "Duplicate continuation did not reuse the active operation.");
            Check(transport.ModelPosts == postsBefore && transport.SessionCreates == sessionsBefore, "Busy assessment was restarted instead of observed.");
            transport.Complete(paused.SessionId!);
        }
        await WaitForRefresh(continuing.TaskId);
        var resumedRun = await Read(continuing.TaskId);
        if (mode == "stale-continuation")
        {
            Check(resumedRun.Id == continuing.RunId && resumedRun.Refresh!.Status == "Failed" && transport.ModelPosts == postsBefore,
                "A stale saved assessment was applied or silently evaluated against a new definition.");
            continue;
        }
        Check(resumedRun.Id != continuing.RunId && resumedRun.Refresh is { Status: "Completed", CanContinue: false } &&
            resumedRun.Refresh.Id == paused.Id && resumedRun.Refresh.StartedAt == paused.StartedAt &&
            (paused.SessionId is null || resumedRun.Refresh.SessionId == paused.SessionId && resumedRun.Refresh.ChatUrl == paused.ChatUrl) &&
            transport.SessionCreates == sessionsBefore && resumedRun.CurrentStageId == continuing.SelectedStageId,
            $"{mode}: continuation lost operation/chat/progress or failed to apply the original assessment: {resumedRun.Refresh?.Error}");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var assessment = await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().GetAssessmentAsync(paused.Id, default);
            Check(assessment.InputJson == savedInput && assessment.ResumeCount == 1 && assessment.MessageId is not null,
                "Continuation replaced its original evidence or lost message correlation.");
        }
        if (mode is "create-ack-lost" or "before-send")
            Check(transport.OriginalPosts == originalsBefore + 1 && transport.ContinuationPosts == continuationsBefore, "An undelivered request was not delivered exactly once.");
        else if (mode == "idle-interrupted")
            Check(transport.OriginalPosts == originalsBefore && transport.ContinuationPosts == continuationsBefore + 1, "Idle continuation resent the original full assessment.");
        else Check(transport.ModelPosts == postsBefore, "A saved/busy/completed assessment triggered a duplicate model request.");
        Console.WriteLine($"PASS: {mode} continues the same operation/chat and original context without restarting assessment or task work.");
    }
    foreach (var state in new[] { "Interrupted", "Failed", "Running", "CompletedRun" })
    {
        var restarting = await CreateFixture("explicit restart " + state, completed: state == "CompletedRun");
        transport.Mode = state == "Interrupted" ? "timeout" : "json";
        using (var started = await Refresh(restarting)) Check(started.IsSuccessStatusCode, "Could not prepare restart fixture.");
        var paused = (await Read(restarting.TaskId)).Refresh!;
        var uri = Endpoint(restarting.TaskId) + "/refresh/restart";
        string previousRow;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            previousRow = JsonSerializer.Serialize(await db.ProcessRefreshOperations.AsNoTracking().SingleAsync(item => item.Id == paused.Id));
            await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(restarting.RunId, restarting.DocumentId,
                "Comment added after the old assessment; fresh input must include it", null, default);
            if (state == "Running")
            {
                var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
                var run = (await runs.GetForProjectTaskAsync(restarting.TaskId, default))!;
                var sequence = run.TaskLog.Last().Sequence;
                run.ResumeStopped();
                await runs.SaveResumedAsync(restarting.TaskId, run, sequence, default);
            }
        }
        if (state == "Running")
        {
            using var rejected = await caller.PostAsJsonAsync(uri, new { expectedRunId = restarting.RunId, expectedRefreshId = paused.Id });
            Check(rejected.StatusCode == HttpStatusCode.Conflict && (await Read(restarting.TaskId)).Status == ProcessRunStatus.Running,
                "Restart stopped a resumed run instead of rejecting the stale action.");
            continue;
        }
        await ChangeDefinition(restarting.ProcessId);
        using (var wrong = await caller.PostAsJsonAsync(uri, new { expectedRunId = restarting.RunId, expectedRefreshId = paused.Id + 9999 }))
            Check(wrong.StatusCode == HttpStatusCode.Conflict, "Restart accepted a stale assessment identity.");
        using (var wrong = await caller.PostAsJsonAsync(uri, new { expectedRunId = Guid.NewGuid(), expectedRefreshId = paused.Id }))
            Check(wrong.StatusCode == HttpStatusCode.Conflict, "Restart accepted a stale run identity.");

        transport.Mode = "held";
        transport.AssessmentEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.AssessmentRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => caller.PostAsJsonAsync(uri,
            new { expectedRunId = restarting.RunId, expectedRefreshId = paused.Id })));
        Check(attempts.Count(response => response.IsSuccessStatusCode) == 1 && attempts.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 1,
            "Concurrent restart clicks did not create exactly one fresh operation.");
        foreach (var response in attempts) response.Dispose();
        await transport.AssessmentEntered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var active = (await Read(restarting.TaskId)).Refresh!;
        Check(active.Id > paused.Id && active.IsActive && active.SessionId is not null && active.SessionId != paused.SessionId,
            "Explicit restart reused the interrupted operation/chat.");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var old = await db.ProcessRefreshOperations.AsNoTracking().SingleAsync(item => item.Id == paused.Id);
            var fresh = await db.ProcessRefreshOperations.AsNoTracking().SingleAsync(item => item.Id == active.Id);
            Check(JsonSerializer.Serialize(old) == previousRow, "Restart overwrote the old attempt, error, context or message identity.");
            Check(await db.ProcessRefreshOperations.CountAsync(item => item.ProjectTaskId == restarting.TaskId) == 2 && fresh.ResumeCount == 0 &&
                fresh.InputJson!.Contains("Comment added after the old assessment") && fresh.InputJson != old.InputJson && fresh.MessageId != old.MessageId,
                "Restart copied stale evidence or created duplicate operations.");
        }
        using (var busy = await caller.PostAsJsonAsync(uri, new { expectedRunId = restarting.RunId, expectedRefreshId = active.Id }))
            Check(busy.StatusCode == HttpStatusCode.Conflict, "Restart replaced an active assessment.");
        transport.AssessmentRelease.SetResult();
        await WaitForRefresh(restarting.TaskId);
        var updated = await Read(restarting.TaskId);
        Check(updated.Id != restarting.RunId && updated.Refresh!.Id == active.Id && updated.Refresh.Status == "Completed",
            "Fresh assessment did not complete through the normal replacement path.");
        using (var stale = await caller.PostAsJsonAsync(uri, new { expectedRunId = updated.Id, expectedRefreshId = active.Id }))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "A completed assessment was restarted through a stale control.");
        Console.WriteLine($"PASS: {state} -> explicit fresh assessment/chat/input, preserved old row/evidence, current comments/definition, concurrent-click and stale/active guards.");
    }
    transport.Mode = "valid";
    var completed = await CreateFixture("completed", completed: true);
    using (var response = await Refresh(completed)) Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var completedAfter = await Read(completed.TaskId);
    Check(completedAfter.CurrentStageId == completed.FinalStageId, "Completed task did not use AI-selected final verification Stage.");
    Console.WriteLine("PASS: completed run continues at AI-selected final verification, not the first Stage.");
    using (var stale = await Refresh(completed)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale run ID accepted.");
    using (var unchanged = await caller.PostAsJsonAsync(Endpoint(completed.TaskId) + "/refresh", new { expectedRunId = completedAfter.Id }))
        Check(unchanged.StatusCode == HttpStatusCode.Conflict, "Unchanged definition accepted.");

    if (args.Length > 1)
    {
        using var liveHttp = new HttpClient();
        var live = new OpenCodeProcessRefreshClient(liveHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 180 }), builder.Environment);
        var liveInput = System.Text.Json.Nodes.JsonNode.Parse(assessor.LastAssessment!.InputJson)!;
        liveInput["model"] = args[1];
        liveInput["variant"] = args.Length > 2 ? args[2] : null;
        var decision = await live.EvaluateAsync(assessor.LastAssessment with { InputJson = liveInput.ToJsonString(), SessionId = null, MessageId = null, ResumeCount = 0 },
            _ => Task.CompletedTask, _ => Task.CompletedTask, _ => Task.CompletedTask, default);
        Check(decision.StageId == completed.FinalStageId, "Live AI did not select final verification for the fully completed task.");
        Console.WriteLine($"PASS: live OpenCode model {args[1]} selected final verification; session {decision.SessionId}; reason: {decision.Reason}");
    }
    var interrupted = await CreateFixture("interrupted update");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var refreshes = scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var operation = new TodoGraph.Infrastructure.Persistence.Entities.ProcessRefreshOperationRecord
        { ProjectId = project.Id, ProjectTaskId = interrupted.TaskId, RunId = interrupted.RunId, Status = "Assessing", StartedAt = DateTimeOffset.UtcNow };
        db.ProcessRefreshOperations.Add(operation);
        await db.SaveChangesAsync();
        await refreshes.SetChatAsync(operation.Id, OpenCodeChatReference.Create("ses_interrupted", "http://localhost:4096/session/ses_interrupted"), default);
        await refreshes.RecoverInterruptedAsync(default);
    }
    Check((await Read(interrupted.TaskId)).Refresh is { Status: "Interrupted", CanContinue: true, SessionId: "ses_interrupted", ChatUrl: not null },
        "Interrupted assessment lost its chat or silently dispatched again.");
    Console.WriteLine("PASS: interrupted update retains chat and exposes a durable retryable failure instead of dispatching a duplicate prompt.");
    await app.StopAsync();
    Console.WriteLine("PASS: AI process refresh HTTP/SQLite, actual OpenCode request/Stage-worker context, repeat imports and failure/race scenarios.");

    string Endpoint(Guid taskId) => $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
    Task<ProcessRunDto> Read(Guid taskId) => ReadRun(caller, Endpoint(taskId));
    async Task<HttpResponseMessage> Refresh(Fixture value)
    {
        var response = await caller.PostAsJsonAsync(Endpoint(value.TaskId) + "/refresh", new { expectedRunId = value.RunId, mode = ProcessRefreshMode.Ai });
        if (response.IsSuccessStatusCode) await WaitForRefresh(value.TaskId);
        return response;
    }
    async Task WaitForRefresh(Guid taskId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while ((await Read(taskId)).Refresh?.IsActive == true) await Task.Delay(30, timeout.Token);
    }
    async Task<ArtifactCommentDto[]> Comments(Guid taskId, Guid runId) =>
        (await caller.GetFromJsonAsync<ArtifactCommentDto[]>($"/api/projects/{project.Id}/tasks/{taskId}/process-runs/{runId}/artifact-comments"))!;

    async Task ChangeDefinition(Guid processId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var definition = (await definitions.GetByIdAsync(processId, default))!;
        definition.SetOpenCodeProfile("test/new-model", "Changed common prompt " + Guid.NewGuid(), "high");
        ChangeStageTexts(definition);
        await definitions.SaveChangesAsync(default);
    }

    async Task<Fixture> CreateFixture(string name, bool completed = false)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, default))!;
        var definition = Definition.Create(name, "Confirm requirements with the user");
        definition.SetOpenCodeProfile("test/old-model", "Old common prompt", null);
        definition.Blocks[0].UpdateStageTitle(definition.Blocks[0].Stages[0].Id, "Requirements");
        var selected = definition.Blocks[0].AddStage("Implementation review", "Review existing implementation and accepted requirements; reuse their results");
        var final = definition.Blocks[0].AddStage("Final verification", "Verify the completed task and record completion");
        var task = savedProject.CreateTask(name, []);
        task.StartProcess(definition);
        var run = task.CurrentProcessRun!;
        task.CompleteCurrentProcessStage(new(null, null, "Confirm requirements", "Requirements drafted", null)
        {
            Artifacts = [new("Requirements.md", "# Draft requirements") { DocumentType = ArtifactDocumentType.Requirements }],
        });
        var firstId = run.Artifacts.Single().Id;
        task.SubmitProcessUserResponse("Requirements approved by the user");
        run.EnsurePendingUserCommentLogged();
        var directory = Directory.CreateDirectory(Path.Combine(root, task.Id.ToString("N"))).FullName;
        task.SetWorktree(directory, "feature/existing");
        task.CompleteCurrentProcessStage(new(null, null, null, "Requirements approved", null)
        {
            Artifacts = [new("Requirements.md", "# Approved requirements v2", firstId) { DocumentType = ArtifactDocumentType.Requirements }],
            WorkingDirectory = directory,
        });
        task.CompleteCurrentProcessStage(new(null, null, "Review the implementation?", "Implementation exists, awaiting review", null));
        var documentId = run.Artifacts.Single(item => item.Content == "# Approved requirements v2").Id;
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        await definitions.AddAsync(definition, default);
        await projects.SaveChangesAsync(default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, run, default);
        var comment = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().AddAsync(run.Id, documentId,
            "Check the approved requirement", new MarkdownCommentAnchor(1, 1, "# Approved requirements v2"), default);
        run.RecordReviewFeedback(run.CurrentStageExecutionId!.Value, "User review feedback", [comment.Id]);
        if (completed)
        {
            task.SubmitProcessUserResponse("Implementation review approved");
            run.EnsurePendingUserCommentLogged();
            task.CompleteCurrentProcessStage(new(null, null, null, "Implementation review completed", null));
            task.CompleteCurrentProcessStage(new(null, null, null, "Final verification completed", null));
        }
        await runs.SaveAsync(task.Id, run, default);
        var old = run.Snapshot;
        definition.SetOpenCodeProfile("test/new-model", "New common prompt", "high");
        ChangeStageTexts(definition);
        await definitions.SaveChangesAsync(default);
        Check(!definition.CaptureSnapshot().StageSnapshots.Any(stage => old.StageSnapshots.Any(previous => previous.Hash == stage.Hash)),
            "Fixture must change every hash.");
        return new(task.Id, run.Id, definition.Id, selected.Id, final.Id, documentId, comment.Id, directory);
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static async Task<ProcessRunDto> ReadRun(HttpClient caller, string endpoint) => (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
static void ChangeStageTexts(Definition definition)
{
    // AI-path fixtures must change both matching criteria, not only the effective model/prompt.
    foreach (var block in definition.Blocks)
        foreach (var stage in block.Stages)
        {
            block.UpdateStageTitle(stage.Id, stage.Title + " updated");
            block.UpdateStageInstructions(stage.Id, stage.Instructions + " Updated instructions.");
        }
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed record Fixture(Guid TaskId, Guid RunId, Guid ProcessId, Guid SelectedStageId, Guid FinalStageId, Guid DocumentId, Guid CommentId, string Directory);

sealed class RecordingRefreshClient(IProcessRefreshClient inner) : IProcessRefreshClient
{
    public ProcessRefreshAssessment? LastAssessment;
    public Task<SavedProcessRefreshInput?> ReadOriginalInputAsync(string sessionId, CancellationToken token) => inner.ReadOriginalInputAsync(sessionId, token);
    public Task<ProcessRefreshDecision> EvaluateAsync(ProcessRefreshAssessment request, Func<OpenCodeChatReference, Task> sessionCreated,
        Func<string, Task> messageSelected, Func<ProcessRefreshProgressDto, Task> progressChanged, CancellationToken token)
    {
        LastAssessment = request;
        return inner.EvaluateAsync(request, sessionCreated, messageSelected, progressChanged, token);
    }
}

sealed class RefreshTransport : HttpMessageHandler
{
    public string Mode = "valid";
    public Func<Task>? DuringAssessment;
    public JsonElement LastInput;
    public bool ToolsDenied;
    public bool ModelWasConfigured;
    public TaskCompletionSource AssessmentEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource AssessmentRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int SessionCreates;
    public int ModelPosts;
    public int OriginalPosts;
    public int ContinuationPosts;
    private readonly Dictionary<string, AssessmentSession> sessions = [];
    public void Complete(string sessionId) => sessions[sessionId].Released = true;
    public void MakeLegacy(string sessionId)
    {
        var session = sessions[sessionId];
        var old = session.MessageId;
        var replacement = "msg_legacy_" + sessionId;
        foreach (var message in session.Messages)
        {
            var info = message["info"]!;
            if (info["id"]?.GetValue<string>() == old) info["id"] = replacement;
            if (info["parentID"]?.GetValue<string>() == old) info["parentID"] = replacement;
        }
        session.MessageId = replacement;
    }
    private bool Busy(AssessmentSession session) => session.Mode == "held" ? !AssessmentRelease.Task.IsCompleted :
        session.Mode.EndsWith("-busy") && !session.Released;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/session" && request.Method == HttpMethod.Get)
            return Json(sessions.Select(pair => new { id = pair.Key, title = pair.Value.Title }).ToArray());
        if (path == "/session/status") return Json(sessions.Where(pair => Busy(pair.Value)).ToDictionary(pair => pair.Key, _ => new { type = "busy" }));
        if (path is "/question" or "/permission") return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            using var creation = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            ToolsDenied = creation.RootElement.GetProperty("permission")[0].GetProperty("action").GetString() == "deny";
            var id = "ses_refresh_" + ++SessionCreates;
            sessions[id] = new AssessmentSession { Title = creation.RootElement.GetProperty("title").GetString()! };
            if (Mode == "create-ack-lost") return new(HttpStatusCode.ServiceUnavailable);
            return Json(new { id });
        }
        if (path.EndsWith("/abort")) return Json(new { });
        var sessionId = path.Split('/')[2];
        var session = sessions[sessionId];
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get)
        {
            if (session.FailReads > 0) { session.FailReads--; return new(HttpStatusCode.ServiceUnavailable); }
            if (session.Messages.Count > 0 && !Busy(session) && session.Mode != "idle-interrupted" &&
                !session.Messages.Any(item => item["info"]!["parentID"]?.GetValue<string>() == session.MessageId)) AddAnswer(session);
            return Json(session.Messages.ToArray());
        }
        if (!path.EndsWith("/prompt_async")) throw new InvalidOperationException("Unexpected assessment request: " + path);
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var body = payload.RootElement;
        ToolsDenied &= body.GetProperty("tools").EnumerateObject().All(property => !property.Value.GetBoolean());
        ModelWasConfigured = body.GetProperty("model").GetProperty("modelID").GetString() == "new-model" && body.GetProperty("variant").GetString() == "high";
        ModelPosts++;
        if (Mode == "http-error" || Mode == "before-send") return new(HttpStatusCode.ServiceUnavailable);
        var prompt = body.GetProperty("parts")[0].GetProperty("text").GetString()!;
        var messageId = body.GetProperty("messageID").GetString()!;
        if (session.Messages.Any(item => item["info"]!["id"]?.GetValue<string>() == messageId)) throw new InvalidOperationException("Duplicate assessment dispatch.");
        if (prompt.StartsWith('{'))
        {
            using var input = JsonDocument.Parse(prompt);
            LastInput = session.Input = input.RootElement.Clone();
            session.Mode = Mode;
            OriginalPosts++;
        }
        else
        {
            if (!prompt.Contains("Continue the existing") || prompt.Contains("updatedDefinition")) throw new InvalidOperationException("Continuation restarted the original assessment.");
            session.Mode = "valid";
            ContinuationPosts++;
        }
        session.MessageId = messageId;
        session.Messages.Add(System.Text.Json.JsonSerializer.SerializeToNode(new { info = new { id = messageId, role = "user" }, parts = new[] { new { type = "text", text = prompt } } })!);
        if (Mode == "held") AssessmentEntered.TrySetResult();
        if (DuringAssessment is { } callback) await callback();
        if (Mode == "timeout") throw new TaskCanceledException("Simulated model timeout");
        if (Mode.StartsWith("read-failure")) session.FailReads = 1;
        if (Mode.StartsWith("lost-submit") || Mode == "idle-interrupted") return new(HttpStatusCode.ServiceUnavailable);
        return Json(new { });
    }
    private static void AddAnswer(AssessmentSession session)
    {
        if (session.Mode == "model-error")
        {
            session.Messages.Add(JsonSerializer.SerializeToNode(new { info = new { id = "answer_" + session.MessageId, role = "assistant", parentID = session.MessageId,
                error = new { name = "ModelUnavailable" }, finish = "stop" }, parts = Array.Empty<object>() })!);
            return;
        }
        var stages = session.Input.GetProperty("updatedDefinition").GetProperty("blocks")[0].GetProperty("stages");
        var index = session.Input.GetProperty("previousState").GetProperty("status").GetString() == "Completed" ? 2 : 1;
        var stageId = session.Mode == "unknown-stage" ? Guid.NewGuid() : stages[index].GetProperty("stageId").GetGuid();
        var text = session.Mode switch
        {
            "json" => "Not JSON",
            "missing-field" => JsonSerializer.Serialize(new { stageId, completedWork = "Requirements approved", remainingWork = "Review existing work" }),
            "null-field" => JsonSerializer.Serialize(new { stageId, completedWork = (string?)null, remainingWork = "Review", reason = "Existing work" }),
            _ => JsonSerializer.Serialize(new { stageId, completedWork = "Requirements approved: prior conclusion and user answer", remainingWork = "Review the existing implementation", reason = "Continue review without repeating requirements" }),
        };
        session.Messages.Add(JsonSerializer.SerializeToNode(new { info = new { id = "answer_" + session.MessageId, role = "assistant", parentID = session.MessageId,
            finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } })!);
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class AssessmentSession
    {
        public string Title = "";
        public string Mode = "valid";
        public string MessageId = "";
        public JsonElement Input;
        public bool Released;
        public int FailReads;
        public List<System.Text.Json.Nodes.JsonNode> Messages = [];
    }
}

sealed class StageTransport : HttpMessageHandler
{
    private readonly List<object> messages = [];
    public Guid ExpectedDocumentId;
    public string Context = "";
    public string ReviewContext = "";
    public string Directory = "";
    public bool WorkReceivedCurrentEdition;
    private string documentContext = "";
    private const string Marker = "Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question" || path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path.EndsWith("/abort")) return Json(true);
        if (path == "/session/status" || request.Method == HttpMethod.Patch) return Json(new { });
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            Directory = WebUtility.UrlDecode(request.RequestUri.Query.Split('=', 2)[1]);
            return Json(new { id = "ses_stage", directory = Directory });
        }
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages.ToArray());
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = document.RootElement;
            var id = body.GetProperty("messageID").GetString()!;
            var text = body.GetProperty("parts")[0].GetProperty("text").GetString()!;
            messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
            if (text.StartsWith("TodoGraph Stage execution context")) Context = text;
            if (text.StartsWith("TodoGraph document edition")) documentContext += text;
            if (text.StartsWith("TodoGraph review comment")) ReviewContext += text;
            if (path.EndsWith("/prompt_async"))
            {
                using var documents = JsonDocument.Parse(text[(text.LastIndexOf(Marker, StringComparison.Ordinal) + Marker.Length)..]);
                var current = documents.RootElement.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Requirements.md");
                if (id.EndsWith("_work"))
                    WorkReceivedCurrentEdition = current.GetProperty("artifactId").GetGuid() == ExpectedDocumentId && documentContext.Contains("# Approved requirements v2");
                var answer = id.EndsWith("_work") ? "Verified using the existing requirements document." : JsonSerializer.Serialize(new ProcessStageResult(null, null,
                    "Confirm the verified result", "Continued review using prior work", null)
                {
                    Artifacts = [new("Requirements.md", "# Verified requirements v3", ExpectedDocumentId) { DocumentType = ArtifactDocumentType.Requirements }],
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = answer } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected Stage request: {request.Method} {path}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
