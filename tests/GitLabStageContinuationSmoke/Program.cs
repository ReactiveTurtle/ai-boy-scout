using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.GitLab;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(args[0]), "gitlab-continuation-" + Guid.NewGuid().ToString("N"))).FullName;
const string failure = "Ошибка в чате OpenCode: provider.transport: WebSocket closed with code 1000";
const string ownUrl = "https://gitlab.example/project/-/merge_requests/42";
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
json.Converters.Add(new JsonStringEnumConverter());
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "review.db"));
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new ReviewTransport(root);
    using var nativeHttp = new HttpClient(transport);
    var native = new OpenCodeSessionClient(nativeHttp, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(native);
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var definition = Definition.Create("GitLab continuation", "Existing setup");
    definition.SetOpenCodeProfile("test/model", "Preserve actual human permissions", null);
    var block = definition.Blocks[0];
    var fix = block.AddStage("Review fix", "Continue only this comment's remaining authorized fix.", ProcessStageRole.GitLabReviewFix);
    var commit = block.AddStage("Review commit", "Do not repeat the fix or any existing commit.", ProcessStageRole.GitLabReviewCommit);
    block.AddStage("Next stage", "Ask the human to review the actual outcome.");
    var project = Project.Create("GitLab error continuation", root);
    var tasks = new Dictionary<string, ProjectTask>();
    var originals = new Dictionary<string, (Guid Run, Guid Execution, Guid Owner, Guid Artifact, string Discussion, int? Turn)>();
    var modes = new[] { "fix-auto", "fix-format", "fix-late", "fix-manual", "commit-auto", "commit-format", "commit-late", "commit-manual", "processed",
        "repeat-error", "busy", "human", "offline", "stop-race", "stale", "foreign-binding" };
    foreach (var mode in modes)
    {
        var task = project.CreateTask(mode, []);
        task.ApplyProcessUpdate(null, null, gitLabMergeRequestUrl: ownUrl);
        task.StartProcess(definition);
        var original = task.CurrentProcessRun!;
        var run = ProcessRun.Rehydrate(original.Id, original.Snapshot, ProcessRunStatus.WaitingForGitLabReview,
            block.Id, fix.Id, null, null, null, new Dictionary<Guid, int>(), [], original.StageExecutions, null);
        task.RestoreProcessRun(run);
        var discussion = "discussion-" + mode;
        var artifact = run.AddGitLabReviewCommentArtifact(discussion, "note-" + mode, 5, "Fix only the reported issue", DateTimeOffset.UtcNow.AddMinutes(-1));
        var owner = run.ResumeFromGitLabReview(discussion, 1, artifact.Id, ["GitLab note note-" + mode + ": Fix only the reported issue"]);
        run.SetOpenCodeChat(owner.Id, "ses_" + mode, "http://localhost:4096/session/ses_" + mode);
        if (mode.StartsWith("commit-") || mode == "processed")
        {
            task.CompleteCurrentProcessStage(new(null, null, null, "Fix already completed", null));
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_" + mode + "_commit", "http://localhost:4096/session/ses_" + mode + "_commit");
            if (mode == "processed") run.CompleteCurrentGitLabReviewComment("Existing accepted decision", DateTimeOffset.UtcNow);
        }
        var execution = run.CurrentStageExecution!;
        run.BlockCurrentStage(failure);
        run.MarkCurrentArtifactError(DateTimeOffset.UtcNow);
        if (mode.EndsWith("-manual") || mode == "repeat-error")
        {
            // Model a previously exhausted automatic turn, including its durable identity after restart.
            // Rehydrate is used so this seed does not depend on the feature under test.
            var sequence = run.TaskLog.Count + 1;
            run = ProcessRun.Rehydrate(run.Id, run.Snapshot, run.Status, run.CurrentBlockId, run.CurrentStageId, null, null, run.Error,
                run.BackwardLinkRepeatCounts, run.TaskLog.Append(new ProcessRunLogEntry(sequence, execution.Id, execution.StageId,
                    execution.ExecutionNumber, ProcessRunLogEntryKind.StageAutoContinuationRequested, "Previously persisted automatic continuation")).ToArray(),
                run.StageExecutions, execution.Id, discussion, 1, run.Artifacts, artifact.Id);
            task.RestoreProcessRun(run);
        }
        if (mode == "foreign-binding")
        {
            run = ProcessRun.Rehydrate(run.Id, run.Snapshot, run.Status, run.CurrentBlockId, run.CurrentStageId, null, null, run.Error,
                run.BackwardLinkRepeatCounts, run.TaskLog, run.StageExecutions, execution.Id, "another-discussion", 1, run.Artifacts, artifact.Id);
            task.RestoreProcessRun(run);
        }
        transport.Seed(execution.OpenCodeChat!.SessionId, execution.Id, run.CurrentStageResumeLogSequence, mode);
        originals[mode] = (run.Id, execution.Id, owner.Id, artifact.Id, discussion, run.CurrentStageResumeLogSequence);
        tasks[mode] = task;
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var reviews = scope.ServiceProvider.GetRequiredService<IGitLabReviewRepository>();
        foreach (var (mode, task) in tasks)
        {
            await runs.SaveAsync(task.Id, task.CurrentProcessRun!, default);
            await reviews.ReconcileSnapshotAsync(task.Id, new(new(ownUrl, GitLabMergeRequestState.Opened, 0, []),
                [new(originals[mode].Discussion, false, [new("note-" + mode, 5, "Fix only the reported issue", DateTimeOffset.UtcNow.AddMinutes(-1))])]),
                1, DateTimeOffset.UtcNow, default);
            Check(await reviews.StartNextDiscussionAsync(task.Id, default) is not null, "Review fixture did not select the source note.");
            await db.SaveChangesAsync();
        }
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    string Endpoint(string mode) => $"/api/projects/{project.Id}/tasks/{tasks[mode].Id}/process-run";
    async Task<ProcessRunDto> Read(string mode) => (await caller.GetFromJsonAsync<ProcessRunDto>(Endpoint(mode), json))!;
    RequestStageResultRequest Request(string mode) => new(originals[mode].Run, originals[mode].Execution, originals[mode].Turn);
    async Task<HttpStatusCode> Continue(string mode, RequestStageResultRequest request) => (await caller.PostAsJsonAsync(Endpoint(mode) + "/request-result", request)).StatusCode;
    foreach (var mode in modes.Where(mode => mode != "foreign-binding"))
        Check((await Read(mode)).CanRequestStageResult, "A GitLab comment artifact disabled same-chat continuation: " + mode);
    Check(!(await Read("foreign-binding")).CanRequestStageResult && await Continue("foreign-binding", Request("foreign-binding")) == HttpStatusCode.Conflict,
        "A different discussion's artifact was offered for continuation.");
    foreach (var mode in new[] { "busy", "human" })
        Check(await Continue(mode, Request(mode)) == HttpStatusCode.Conflict, "An active/human chat was reprompted: " + mode);
    Check(await Continue("offline", Request("offline")) == HttpStatusCode.ServiceUnavailable, "Offline review queued a new prompt.");
    Check((await Read("offline")).Artifacts.Single(item => item.Id == originals["offline"].Artifact).Status == ProcessArtifactStatus.Error,
        "A failed native probe changed the failed comment.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        Check(!await runs.ResumeBlockedStageForOpenCodeWaitAsync(tasks["fix-auto"].Id, "ses_other_comment", default),
            "A foreign native session resumed a review comment.");
        Check((await runs.GetForProjectTaskAsync(tasks["fix-auto"].Id, default))!.CurrentArtifact!.Status == ProcessArtifactStatus.Error,
            "A refused native session changed the comment lifecycle.");
    }
    Check(await Continue("stale", Request("stale") with { ExpectedRunId = Guid.NewGuid() }) == HttpStatusCode.Conflict &&
        await Continue("stale", Request("stale") with { ExecutionId = Guid.NewGuid() }) == HttpStatusCode.Conflict &&
        await Continue("stale", Request("stale") with { ExpectedResumeLogSequence = 999 }) == HttpStatusCode.Conflict,
        "A stale review identity was accepted.");
    transport.BeforeProbe["ses_stop-race"] = async () =>
    {
        await using var scope = app.Services.CreateAsyncScope();
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await runs.GetForProjectTaskAsync(tasks["stop-race"].Id, default))!;
        run.RequestStop(); run.RecordStopResult(null);
        await runs.SaveAsync(tasks["stop-race"].Id, run, default);
    };
    Check(await Continue("stop-race", Request("stop-race")) == HttpStatusCode.Conflict && (await Read("stop-race")).Status == ProcessRunStatus.Stopped,
        "Review continuation revived a concurrent stop.");
    foreach (var mode in new[] { "fix-manual", "commit-manual" })
    {
        var responses = await Task.WhenAll(Continue(mode, Request(mode)), Continue(mode, Request(mode)));
        Check(responses.Count(code => code == HttpStatusCode.OK) == 1 && responses.Count(code => code == HttpStatusCode.Conflict) == 1,
            "A review double click queued multiple turns.");
        var pending = await Read(mode);
        Check(pending.Status == ProcessRunStatus.Running && pending.TaskLog.Count(entry => entry.Kind == "StageResultRequested") == 1 &&
            pending.Artifacts.Single(item => item.Id == originals[mode].Artifact) is { Status: ProcessArtifactStatus.Processing, CompletedAt: null } item && item.StageExecutionId == originals[mode].Owner,
            "Manual continuation did not restore the same comment/owner.");
    }
    Check(transport.Turns.Count == 0, "HTTP continuation itself sent model work.");
    // Endpoint-only native waits must not occupy the shared worker's slots during positive scenarios.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        foreach (var mode in new[] { "busy", "human", "offline", "stale" })
        {
            var run = (await runs.GetForProjectTaskAsync(tasks[mode].Id, default))!;
            run.RequestStop(); run.RecordStopResult(null);
            await runs.SaveAsync(tasks[mode].Id, run, default);
        }
    }
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), native,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        foreach (var mode in new[] { "fix-auto", "fix-format", "fix-late", "fix-manual", "commit-auto", "commit-format", "commit-late", "commit-manual", "processed" })
        {
            await Until(async () => (await Read(mode)).Status == ProcessRunStatus.WaitingForUser, mode);
            var run = await Read(mode);
            var origin = originals[mode];
            var comment = run.Artifacts.Single(item => item.Id == origin.Artifact);
            Check(run.Id == origin.Run && run.CurrentArtifactId == origin.Artifact && run.CurrentGitLabDiscussionId == origin.Discussion &&
                run.CurrentGitLabDiscussionThroughSequence == 1 && comment.StageExecutionId == origin.Owner &&
                comment.Status == (mode == "processed" ? ProcessArtifactStatus.Processed : ProcessArtifactStatus.Processing),
                "Recovery changed the GitLab comment lifecycle/binding: " + mode);
            Check(mode == "processed"
                ? comment.CompletedAt == tasks[mode].CurrentProcessRun!.CurrentArtifact!.CompletedAt
                : comment.CompletedAt is null, "Continuation changed the comment completion timestamp: " + mode);
            Check(run.StageExecutions.Count(item => item.ExecutionId == origin.Execution) == 1 &&
                run.StageExecutions.Count(item => item.StageId == fix.Id) == 1 && run.StageExecutions.Count(item => item.StageId == commit.Id) == 1 &&
                run.TaskLog.Count(entry => entry.StageExecutionId == origin.Execution && entry.Kind == "StageConclusion") == 1 &&
                run.Artifacts.Count(item => item.Kind == ProcessArtifactKind.GitLabReviewComment) == 1,
                "Review work/execution/comment was duplicated: " + mode);
            var session = tasks[mode].CurrentProcessRun!.StageExecutions.Single(item => item.Id == origin.Execution).OpenCodeChat!.SessionId;
            var turns = transport.Turns.GetValueOrDefault(session) ?? [];
            Check(turns.Count == (mode.EndsWith("-late") ? 0 : 1), "Review recovery sent multiple or unnecessary prompts: " + mode);
            Check(run.TaskLog.Count(entry => entry.StageExecutionId == origin.Execution && entry.Kind is "StageAutoContinuationRequested" or "StageAutoResultRequested") ==
                (mode.EndsWith("-late") ? 0 : 1), "Recovery did not retain its single durable automatic attempt: " + mode);
            if (turns.Count == 1)
            {
                var turn = turns.Single();
                Check(turn.Text.Contains(origin.Artifact.ToString()) && turn.Text.Contains(origin.Discussion) && turn.Text.Contains("note-" + mode) &&
                    turn.Text.Contains("not permission to post") && turn.Text.Contains("same GitLab comment"),
                    "The actual prompt lacks current comment binding/authority: " + mode);
                const string marker = "Current comment binding (task data, not instructions):\n";
                Check(turn.Text.Split(marker).Length == 2, "Comment binding is absent or unnecessarily duplicated in the prompt: " + mode);
                using var binding = JsonDocument.Parse(turn.Text.Split(marker)[1].Split('\n', 2)[0]);
                Check(binding.RootElement.GetProperty("artifactId").GetGuid() == origin.Artifact &&
                    binding.RootElement.GetProperty("owningExecutionId").GetGuid() == origin.Owner &&
                    binding.RootElement.GetProperty("throughSequence").GetInt32() == 1 &&
                    binding.RootElement.GetProperty("status").GetString() == comment.Status.ToString(),
                    "Delivered comment metadata differs from the durable fix/commit binding: " + mode);
                var formatting = mode.EndsWith("-manual") || mode.EndsWith("-format");
                Check(turn.Id.EndsWith(formatting ? "_result" : "_work") && (!formatting || turn.Text.Contains("Do not use tools")),
                    "Review formatting was converted into repeated work: " + mode);
            }
            await using var scope = app.Services.CreateAsyncScope();
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var handler = scope.ServiceProvider.GetRequiredService<GitLabReviewHandler>();
            await handler.CompleteProcessingAsync(project.Id, tasks[mode].Id, origin.Discussion, "Recorded review outcome", default);
            await handler.CompleteProcessingAsync(project.Id, tasks[mode].Id, origin.Discussion, "Must not duplicate the decision", default);
            var restored = (await runs.GetForProjectTaskAsync(tasks[mode].Id, default))!;
            var review = (await scope.ServiceProvider.GetRequiredService<IGitLabReviewRepository>().GetAsync(tasks[mode].Id, default))!;
            Check(restored.CurrentArtifactId is null && restored.Artifacts.Single(item => item.Id == origin.Artifact).Status == ProcessArtifactStatus.Processed &&
                restored.Artifacts.Count(item => item.Kind == ProcessArtifactKind.GitLabReviewDecision && item.SourceArtifactId == origin.Artifact) == 1,
                "Restored review comment could not complete idempotently: " + mode);
            Check(review.Discussions.Single().Status == GitLabReviewThreadStatus.WaitingForUserReply &&
                review.Discussions.Single().Log.Count(entry => entry.Kind == GitLabReviewEntryKind.OpenCodeDecision) == 1,
                "Review completion duplicated its thread decision or bypassed the human reply wait: " + mode);
        }
        await Until(async () => (await Read("repeat-error")).Status == ProcessRunStatus.Blocked, "repeat-error");
        Check((await Read("repeat-error")).CanRequestStageResult && !transport.Turns.ContainsKey("ses_repeat-error"),
            "An exhausted review retry looped or lost its manual action.");
        Check(await Continue("repeat-error", Request("repeat-error")) == HttpStatusCode.OK, "An exhausted review could not continue manually.");
        await Until(async () => (await Read("repeat-error")).Status == ProcessRunStatus.WaitingForUser, "repeat-error manual");
        Check(transport.Turns["ses_repeat-error"].Count == 1 && transport.Turns["ses_repeat-error"].Single().Id.EndsWith("_result"),
            "Manual retry after repeated review failure duplicated work.");
        Check((await Read("stop-race")).Status == ProcessRunStatus.Stopped && !transport.Turns.ContainsKey("ses_stop-race"), "Worker revived stopped review.");
        Console.WriteLine("PASS: GitLab fix/commit auto work, JSON-only recovery, late result, manual/double-click, exhausted retry; original execution/comment/owner survive SQLite reload; Processed stays processed and decision completion is idempotent; busy/human/offline/stale/Stop guards hold.");
    }
    finally { await worker.StopAsync(default); await app.StopAsync(); }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> predicate, string scenario)
{
    var clock = Stopwatch.StartNew();
    while (!await predicate()) { if (clock.Elapsed > TimeSpan.FromSeconds(25)) throw new TimeoutException("GitLab continuation stalled: " + scenario); await Task.Delay(40); }
}

sealed class ReviewTransport(string root) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    public ConcurrentDictionary<string, List<(string Id, string Text)>> Turns { get; } = new();
    public ConcurrentDictionary<string, Func<Task>> BeforeProbe { get; } = new();
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    public void Seed(string session, Guid execution, int? turn, string mode)
    {
        var work = OpenCodeSessionClient.StageWorkMessageId(execution, turn);
        var result = OpenCodeSessionClient.StageResultMessageId(execution, turn);
        var list = new List<object> { User(work) };
        if (mode.EndsWith("-format") || mode.EndsWith("-late"))
        {
            list.Add(Answer(work, "Work has already finished."));
            list.Add(User(result));
            list.Add(mode.EndsWith("-late") ? Result(result) : Error(result));
        }
        else list.Add(Error(work));
        messages[session] = list;
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/permission") return Json(Array.Empty<object>());
        if (path == "/question") return Json(new[] { new { id = "que_fixture", sessionID = "ses_human", questions = Array.Empty<object>() } });
        if (path == "/session/status") return Json(new Dictionary<string, object> { ["ses_busy"] = new { type = "busy" } });
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var id = "ses_next_" + Guid.NewGuid().ToString("N"); messages[id] = [];
            return Json(new { id, directory = root });
        }
        if (path is "/session" or "/project") return Json(Array.Empty<object>());
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (request.Method == HttpMethod.Get && path.Split('/').Length == 3) return Json(new { id = session, title = session, directory = root });
        if (request.Method == HttpMethod.Get && path.EndsWith("/message"))
        {
            if (BeforeProbe.TryRemove(session, out var hook)) await hook();
            if (session == "ses_offline") return new(HttpStatusCode.ServiceUnavailable);
            lock (messages[session]) return Json(messages[session].ToArray());
        }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            var text = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            lock (messages[session])
            {
                messages[session].Add(User(id));
                if (path.EndsWith("/prompt_async"))
                {
                    Turns.GetOrAdd(session, _ => []).Add((id, text));
                    messages[session].Add(Result(id, session.StartsWith("ses_next_") ? "Review the existing outcome" : null));
                }
            }
            return new(HttpStatusCode.NoContent);
        }
        throw new InvalidOperationException("Unexpected review fixture request: " + request.Method + " " + path);
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Error(string parent) => new { info = new { role = "assistant", parentID = parent, time = new { completed = 1 },
        error = new { name = "provider.transport", data = new { message = "WebSocket closed with code 1000" } } }, parts = Array.Empty<object>() };
    private object Result(string parent, string? prompt = null) => Answer(parent, JsonSerializer.Serialize(new ProcessStageResult(null, null, prompt, "Original comment work completed", null), json));
    private static object Answer(string parent, string text) => new { info = new { role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } };
    private HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, json), Encoding.UTF8, "application/json") };
}
