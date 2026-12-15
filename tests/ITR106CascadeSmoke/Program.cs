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
using TodoGraph.Application.GitLab;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (args.Length < 2) throw new ArgumentException("Supply the approved temporary root and Playwright module path.");
var root = Directory.CreateDirectory(Path.Combine(args[0], $"cascade-{Guid.NewGuid():N}")).FullName;
const string ownUrl = "https://gitlab.example/project/-/merge_requests/102";
const string parentUrl = "https://gitlab.example/project/-/merge_requests/101";
try
{
    // Dialogue is data, not an implicit own-MR metadata patch, including for historical unconfigured Stages.
    var dialogue = Definition.Create("URL ownership", "Ask about dependencies");
    dialogue.SetOpenCodeProfile("test/model", "Identify the actual MR", null);
    dialogue.Blocks[0].AddStage("Keep own identity", "Ask about another parent");
    var domainProject = Project.Create("Domain ownership", root);
    var domainTask = domainProject.CreateTask("Original child requirements", []);
    domainTask.StartProcess(dialogue);
    domainTask.CompleteCurrentProcessStage(new(null, null, "Send parent MR", "Need baseline", null));
    domainTask.SubmitProcessUserResponse(parentUrl);
    Check(domainTask.GitLabMergeRequestUrl is null, "A raw parent URL became the task's own MR.");
    domainTask.CompleteCurrentProcessStage(new(null, null, null, "Own MR explicitly verified", null) { GitLabMergeRequestUrl = ownUrl });
    domainTask.CompleteCurrentProcessStage(new(null, null, "Another dependency URL?", "Keep own identity", null));
    domainTask.SubmitProcessUserResponse(parentUrl);
    Check(domainTask.GitLabMergeRequestUrl == ownUrl, "Another parent URL replaced an established own MR.");
    domainTask.CompleteCurrentProcessStage(new(null, null, null, "No MR update", null));
    Check(domainTask.GitLabMergeRequestUrl == ownUrl, "A missing own-MR result field cleared existing metadata.");
    try { domainTask.ApplyProcessUpdate("Must not save", null, parentBranch: " ", gitLabMergeRequestUrl: ownUrl); throw new InvalidOperationException("Invalid base metadata was accepted."); }
    catch (ArgumentException) { }
    Check(domainTask.Title is null && domainTask.GitLabMergeRequestUrl == ownUrl, "Rejected baseline metadata partially changed the task.");

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "cascade.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new CascadeTransport(root, ownUrl, parentUrl);
    using var http = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles(); app.UseStaticFiles();
    app.MapProcessEndpoints(); app.MapProjectEndpoints(); app.MapProcessRunEndpoints(); app.MapInboxEndpoints();
    app.MapGitLabReviewEndpoints();
    app.MapPost("/smoke/parents-integrated", () => { transport.Modes["cascade-open"] = "integrated-squash"; return new { ok = true }; });
    app.MapFallbackToFile("index.html");
    var project = Project.Create("Cascade HTTP smoke", root);
    var template = ProcessTemplateLoader.CreateEditable();
    template.SetOpenCodeProfile("test/model", template.OpenCodePrompt!, null);
    var templateBlock = template.Blocks[0];
    var integration = templateBlock.Stages.Single(stage => stage.Title == "Ожидание интеграции каскада");
    var worktree = templateBlock.Stages.Single(stage => stage.Title == "Создание worktree после согласования");
    var clarification = templateBlock.Stages.Single(stage => stage.Title == "Обсуждение требований и решения на базовой ветке");
    Check(templateBlock.Stages.Count == 25 && integration.Workflow!.Actions.Single().IsApproval == false &&
          templateBlock.Stages.Single(stage => stage.Title == "Исправления по GitLab review").Workflow!.Transitions.All(route => route.TargetStageId is not null),
        "The cascade template can complete directly after merging its own MR or lacks its integration step.");
    var integrationTasks = new Dictionary<string, ProjectTask>();
    foreach (var scenario in new[] { "cascade-open", "ordinary-main", "squash-integrated", "parent-closed", "parent-rewritten", "parent-advanced", "target-changed", "dependency-cycle", "missing-ref", "access-denied" })
    {
        var task = project.CreateTask(scenario, []);
        task.ApplyProcessUpdate(null, null, parentBranch: "feature/parent", gitLabMergeRequestUrl: ownUrl);
        task.StartProcess(template);
        var original = task.CurrentProcessRun!;
        var preparation = new ProcessRunStageExecution(Guid.NewGuid(), templateBlock.Id, worktree.Id, 1, 1, null);
        var execution = new ProcessRunStageExecution(Guid.NewGuid(), templateBlock.Id, integration.Id, 2, 1, null);
        var now = DateTimeOffset.UtcNow;
        var baseline = ProcessArtifact.Rehydrate(Guid.NewGuid(), ProcessArtifactKind.Markdown, "Baseline.md", "text/markdown",
            $"# Dependency baseline\n\nRoot: main. Immediate base: feature/parent.\nParent MR: {parentUrl}\nOwn MR: {ownUrl}\nRecorded old parent SHA and own child-only boundary; scenario {scenario}.",
            null, null, null, null, preparation.Id, null, ProcessArtifactStatus.Processed, now, now);
        var directory = ProcessArtifact.Rehydrate(Guid.NewGuid(), ProcessArtifactKind.WorkingDirectory, "Рабочая директория", "text/plain",
            transport.ChildDirectory, null, null, null, null, preparation.Id, null, ProcessArtifactStatus.Processed, now, now);
        var run = ProcessRun.Rehydrate(original.Id, original.Snapshot, ProcessRunStatus.Running, templateBlock.Id, integration.Id,
            null, null, null, new Dictionary<Guid, int>(), [], [preparation, execution], execution.Id, artifacts: [directory, baseline]);
        task.RestoreProcessRun(run);
        integrationTasks[scenario] = task;
    }
    var capture = Definition.Create("Own MR capture", "Ask for the parent only");
    capture.SetOpenCodeProfile("test/model", "Verify source and target before returning own MR metadata", null);
    capture.Blocks[0].UpdateStageTitle(capture.Blocks[0].Stages[0].Id, "Parent URL fixture");
    capture.Blocks[0].AddStage("Own URL fixture", "Ask for this task's own MR");
    var captureTask = project.CreateTask("capture-own", []);
    captureTask.StartProcess(capture);
    var invalidDefinitions = new List<Definition>();
    var invalidTasks = new List<ProjectTask>();
    foreach (var title in new[] { "Invalid own URL fixture", "Invalid own type fixture", "Legacy seven-field fixture" })
    {
        var definition = Definition.Create(title, "Check the result metadata");
        definition.SetOpenCodeProfile("test/model", "Keep stored compatibility", null);
        definition.Blocks[0].UpdateStageTitle(definition.Blocks[0].Stages[0].Id, title);
        var task = project.CreateTask(title, []);
        if (title.StartsWith("Legacy")) task.ApplyProcessUpdate(null, null, gitLabMergeRequestUrl: ownUrl);
        task.StartProcess(definition);
        invalidDefinitions.Add(definition); invalidTasks.Add(task);
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        foreach (var definition in new[] { template, capture }.Concat(invalidDefinitions)) await definitions.AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        foreach (var task in project.Tasks) await runs.SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IGitLabReviewRepository>().ReconcileSnapshotAsync(integrationTasks["cascade-open"].Id,
            new GitLabReviewSnapshot(new(parentUrl, GitLabMergeRequestState.Opened, 0, []), []), 42, DateTimeOffset.UtcNow, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var worker = NewWorker();
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await Until(async () => (await Read(captureTask.Id)).Status == ProcessRunStatus.WaitingForUser);
        (await caller.PostAsJsonAsync(Endpoint(captureTask.Id) + "/user-response", new { response = parentUrl })).EnsureSuccessStatusCode();
        await Until(async () => (await Read(captureTask.Id)).CurrentStageId == capture.Blocks[0].Stages[1].Id &&
            (await Read(captureTask.Id)).Status == ProcessRunStatus.WaitingForUser);
        Check((await Read(captureTask.Id)).GitLabMergeRequestUrl is null, "HTTP parent dialogue silently populated own MR metadata.");
        await VerifyBrowser(captureTask.Id, "capture");
        await Until(async () => (await Read(captureTask.Id)).Status == ProcessRunStatus.Completed);
        var captured = await Read(captureTask.Id);
        Check(captured.GitLabMergeRequestUrl == ownUrl && captured.TaskLog.Any(entry => entry.Kind == "UserComment" && entry.Text == parentUrl),
            "Explicit own MR was not stored or parent dialogue was lost.");

        foreach (var task in invalidTasks.Where(task => !task.Description.StartsWith("Legacy")))
        {
            await Until(async () => (await Read(task.Id)).Status == ProcessRunStatus.Blocked);
            var result = await Read(task.Id);
            var saved = (await caller.GetFromJsonAsync<ProjectTaskDto>($"/api/projects/{project.Id}/tasks/{task.Id}"))!;
            Check(saved.Title is null && result.GitLabMergeRequestUrl is null && result.Artifacts.Count == 0 && result.TaskLog.Count == 0,
                "Invalid own MR metadata partially mutated task/output state.");
        }
        var legacy = invalidTasks.Single(task => task.Description.StartsWith("Legacy"));
        await Until(async () => (await Read(legacy.Id)).Status == ProcessRunStatus.Completed);
        Check((await Read(legacy.Id)).GitLabMergeRequestUrl == ownUrl, "Historical seven-field results became unreadable or cleared own MR.");
        foreach (var scenario in new[] { "ordinary-main", "squash-integrated" })
        {
            await Until(async () => (await Read(integrationTasks[scenario].Id)).Status == ProcessRunStatus.Completed);
            Check((await Read(integrationTasks[scenario].Id)).TaskLog.All(entry => entry.Kind != "UserComment"), "Already integrated work required an unnecessary human action.");
        }
        foreach (var scenario in new[] { "parent-closed", "dependency-cycle", "missing-ref", "access-denied" })
        {
            await Until(async () => (await Read(integrationTasks[scenario].Id)).Status == ProcessRunStatus.WaitingForUser);
            var waiting = await Read(integrationTasks[scenario].Id);
            Check(waiting.CurrentStageId == integration.Id && waiting.CurrentUserPrompt!.Contains("не подтверждена"),
                "An unresolved parent/cycle silently completed or fell back to main.");
        }
        foreach (var scenario in new[] { "parent-rewritten", "parent-advanced", "target-changed" })
        {
            await Until(async () => (await Read(integrationTasks[scenario].Id)).Status == ProcessRunStatus.WaitingForUser &&
                (await Read(integrationTasks[scenario].Id)).CurrentStageId == clarification.Id);
            var reopened = await Read(integrationTasks[scenario].Id);
            Check(reopened.WorkingDirectory == transport.ChildDirectory && reopened.GitLabMergeRequestUrl == ownUrl && reopened.Artifacts.Any(item => item.Name == "Baseline.md"),
                "Reopening discussion lost the existing worktree, dependency evidence or own MR.");
        }
        var cascadeTask = integrationTasks["cascade-open"];
        Check((await caller.GetAsync($"/api/projects/{project.Id}/tasks/{cascadeTask.Id}/gitlab-review")).StatusCode == HttpStatusCode.NoContent,
            "A cached parent review was exposed as the child's own MR review.");
        await Until(async () => (await Read(cascadeTask.Id)).Status == ProcessRunStatus.WaitingForUser);
        var before = await Read(cascadeTask.Id);
        Check(before.CurrentStageId == integration.Id && before.CurrentUserPrompt!.Contains(parentUrl), "Open ancestor did not produce an explicit cascade wait.");
        await worker.StopAsync(CancellationToken.None); worker.Dispose();
        worker = NewWorker(); await worker.StartAsync(CancellationToken.None);
        var resumed = await Read(cascadeTask.Id);
        Check(resumed.Id == before.Id && resumed.PendingInteractionId == before.PendingInteractionId &&
              resumed.StageExecutions.Last().ChatUrl == before.StageExecutions.Last().ChatUrl, "Worker reconstruction lost integration wait identity.");
        await VerifyBrowser(cascadeTask.Id, "integration");
        await Until(async () => (await Read(cascadeTask.Id)).Status == ProcessRunStatus.Completed);
        var finished = await Read(cascadeTask.Id);
        var reports = finished.Artifacts.Where(item => item.Name == "Integration.md").ToArray();
        Check(finished.Id == before.Id && finished.GitLabMergeRequestUrl == ownUrl && reports.Length == 3 &&
              reports.Skip(1).All(item => item.SourceArtifactId.HasValue) && finished.TaskLog.Count(entry => entry.Kind == "UserComment") == 2,
            "Rechecks lost own MR/run identity, did not preserve exact report revisions, or ran twice.");
        Check(transport.ResumedReportsUsedAuthoritativeIds >= 2 && transport.IntegrationDirectories.All(value => value == transport.ChildDirectory),
            "Integration did not receive authoritative report IDs or used the wrong task directory.");
        Console.WriteLine("PASS: actual HTTP/SQLite/worker isolates parent URLs from explicit own MR, validates metadata atomically, retains old JSON, waits/rechecks across restart, preserves worktree/report versions, reopens changed bases and finishes only on integrated outcomes.");
    }
    finally { await worker.StopAsync(CancellationToken.None); worker.Dispose(); }
    await app.StopAsync();
    await VerifySquashChildBoundary(root);

    string Endpoint(Guid id) => $"/api/projects/{project.Id}/tasks/{id}/process-run";
    async Task<ProcessRunDto> Read(Guid id) => (await caller.GetFromJsonAsync<ProcessRunDto>(Endpoint(id)))!;
    OpenCodeProcessRunWorker NewWorker() => new(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    async Task VerifyBrowser(Guid taskId, string phase)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR106CascadeSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), taskId.ToString(), ownUrl, phase }) start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Cascade browser scenario failed: " + phase);
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> predicate)
{
    var clock = Stopwatch.StartNew();
    while (!await predicate()) { if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Cascade fixture transition did not occur."); await Task.Delay(40); }
}
static async Task VerifySquashChildBoundary(string root)
{
    var repo = Directory.CreateDirectory(Path.Combine(root, "git-squash")).FullName;
    await Git("init", "--initial-branch=main");
    await File.WriteAllTextAsync(Path.Combine(repo, "base.txt"), "base\n");
    await Git("add", "."); await Git("commit", "-m", "base");
    await Git("switch", "-c", "feature/parent");
    await File.WriteAllTextAsync(Path.Combine(repo, "parent.txt"), "parent change\n");
    await Git("add", "."); await Git("commit", "-m", "parent");
    var oldParent = (await Git("rev-parse", "HEAD")).Trim();
    await Git("switch", "-c", "feature/child");
    await File.WriteAllTextAsync(Path.Combine(repo, "child.txt"), "own child change\n");
    await Git("add", "."); await Git("commit", "-m", "child");
    var oldChild = (await Git("rev-parse", "HEAD")).Trim();
    await Git("switch", "main"); await Git("merge", "--squash", "feature/parent"); await Git("commit", "-m", "squashed parent");
    await Git("merge-base", "--is-ancestor", oldParent, "main", expectedExit: 1);
    Check((await File.ReadAllTextAsync(Path.Combine(repo, "parent.txt"))).Replace("\r\n", "\n") == "parent change\n", "Squash did not integrate parent effects.");
    var integrated = (await Git("rev-parse", "main")).Trim();
    await Git("switch", "feature/child"); await Git("rebase", "--onto", integrated, oldParent);
    Check((await Git("diff", "--name-only", "main..HEAD")).Trim() == "child.txt" &&
          (await Git("rev-list", "--count", "main..HEAD")).Trim() == "1" &&
          (await Git("rev-parse", "feature/parent")).Trim() == oldParent,
        "Child-only --onto duplicated parent changes or changed the parent ref.");
    var rangeDiff = await Git("range-diff", $"{oldParent}..{oldChild}", "main..HEAD");
    Check(rangeDiff.Contains(" = ") && (await File.ReadAllTextAsync(Path.Combine(repo, "child.txt"))).Replace("\r\n", "\n") == "own child change\n", "The child's actual patch/content changed during --onto.");
    await Git("rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}", expectedExit: 128);
    Console.WriteLine("PASS: real temporary Git squash integrated parent effects despite non-ancestry of its old SHA; proven child-only --onto retained one own patch and left parent ref/upstream unchanged.");

    async Task<string> Git(string first, string? second = null, string? third = null, string? fourth = null, string? fifth = null, int expectedExit = 0)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var item in new[] { "-c", "core.longpaths=true", "-c", "branch.autoSetupMerge=false", "-c", "commit.gpgsign=false", "-c", "color.ui=false", "-c", "user.name=Cascade fixture", "-c", "user.email=cascade@example.invalid", first, second, third, fourth, fifth })
            if (item is not null) start.ArgumentList.Add(item);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Check(process.ExitCode == expectedExit, $"Temporary git {first} failed: {await error}");
        return await output;
    }
}

sealed class CascadeTransport(string root, string ownUrl, string parentUrl) : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> contexts = new();
    private readonly ConcurrentDictionary<string, string> comments = new();
    private readonly ConcurrentDictionary<string, int> promptCounts = new();
    public ConcurrentDictionary<string, string> Modes { get; } = new();
    public List<string> IntegrationDirectories { get; } = [];
    public int ResumedReportsUsedAuthoritativeIds;
    public string ChildDirectory { get; } = Directory.CreateDirectory(Path.Combine(root, "child-worktree")).FullName;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
        var directory = query.TryGetValue("directory", out var requested) ? requested.ToString() : root;
        if (path == "/project") return Json(new[] { new { id = "fixture", worktree = root, sandboxes = new[] { ChildDirectory } } });
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var id = "ses_" + Guid.NewGuid().ToString("N"); messages[id] = [];
            return Json(new { id, directory });
        }
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) { lock (messages[session]) return Json(messages[session].ToArray()); }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
            lock (messages[session]) messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (text.StartsWith("TodoGraph Stage execution context")) contexts[session] = text;
            if (text.StartsWith("User comment:")) comments[session] = text;
            if (path.EndsWith("/prompt_async"))
            {
                var context = contexts[session];
                var title = Regex.Match(context, @"Stage: (.+) \([0-9a-f-]+\); execution").Groups[1].Value;
                var scenario = context.Split('\n').Single(line => line.StartsWith("Current refined task description: "))["Current refined task description: ".Length..];
                var count = promptCounts.AddOrUpdate(session, 1, (_, value) => value + 1);
                var result = Result(title, scenario, text, comments.GetValueOrDefault(session) ?? "", count);
                var resultText = title == "Legacy seven-field fixture"
                    ? "{\"title\":null,\"description\":null,\"userPrompt\":null,\"conclusion\":\"Historical cached result\",\"repeatReason\":null,\"taskNumber\":null,\"parentBranch\":null}"
                    : title == "Invalid own type fixture"
                    ? "{\"title\":null,\"description\":null,\"userPrompt\":null,\"conclusion\":\"Bad metadata type\",\"repeatReason\":null,\"taskNumber\":null,\"parentBranch\":null,\"gitLabMergeRequestUrl\":{}}"
                    : JsonSerializer.Serialize(result, Options);
                if (title == "Ожидание интеграции каскада") IntegrationDirectories.Add(directory);
                lock (messages[session]) messages[session].Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = resultText } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected cascade fixture call: {request.Method} {path}");
    }
    private ProcessStageResult Result(string title, string scenario, string prompt, string comment, int count)
    {
        var result = new ProcessStageResult(null, null, null, "Controlled cascade evidence", null);
        if (title == "Parent URL fixture") return count == 1
            ? result with { UserPrompt = "Send the parent MR URL, not your own MR" }
            : result with { ParentBranch = "feature/parent", Artifacts = [new("Baseline.md", $"# Parent dependency\n\n{parentUrl}; source feature/parent -> main; own MR not set.")] };
        if (title == "Own URL fixture")
        {
            if (count == 1) return result with { UserPrompt = "Send this task's own verified MR URL" };
            if (!comment.Contains(ownUrl)) throw new InvalidOperationException("The controlled own URL was not delivered to the MR Stage.");
            return result with { GitLabMergeRequestUrl = ownUrl };
        }
        if (title == "Invalid own URL fixture") return result with { Title = "Must not save", GitLabMergeRequestUrl = "https://gitlab.example/project" };
        if (title != "Ожидание интеграции каскада")
            return result with { UserPrompt = "Подтвердите новую базу после изменения родителя", Decision = new(false, "Reopened discussion needs human clarification", null) };
        var mode = Modes.GetValueOrDefault(scenario) ?? scenario;
        if (mode is "parent-rewritten" or "parent-advanced" or "target-changed") return result with { Decision = new(false, "Changed parent history/target invalidates the prior baseline even when root main did not move", "rediscover") };
        Guid? previous = null;
        const string marker = "Authoritative latest Markdown versions (use these IDs for replacesArtifactId): ";
        if (prompt.Contains(marker))
        {
            using var current = JsonDocument.Parse(prompt[(prompt.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length)..]);
            foreach (var artifact in current.RootElement.EnumerateArray())
                if (artifact.GetProperty("name").GetString() == "Integration.md") previous = artifact.GetProperty("artifactId").GetGuid();
            if (previous.HasValue) ResumedReportsUsedAuthoritativeIds++;
        }
        result = result with { Artifacts = [new("Integration.md", $"# Integration evidence\n\nOwn MR {ownUrl}; parent {parentUrl}.\nObserved case: {mode}.\nRoot main and recorded source/target/SHA/effects assessed.", previous)] };
        if (mode is "ordinary-main" or "squash-integrated" or "integrated-squash")
            return result with { Decision = new(true, "Own changes verified in main, including squash effects rather than old-tip ancestry", "finish") };
        return result with
        {
            UserPrompt = mode is "parent-closed" or "dependency-cycle" or "missing-ref" or "access-denied"
                ? $"Интеграция не подтверждена: {mode}. Уточните базу/зависимости; не выбираем main автоматически. {parentUrl}"
                : $"Собственный MR {ownUrl} влит в родительскую ветку, но родитель {parentUrl} ещё открыт. Дождитесь интеграции и нажмите перепроверку.",
            Decision = new(false, "An open/invalid dependency is not root integration", null),
        };
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}
