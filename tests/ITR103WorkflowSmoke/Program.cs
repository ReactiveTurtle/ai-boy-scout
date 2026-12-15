using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (args.Length < 2) throw new ArgumentException("Supply the approved temporary root and Playwright module path for this end-to-end fixture.");
var root = Directory.CreateDirectory(Path.Combine(args[0], $"workflow-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "workflow.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new WorkflowTransport(root);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles(); app.UseStaticFiles();
    app.MapProcessEndpoints(); app.MapProjectEndpoints(); app.MapProcessRunEndpoints(); app.MapInboxEndpoints();
    app.MapGet("/api/opencode/models", () => new[] { new OpenCodeModelOption("test/model", "test", "Fixture model", []) });
    app.MapFallbackToFile("index.html");

    var definition = Definition.Create("Workflow fixture", "Discuss before implementation");
    definition.MarkAsDefault();
    definition.SetOpenCodeProfile("test/model", "Return the controlled Stage result", null);
    var block = definition.Blocks[0];
    var discussion = block.Stages[0];
    block.UpdateStageTitle(discussion.Id, "Discussion fixture");
    var review = block.AddStage("Review fixture", "Review the published discussion");
    var implementation = block.AddStage("Implementation fixture", "Implement only after actual approval");
    block.ConfigureStageBehavior(discussion.Id, "Task understanding is explicit", null);
    block.ConfigureStageBehavior(review.Id, "The human approved the current Markdown", new ProcessStageWorkflow(
        [new("approve", "Implement", implementation.Id, true), new("revise", "Discuss again", discussion.Id, false)],
        [new("name", "Reviewer name", StageInputKind.Text, true), new("comment", "Review comment", StageInputKind.Multiline, false),
         new("read", "I read the current document", StageInputKind.Checkbox, true)],
        [new("approve", "Approve fixture", true), new("revise", "Revise fixture", false)], true));
    var project = Project.Create("Workflow HTTP smoke", root);
    var task = project.CreateTask("Check actual discussion and approval", []);
    task.StartProcess(definition);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
        await BuiltInDefaultProcessSeeder.SeedAsync(db);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    var behaviorEndpoint = $"/api/processes/{definition.Id}/blocks/{block.Id}/stages/{review.Id}/behavior";
    var catalog = (await caller.GetFromJsonAsync<ProcessDto>($"/api/processes/{definition.Id}"))!;
    Check(catalog.Blocks[0].Stages[1].CompletionCriteria == "The human approved the current Markdown" &&
          catalog.Blocks[0].Stages[1].Workflow!.Actions.Count == 2, "API/storage lost configured Stage behavior.");
    var badWorkflow = new { requiresApproval = true, transitions = new[] { new { id = "bad", label = "Unknown target", targetStageId = Guid.NewGuid(), requiresCompletion = true } },
        fields = Array.Empty<object>(), actions = new[] { new { id = "approve", label = "Approve", isApproval = true } } };
    Check((await caller.PutAsJsonAsync(behaviorEndpoint, new { completionCriteria = "Must not save", workflow = badWorkflow })).StatusCode == HttpStatusCode.BadRequest,
        "Unknown transition target was accepted.");
    Check((await caller.GetFromJsonAsync<ProcessDto>($"/api/processes/{definition.Id}"))!.Blocks[0].Stages[1].CompletionCriteria == catalog.Blocks[0].Stages[1].CompletionCriteria,
        "Rejected behavior update partially saved.");
    await Browser("configure", task.Id);

    var worker = NewWorker();
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await Until(async () => (await Read(task.Id)).Status == ProcessRunStatus.WaitingForUser);
        var waiting = await Read(task.Id);
        Check(waiting.CurrentStageWorkflow!.Actions[0].Label == "Approve fixture", "Catalog edit rewrote an existing run snapshot.");
        (await caller.PostAsJsonAsync(endpoint + "/user-response", new { response = "Approved in plain text without an action" })).EnsureSuccessStatusCode();
        await Until(async () => { var current = await Read(task.Id); return current.Status == ProcessRunStatus.WaitingForUser && current.PendingInteractionId != waiting.PendingInteractionId; });
        waiting = await Read(task.Id);
        Check(waiting.StageExecutions.Count == 2, "A plain-text claim bypassed the explicit approval gate.");
        var commentedArtifact = waiting.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown);
        var addedComment = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{task.Id}/process-runs/{waiting.Id}/artifacts/{commentedArtifact.Id}/comments",
            new { text = "Explain the unknown term and clarify the task boundary" });
        addedComment.EnsureSuccessStatusCode();
        var savedComment = (await addedComment.Content.ReadFromJsonAsync<ArtifactCommentDto>())!;
        (await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{task.Id}/process-runs/{waiting.Id}/artifact-review",
            new { stageExecutionId = waiting.CurrentStageExecutionId, commentIds = new[] { savedComment.Id } })).EnsureSuccessStatusCode();
        var priorInteraction = waiting.PendingInteractionId;
        await Until(async () => { var current = await Read(task.Id); return current.Status == ProcessRunStatus.WaitingForUser && current.PendingInteractionId != priorInteraction; });
        waiting = await Read(task.Id);
        Check(waiting.StageExecutions.Count(item => item.StageId == discussion.Id) == 2 && waiting.Artifacts.Any(item => item.SourceArtifactId == commentedArtifact.Id),
            "Selected exact-version comments did not return to discussion and publish a revision.");
        var invalid = Request(waiting, "approve", new Dictionary<string, string>());
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", invalid)).StatusCode == HttpStatusCode.BadRequest, "Missing required inputs were accepted.");
        var valid = Request(waiting, "revise", ValidValues());
        var wrongVersions = valid with { ArtifactIds = [] };
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", wrongVersions)).StatusCode == HttpStatusCode.Conflict, "Stale artifact versions were accepted.");
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", valid with { ExpectedRunId = Guid.NewGuid() })).StatusCode == HttpStatusCode.Conflict,
            "Stale run was accepted.");
        Check((await Read(task.Id)).PendingInteractionId == waiting.PendingInteractionId, "Invalid requests consumed the interaction.");
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", valid with { ActionId = "unknown" })).StatusCode == HttpStatusCode.BadRequest,
            "Unknown action was accepted.");
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", valid with { Values = new Dictionary<string, string> { ["name"] = "Reviewer", ["read"] = "false" } })).StatusCode == HttpStatusCode.BadRequest,
            "An unchecked required checkbox was accepted.");
        var simultaneous = await Task.WhenAll(caller.PostAsJsonAsync(endpoint + "/continue", valid), caller.PostAsJsonAsync(endpoint + "/continue", valid));
        Check(simultaneous.Count(item => item.IsSuccessStatusCode) == 1 && simultaneous.Count(item => item.StatusCode == HttpStatusCode.Conflict) == 1,
            "Duplicate continuation was accepted twice or returned an unexpected status.");
        await Until(async () => { var value = await Read(task.Id); return value.Status == ProcessRunStatus.WaitingForUser && value.PendingInteractionId != waiting.PendingInteractionId; });
        var revised = await Read(task.Id);
        Check(revised.StageExecutions.Count(item => item.StageId == discussion.Id) == 3 && revised.Artifacts.Count(item => item.DocumentType == ArtifactDocumentType.Requirements) == 3 &&
              revised.Artifacts.Single(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback).ReviewDetails!.CommentIds.SequenceEqual([savedComment.Id]),
            "Human remarks did not produce a fresh discussion/review cycle and a new Markdown version.");
        Check((await caller.PostAsJsonAsync(endpoint + "/continue", valid)).StatusCode == HttpStatusCode.Conflict, "A previous review action resumed a new review round.");
        await worker.StopAsync(CancellationToken.None);
        worker.Dispose();
        worker = NewWorker();
        await worker.StartAsync(CancellationToken.None);
        Check((await Read(task.Id)).PendingInteractionId == revised.PendingInteractionId, "Worker reconstruction lost the pending interaction.");
        if (args.Length > 1) await Browser("approve", task.Id);
        else (await caller.PostAsJsonAsync(endpoint + "/continue", Request(revised, "approve", ValidValues()))).EnsureSuccessStatusCode();
        await Until(async () => (await Read(task.Id)).Status == ProcessRunStatus.Completed);
        var completed = await Read(task.Id);
        Check(completed.TaskLog.Count(item => item.Kind == "StageAssessment") >= 5 && completed.TaskLog.Count(item => item.Kind == "UserComment") == 4,
            "Decision evidence/user intent was not retained exactly once.");

        // Real worker rejects missing assessments, unknown routes and false/forged success before changing task state.
        foreach (var kind in new[] { "unknown-route", "false-success", "forged-approval", "missing-decision", "approval-with-revision" })
        {
            var bad = Definition.Create("Reject " + kind, "Controlled invalid decision");
            bad.SetOpenCodeProfile("test/model", "Return an invalid result for verification", null);
            var badBlock = bad.Blocks[0];
            var badStage = badBlock.Stages[0];
            badBlock.UpdateStageTitle(badStage.Id, kind);
            badBlock.ConfigureStageBehavior(badStage.Id, "A supported decision and real human approval", new ProcessStageWorkflow(
                [new("finish", "Finish", null, true)], [], [new("approve", "Approve", true)], true));
            var badTaskId = await AddTask(bad, kind);
            if (kind == "approval-with-revision")
            {
                await Until(async () => (await Read(badTaskId)).Status == ProcessRunStatus.WaitingForUser);
                var asked = await Read(badTaskId);
                (await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{badTaskId}/process-run/continue",
                    Request(asked, "approve", new Dictionary<string, string>()))).EnsureSuccessStatusCode();
            }
            await Until(async () => (await Read(badTaskId)).Status == ProcessRunStatus.Blocked);
            var rejected = await Read(badTaskId);
            Check(rejected.CurrentStageId == badStage.Id && rejected.Artifacts.Count == 0 &&
                  (kind == "approval-with-revision" ? rejected.TaskLog.Count(item => item.Kind == "UserComment") == 1 : rejected.TaskLog.Count == 0),
                "An invalid agent decision partially advanced or published output.");
        }

        // Latest template is explicitly installable without overwriting the editable existing Process.
        var createdResponse = await caller.PostAsJsonAsync("/api/processes/from-template", new { });
        createdResponse.EnsureSuccessStatusCode();
        var templateDto = (await createdResponse.Content.ReadFromJsonAsync<ProcessDto>())!;
        Check(!templateDto.IsBuiltInDefault && templateDto.OpenCodeModel == "test/model" && templateDto.Blocks[0].Stages.Count >= 20,
            "Creating the latest template lost model readiness or replaced the existing default.");
        Definition template;
        await using (var scope = app.Services.CreateAsyncScope())
            template = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(templateDto.Id, CancellationToken.None))!;
        var templateTaskId = await AddTask(template, "Full main-discussion flow", addDefinition: false);
        var approvalCount = 0;
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            var current = await Read(templateTaskId);
            if (current.Status == ProcessRunStatus.Completed) break;
            Check(current.Status != ProcessRunStatus.Blocked, "Standard template blocked: " + current.Error);
            if (current.Status == ProcessRunStatus.WaitingForUser)
            {
                if (current.CurrentStageWorkflow?.Actions.Count > 0)
                {
                    var request = Request(current, "approve", new Dictionary<string, string> { ["comment"] = "Approved current exact versions" });
                    (await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{templateTaskId}/process-run/continue", request)).EnsureSuccessStatusCode();
                    approvalCount++;
                }
                else
                    (await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{templateTaskId}/process-run/user-response",
                        new { response = "https://gitlab.example/project/-/merge_requests/103" })).EnsureSuccessStatusCode();
            }
            if (timeout.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("Standard template did not finish.");
            await Task.Delay(40);
        }
        var full = await Read(templateTaskId);
        Check(approvalCount == 5 && full.StageExecutions.Count(item => item.StageTitle == "Обсуждение требований и решения на базовой ветке") == 3 &&
              full.StageExecutions.Count(item => item.StageTitle == "Критика обсуждения: понимание и границы") == 3 &&
              full.StageExecutions.Count(item => item.StageTitle == "Критика обсуждения: читаемость и решение") == 3,
            "Main drift did not invalidate discussion/review and require new approval cycles.");
        var worktreeIndex = transport.Calls.FindIndex(item => item.Title == "Создание worktree после согласования");
        Check(worktreeIndex > 0 && transport.Calls.Take(worktreeIndex).All(item => item.Directory == root) &&
              transport.Calls.Skip(worktreeIndex + 1).Where(item => item.Title.StartsWith("Реализация:")).All(item => item.Directory == transport.WorkingDirectory),
            "Worktree directory was handed off before approval or not used by implementation layers.");
        Check(full.StageExecutions.Count(item => item.StageTitle == "Исправления по GitLab review") == 2 &&
              full.TaskLog.Any(item => item.Kind == "StageAssessment" && item.Text.Contains("rediscover")), "GitLab loop or route evidence was missing.");
        Check(transport.Calls.Where(item => item.Workflow is not null).All(item => item.Prompt.Contains("Completion criterion:")),
            "Worker failed to provide the Stage criterion and workflow to OpenCode.");
        Check(full.GitLabMergeRequestUrl == "https://gitlab.example/project/-/merge_requests/103" &&
              full.StageExecutions.Last().StageTitle == "Ожидание интеграции каскада", "Own MR capture or final main integration verification was missing.");
        Console.WriteLine("PASS: HTTP/SQLite/worker/template verify criteria/configuration, snapshot immutability, required/stale/duplicate actions, discussion revisions, agent decision rejection, main-drift loops, five real approval gates, layer ordering/directory handoff and GitLab loop.");
    }
    finally { await worker.StopAsync(CancellationToken.None); worker.Dispose(); }
    var beforeRefresh = await Read(task.Id);
    (await caller.PostAsJsonAsync(endpoint + "/refresh", new { expectedRunId = beforeRefresh.Id })).EnsureSuccessStatusCode();
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var history = (await runs.ListSupersededAsync(task.Id, CancellationToken.None)).Single();
        var current = (await runs.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
        var priorReview = history.Snapshot.StageSnapshots.Single(item => item.Title == "Review fixture");
        var newReview = current.Snapshot.StageSnapshots.Single(item => item.Title == "Review fixture");
        Check(priorReview.Workflow!.Actions[0].Label == "Approve fixture" && newReview.Hash != priorReview.Hash &&
              newReview.Workflow!.Actions[0].Label == (args.Length > 1 ? "Approve browser label" : "Approve fixture"),
            "Run refresh/history lost the immutable workflow or the updated catalog behavior.");
    }
    await app.StopAsync();

    OpenCodeProcessRunWorker NewWorker() => new(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    async Task<ProcessRunDto> Read(Guid id) => (await caller.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{project.Id}/tasks/{id}/process-run"))!;
    async Task<Guid> AddTask(Definition process, string description, bool addDefinition = true)
    {
        await using var scope = app.Services.CreateAsyncScope();
        if (addDefinition) await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, CancellationToken.None);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var saved = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var created = saved.CreateTask(description, []);
        created.StartProcess(process);
        await projects.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(created.Id, created.CurrentProcessRun!, CancellationToken.None);
        return created.Id;
    }
    async Task Browser(string phase, Guid id)
    {
        if (args.Length < 2) return;
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR103WorkflowSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), id.ToString(), definition.Id.ToString(), phase })
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "Workflow browser phase failed: " + phase);
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static Dictionary<string, string> ValidValues() => new() { ["name"] = "Reviewer", ["read"] = "true", ["comment"] = "Please apply these remarks" };
static ContinueStageRequest Request(ProcessRunDto run, string action, IReadOnlyDictionary<string, string> values)
{
    var replaced = run.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId.HasValue).Select(item => item.SourceArtifactId!.Value).ToHashSet();
    return new(run.Id, run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, action, values,
        run.Artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && !replaced.Contains(item.Id)).Select(item => item.Id).ToArray());
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> action)
{
    var clock = Stopwatch.StartNew();
    while (!await action()) { if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Workflow fixture transition did not occur."); await Task.Delay(40); }
}

sealed record PromptCall(string Title, string Prompt, string Context, string Directory, ProcessStageWorkflow? Workflow, string UserComment);
sealed class WorkflowTransport(string root) : HttpMessageHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> contexts = new();
    private readonly ConcurrentDictionary<string, string> lastComments = new();
    private readonly ConcurrentDictionary<string, string> directories = new();
    private readonly Dictionary<string, int> counts = new();
    public List<PromptCall> Calls { get; } = [];
    public string WorkingDirectory { get; } = Directory.CreateDirectory(Path.Combine(root, "worktree-fixture")).FullName;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
        var directory = query.TryGetValue("directory", out var requestedDirectory) ? requestedDirectory.ToString() : root;
        if (path == "/project") return Json(new[] { new { id = "fixture", worktree = root, sandboxes = new[] { WorkingDirectory } } });
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var sessionId = "ses_" + Guid.NewGuid().ToString("N");
            directories[sessionId] = directory; messages[sessionId] = [];
            return Json(new { id = sessionId, directory });
        }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/abort")) return Json(true);
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) { lock (messages[session]) return Json(messages[session].ToArray()); }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = doc.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
            lock (messages[session]) messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (text.StartsWith("TodoGraph Stage execution context")) contexts[session] = text;
            if (text.StartsWith("User comment:")) lastComments[session] = text;
            if (path.EndsWith("/prompt_async"))
            {
                var context = contexts[session];
                var title = Regex.Match(context, @"Stage: (.+) \([0-9a-f-]+\); execution").Groups[1].Value;
                var workflowText = context.Split('\n').Single(line => line.StartsWith("Configured workflow: "))["Configured workflow: ".Length..];
                var workflow = workflowText.StartsWith('{') ? ProcessStageWorkflow.FromJson(workflowText) : null;
                var call = new PromptCall(title, text, context, directories[session], workflow, lastComments.GetValueOrDefault(session) ?? "");
                Calls.Add(call);
                var result = Result(call);
                lock (messages[session]) messages[session].Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result, JsonOptions) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected fixture call: {request.Method} {path}");
    }

    private ProcessStageResult Result(PromptCall call)
    {
        var number = counts.GetValueOrDefault(call.Title) + 1; counts[call.Title] = number;
        var result = new ProcessStageResult(null, null, null, "Controlled result: " + call.Title, null)
        { Decision = new StageDecision(true, "Controlled scenario evidence", null) };
        if (call.Title == "unknown-route") return result with { Decision = new(true, "Invalid choice", "not-configured") };
        if (call.Title == "false-success") return result with { Decision = new(false, "Condition not met", "finish") };
        if (call.Title == "forged-approval") return result with { Decision = new(true, "I claim the user approved", "finish") };
        if (call.Title == "missing-decision") return result with { Decision = null };
        if (call.Title == "approval-with-revision") return call.Prompt.Contains("\"IsApproval\":true")
            ? result with { Decision = new(true, "New content was not reviewed", "finish"), Artifacts = [new("Changed.md", "# New unreviewed content")] }
            : result with { UserPrompt = "Approve this interaction", Decision = new(false, "Need a real approval first", null) };
        if (call.Title is "Discussion fixture" or "Обсуждение требований и решения на базовой ветке")
            return Markdown(result, call, "Discussion.md", $"# Task understanding\n\nVersion {number}. Explicit boundaries and explained terminology.");
        if (call.Title is "Задача, базовая ветка и цепочка MR" or "Fetch и влияние изменений базовой цепочки" or "Актуальность базовой цепочки после ожидания")
        {
            result = Markdown(result, call, "Baseline.md", $"# Baseline\n\nControlled main SHA and impact assessment {number}.");
            if (call.Title == "Задача, базовая ветка и цепочка MR") return result with { TaskNumber = "DEMO-103", ParentBranch = "main" };
            var changed = number == 1;
            var route = call.Title == "Fetch и влияние изменений базовой цепочки" ? changed ? "rediscover" : "review" : changed ? "discuss" : "worktree";
            return result with { Decision = new(!changed, changed ? "Controlled relevant main drift; repeat discussion" : "Controlled main change has no effect", route) };
        }
        if (call.Title == "Артефакт изменений по слоям на базовой ветке") return Markdown(result, call, "LayerChanges.md", "# Layer changes\n\nDomain -> Application -> Infrastructure -> API -> UI; scope and checks.");
        if (call.Title == "Создание worktree после согласования") return result with { WorkingDirectory = WorkingDirectory };
        if (call.Title == "Проверка результата по сценариям") return Markdown(result, call, "Implementation.md", "# Implemented result\n\nControlled layer verification.") with { Decision = new(true, "The confirmed base remains applicable", "review") };
        if (call.Title == "Проверка базовой цепочки перед MR") return result with { Decision = new(true, "Confirmed target and chain are current", "mr") };
        if (call.Title == "Ожидание интеграции каскада") return Markdown(result, call, "Integration.md", "# Integration\n\nOwn reviewed MR changes are present in main; no unresolved dependency.")
            with { Decision = new(true, "Ordinary main-based MR is actually integrated", "finish") };
        if (call.Workflow?.Actions.Count > 0)
        {
            if (call.UserComment.Contains("Внутреннее ревью Markdown-артефактов"))
                return result with { Decision = new(false, "Selected exact-version remarks require new discussion", call.Workflow.Transitions.First(item => item.RequiresCompletion == false).Id) };
            var marker = "Latest submitted user intent: ";
            var intentJson = call.Prompt.Contains(marker) ? call.Prompt[(call.Prompt.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length)..] : "null";
            var action = JsonSerializer.Deserialize<SubmittedStageAction>(intentJson.Split('\n')[0]);
            if (action is null) return result with { UserPrompt = "Review the current exact Markdown versions and choose an action.", Decision = new(false, "Human intent is required", null) };
            var route = action.IsApproval ? call.Workflow.Transitions.First(item => item.RequiresCompletion == true) : call.Workflow.Transitions.First(item => item.RequiresCompletion == false);
            return result with { Decision = new(action.IsApproval, "Use actual recorded user intent", route.Id) };
        }
        if (call.Title == "Запрос GitLab merge request" && number == 1)
            return result with { UserPrompt = "Send the MR URL", Decision = new(false, "Need the user-created MR URL", null) };
        if (call.Title == "Запрос GitLab merge request") return result with { GitLabMergeRequestUrl = "https://gitlab.example/project/-/merge_requests/103" };
        if (call.Title == "Исправления по GitLab review") return result with { Decision = new(true, "Controlled current GitLab state", number == 1 ? "commit" : "integrate") };
        if (call.Title == "Локальный коммит по GitLab review") return result with { Decision = new(true, "Controlled commit SHA and comment ID", "review") };
        return result;
    }
    private static ProcessStageResult Markdown(ProcessStageResult result, PromptCall call, string name, string text)
    {
        var versions = Regex.Matches(call.Context, @"Artifact ID: ([0-9a-f-]+); name: " + Regex.Escape(name) + ";");
        var previous = versions.Count == 0 ? (Guid?)null : Guid.Parse(versions[^1].Groups[1].Value);
        var purpose = name == "Discussion.md" ? ArtifactDocumentType.Requirements
            : name == "Implementation.md" ? ArtifactDocumentType.EngineeringDecisions : ArtifactDocumentType.Supporting;
        return result with { Artifacts = [new ProcessArtifactResult(name, text, previous) { DocumentType = purpose }] };
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json") };
}
