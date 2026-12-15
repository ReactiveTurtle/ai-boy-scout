using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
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

var root = Path.Combine(args[0], $"process-switch-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
var oldDirectory = Directory.CreateDirectory(Path.Combine(root, "old-working-directory")).FullName;
await File.WriteAllTextAsync(Path.Combine(oldDirectory, "work-result.txt"), "Preserve existing work files");
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new SwitchTransport();
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessEndpoints();
    app.MapProcessRunEndpoints();
    app.MapProjectEndpoints();
    app.MapGet("/api/inbox", () => Array.Empty<object>());
    app.MapFallbackToFile("index.html");

    var originalDefinition = Definition.Create("Original process", "Old first instructions");
    originalDefinition.SetOpenCodeProfile("test/old-model", "Original base prompt", null);
    originalDefinition.Blocks[0].AddStage("Original review", "Old review instructions");
    var target = Definition.Create("Selected target process", "Target first instructions");
    target.SetOpenCodeProfile("test/new-model", "Target base prompt", "high");
    target.Blocks[0].UpdateStageTitle(target.Blocks[0].Stages[0].Id, "Target first Stage");
    target.Blocks[0].AddStage("Target second Stage", "Target second instructions");
    var unconfigured = Definition.Create("Unconfigured process", "Cannot run without a profile");
    var activeDefinition = Definition.Create("Active request fixture", "hold-active");
    activeDefinition.SetOpenCodeProfile("test/old-model", "Active request", null);
    var legacyDefinition = Definition.Create("Legacy GitLab wait fixture", "Legacy preparation");
    legacyDefinition.SetOpenCodeProfile("test/old-model", "Legacy review", null);
    legacyDefinition.Blocks[0].AddStage("Legacy review", "Old review", ProcessStageRole.GitLabReviewFix);
    var image = ProjectTaskImage.Create("input.png", "image/png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jD3sAAAAASUVORK5CYII="));
    var project = Project.Create("Switch smoke", root);
    var task = project.CreateTask("Original immutable requirements", [image]);
    task.SetTaskContext("DEMO-1", "feature/confirmed-parent");
    task.StartProcess(originalDefinition);
    var original = task.CurrentProcessRun!;
    original.SetOpenCodeChat(original.CurrentStageExecutionId!.Value, "ses_old_first", "http://localhost:4096/session/ses_old_first");
    task.CompleteCurrentProcessStage(new ProcessStageResult("Saved task title", "Refined task requirements", null, "Original preparation", null)
    { WorkingDirectory = oldDirectory });
    original.SetOpenCodeChat(original.CurrentStageExecutionId!.Value, "ses_old_review", "http://localhost:4096/session/ses_old_review");
    task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Review the original report", "Original review wait", null)
    { Artifacts = [new ProcessArtifactResult("Original.md", "# Original report\n\nPreserve this work result.")] });
    task.SetWorktree(oldDirectory, "task/old");
    var reportId = original.Artifacts.Single(item => item.Kind == ProcessArtifactKind.Markdown).Id;
    var unstartedTask = project.CreateTask("No process yet", []);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        foreach (var definition in new[] { originalDefinition, target, unconfigured, activeDefinition, legacyDefinition })
            await definitions.AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, original, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<ArtifactReviewHandler>().AddAsync(project.Id, task.Id, original.Id, reportId,
            "Keep the original review note", null, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";

    Check((await Switch(task.Id, original.Id, originalDefinition.Id)).StatusCode == HttpStatusCode.Conflict, "Same-Process switch was accepted.");
    Check((await Switch(task.Id, original.Id, unconfigured.Id)).StatusCode == HttpStatusCode.Conflict, "Unconfigured target was accepted.");
    Check((await Switch(task.Id, original.Id, Guid.NewGuid())).StatusCode == HttpStatusCode.NotFound, "Missing target was accepted.");
    Check((await Switch(task.Id, Guid.NewGuid(), target.Id)).StatusCode == HttpStatusCode.Conflict, "Stale expected run was accepted.");
    Check((await Switch(unstartedTask.Id, Guid.NewGuid(), target.Id)).StatusCode == HttpStatusCode.NotFound, "An unstarted task used replacement instead of initial start.");
    Check((await caller.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/process-run/switch", new { expectedRunId = original.Id, processId = target.Id })).StatusCode == HttpStatusCode.NotFound,
        "A mismatched project was accepted.");
    Check(transport.Aborts.Count == 0 && (await ReadDto()).Id == original.Id && (await ReadDto()).Status == ProcessRunStatus.WaitingForUser,
        "Target validation interrupted the existing run.");

    await using var staleScope = app.Services.CreateAsyncScope();
    var staleProjects = staleScope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var staleProject = (await staleProjects.GetByIdAsync(project.Id, CancellationToken.None))!;
    var staleRuns = staleScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var staleRun = (await staleRuns.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
    staleProject.Tasks.Single(item => item.Id == task.Id).ApplyProcessUpdate("A late old-worker title", null);
    transport.FailAbort = true;
    Check((await Switch(task.Id, original.Id, target.Id)).StatusCode == HttpStatusCode.Conflict, "A failed abort started the target Process.");
    Check((await ReadDto()).Status == ProcessRunStatus.Stopping && (await History(task.Id)).Length == 0,
        "Failed switch lost the old run or created history prematurely.");
    transport.FailAbort = false;
    if (args.Length > 1)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR094ProcessSwitchSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), task.Id.ToString(),
                     original.Id.ToString(), originalDefinition.Id.ToString(), target.Id.ToString(), unconfigured.Id.ToString() })
            start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Browser Process switch failed.");
    }
    else Check((await Switch(task.Id, original.Id, target.Id)).IsSuccessStatusCode, "Retrying switch after abort failure failed.");
    var replacement = await ReadDto();
    Check(replacement.Id != original.Id && replacement.ProcessId == target.Id && replacement.ProcessName == target.Name &&
          replacement.CurrentStageId == target.Blocks[0].Stages[0].Id && replacement.StageExecutions.Count == 1 &&
          replacement.StageExecutions[0].ChatUrl is null && replacement.TaskLog.Count == 0 && replacement.Artifacts.Count == 0 && replacement.WorkingDirectory is null,
        "Switch did not create a clean first-Stage run of the target definition.");
    Check(transport.Aborts.All(item => item.Session == "ses_old_review" && item.Directory == oldDirectory), "Switch aborted another task/chat or used the wrong directory.");
    var history = await History(task.Id);
    Check(history.Length == 1 && history[0].Id == original.Id && history[0].ProcessId == originalDefinition.Id &&
          history[0].StageExecutions.Count == 2 && history[0].Artifacts.Any(item => item.Id == reportId && item.Content.Contains("Original report")),
        "Switch lost old Process identity, chats or artifacts.");
    var comments = (await caller.GetFromJsonAsync<ArtifactCommentDto[]>($"/api/projects/{project.Id}/tasks/{task.Id}/process-runs/{original.Id}/artifact-comments"))!;
    Check(comments.Single().Text == "Keep the original review note" && comments.Single().ArtifactId == reportId, "Old artifact comments were lost.");
    try { await staleRuns.SaveAsync(task.Id, staleRun, CancellationToken.None); throw new Exception("An old worker overwrote the switched run."); }
    catch (ProcessRunStoppedException) { }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var saved = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!.Tasks.Single(item => item.Id == task.Id);
        Check(saved.Title == "Saved task title" && saved.Description == "Refined task requirements" && saved.InitialDescription == "Original immutable requirements" &&
              saved.TaskNumber == "DEMO-1" && saved.ParentBranch == "feature/confirmed-parent" && saved.Images.Single().Id == image.Id &&
              saved.WorktreePath is null && saved.WorktreeBranch is null && Directory.Exists(oldDirectory) &&
              await File.ReadAllTextAsync(Path.Combine(oldDirectory, "work-result.txt")) == "Preserve existing work files",
            "Switch changed task requirements/images/metadata, retained an active old directory assignment, or removed old files.");
    }
    Check((await Switch(task.Id, original.Id, target.Id)).StatusCode == HttpStatusCode.Conflict && (await History(task.Id)).Length == 1,
        "A repeated stale switch created another revision.");

    using (var worker = NewWorker())
    {
        await worker.StartAsync(CancellationToken.None);
        try { await Until(async () => (await ReadDto()).Status == ProcessRunStatus.WaitingForUser); }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
    var executed = await ReadDto();
    Check(executed.ProcessId == target.Id && executed.StageExecutions.Count == 1 && executed.StageExecutions[0].ChatUrl!.Contains("ses_new_") &&
          transport.Prompts.Any(item => item.GetProperty("model").GetProperty("modelID").GetString() == "new-model" &&
              item.GetProperty("system").GetString()!.Contains("Target base prompt") && item.GetProperty("variant").GetString() == "high") &&
          transport.CreatedDirectories.All(directory => directory == root),
        "The new worker remained cancelled, reused an old chat/directory or executed the old profile.");
    var concurrent = await Task.WhenAll(Switch(task.Id, replacement.Id, originalDefinition.Id), Switch(task.Id, replacement.Id, originalDefinition.Id));
    Check(concurrent.Count(item => item.IsSuccessStatusCode) == 1 && concurrent.Count(item => item.StatusCode == HttpStatusCode.Conflict) == 1 &&
          (await History(task.Id)).Length == 2, "Concurrent switches created duplicate replacements.");

    foreach (var status in new[] { ProcessRunStatus.Completed, ProcessRunStatus.Stopped, ProcessRunStatus.Blocked, ProcessRunStatus.WaitingForGitLabReview })
    {
        var terminalTask = await Seed(status == ProcessRunStatus.WaitingForGitLabReview ? legacyDefinition : originalDefinition, status);
        var terminal = await ReadDto(terminalTask);
        var abortCount = transport.Aborts.Count;
        Check((await Switch(terminalTask, terminal.Id, target.Id)).IsSuccessStatusCode && (await ReadDto(terminalTask)).ProcessId == target.Id &&
              (await History(terminalTask)).Single().Id == terminal.Id && transport.Aborts.Count == abortCount,
            $"Switch from {status} failed or attempted to abort an unrelated chat.");
    }

    // Cancel a real in-flight OpenCode HTTP operation, then verify the selected Process can run afterward.
    var activeTask = await Seed(activeDefinition, ProcessRunStatus.Running);
    using (var worker = NewWorker())
    {
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await transport.ActiveStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var activeRun = await ReadDto(activeTask);
            Check((await Switch(activeTask, activeRun.Id, target.Id)).IsSuccessStatusCode, "An active model request could not switch Process.");
            await transport.ActiveCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Until(async () => (await ReadDto(activeTask)).Status == ProcessRunStatus.WaitingForUser && (await ReadDto(activeTask)).ProcessId == target.Id);
            Check((await History(activeTask)).Single().Id == activeRun.Id, "Active-switch history was not preserved.");
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
    await app.StopAsync();
    Console.WriteLine("PASS: HTTP/SQLite/browser switches to another Process at its first Stage; validates before abort, handles abort failure/retry, preserves task/images/chats/Markdown/comments/history, rejects stale/late/concurrent writes, runs the selected profile, supports terminal runs and cancels active model work.");

    Task<HttpResponseMessage> Switch(Guid id, Guid expected, Guid processId) => caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{id}/process-run/switch", new { expectedRunId = expected, processId });
    async Task<ProcessRunDto> ReadDto(Guid? id = null) => (await caller.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{project.Id}/tasks/{id ?? task.Id}/process-run"))!;
    async Task<ProcessRunDto[]> History(Guid id) => (await caller.GetFromJsonAsync<ProcessRunDto[]>($"/api/projects/{project.Id}/tasks/{id}/process-run/history"))!;
    OpenCodeProcessRunWorker NewWorker() => new(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    async Task<Guid> Seed(Definition definition, ProcessRunStatus status)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var saved = (await repository.GetByIdAsync(project.Id, CancellationToken.None))!;
        var added = saved.CreateTask("Another task", []);
        added.StartProcess(definition);
        var run = added.CurrentProcessRun!;
        if (status == ProcessRunStatus.Completed)
            foreach (var stage in definition.Blocks.SelectMany(block => block.Stages))
                added.CompleteCurrentProcessStage(new ProcessStageResult(null, null, null, "Completed", null));
        if (status == ProcessRunStatus.Stopped) { run.RequestStop(); run.RecordStopResult(null); }
        if (status == ProcessRunStatus.Blocked) run.BlockCurrentStage("Synthetic blocked fixture");
        if (status == ProcessRunStatus.WaitingForGitLabReview)
        {
            var reviewStage = definition.Blocks[0].Stages.Single(item => item.Role == ProcessStageRole.GitLabReviewFix);
            run = ProcessRun.Rehydrate(run.Id, run.Snapshot, status, definition.Blocks[0].Id, reviewStage.Id,
                null, null, null, run.BackwardLinkRepeatCounts, run.TaskLog, run.StageExecutions, null);
            added.RestoreProcessRun(run);
        }
        await repository.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(added.Id, run, CancellationToken.None);
        return added.Id;
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!await condition()) await Task.Delay(35, timeout.Token);
}

sealed class SwitchTransport : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    public List<(string Session, string Directory)> Aborts { get; } = [];
    public List<string> CreatedDirectories { get; } = [];
    public List<JsonElement> Prompts { get; } = [];
    public bool FailAbort { get; set; }
    public TaskCompletionSource ActiveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ActiveCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var directory = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query)["directory"].ToString();
        if (request.Method == HttpMethod.Get && path == "/session") return Json(Array.Empty<object>());
        if (request.Method == HttpMethod.Post && path == "/session")
        {
            var id = "ses_new_" + Guid.NewGuid().ToString("N");
            messages[id] = [];
            CreatedDirectories.Add(directory);
            return Json(new { id, directory });
        }
        var session = path.Split('/')[2];
        if (path.EndsWith("/abort")) { Aborts.Add((session, directory)); return Json(!FailAbort); }
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Json(messages[session]);
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (path.EndsWith("/prompt_async"))
            {
                Prompts.Add(payload);
                if (payload.GetProperty("parts")[0].GetProperty("text").GetString() == "hold-active")
                {
                    ActiveStarted.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                    catch (OperationCanceledException) { ActiveCancelled.TrySetResult(); throw; }
                }
                var result = new { title = (string?)null, description = (string?)null, userPrompt = "Question from the selected Process", conclusion = "Selected Stage executed",
                    repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null };
                messages[session].Add(new { info = new { id = "answer", role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {request.RequestUri}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
