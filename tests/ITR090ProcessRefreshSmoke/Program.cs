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
using TodoGraph.Api.Projects;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

var root = Path.Combine(args[0], $"process-refresh-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<IGitWorktreeManager, GitWorktreeManager>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new StageTransport();
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessRunEndpoints();
    app.MapProcessEndpoints();
    app.MapProjectEndpoints();
    app.MapGet("/api/inbox", () => Array.Empty<object>());
    app.MapFallbackToFile("index.html");

    var project = Project.Create("Refresh smoke", root);
    var task = project.CreateTask("Original task requirements", []);
    var process = TodoGraph.Domain.Processes.Process.Create("Old process", "Old first Stage");
    process.SetOpenCodeProfile("openai/old-model", "Old base prompt", null);
    var block = process.Blocks[0];
    block.UpdateStageTitle(block.Stages[0].Id, "First Stage");
    block.AddStage("Second Stage", "Old second Stage");
    task.StartProcess(process);
    var original = task.CurrentProcessRun!;
    original.SetOpenCodeChat(original.CurrentStageExecutionId!.Value, "ses_old_first", "http://localhost:4096/session/ses_old_first");
    task.CompleteCurrentProcessStage(new ProcessStageResult("First title", null, null, "Old first conclusion", null));
    original.SetOpenCodeChat(original.CurrentStageExecutionId!.Value, "ses_old_second", "http://localhost:4096/session/ses_old_second");
    task.CompleteCurrentProcessStage(new ProcessStageResult("Saved task title", null, "Old question", "Old second conclusion", null));
    original.AddGitLabReviewCommentArtifact("discussion", "note", 42, "Saved review comment", DateTimeOffset.UtcNow);
    task.SetWorktree(Path.Combine(root, "old-worktree"), "task/old");
    transport.LegacyDirectory = root;
    transport.LegacyTitle = OpenCodeSessionClient.BuildStageSessionTitle(null, "Saved task title", "First Stage", 1);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        // Exercise a real upgrade of a database containing a pre-revision ProcessRun.
        await db.GetService<IMigrator>().MigrateAsync("20261106085321_AddTaskContextAndStageTitles");
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, original, CancellationToken.None);
        await db.Database.MigrateAsync();
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    Check(!(await ReadDto()).HasProcessChanges, "Identical definitions were marked outdated after SQLite reconstruction.");
    Check((await Refresh(original.Id)).StatusCode == HttpStatusCode.Conflict && transport.Aborts.Count == 0,
        "Unchanged refresh stopped or replaced the current run.");
    Check((await caller.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/process-run/refresh", new { expectedRunId = original.Id })).StatusCode == HttpStatusCode.NotFound,
        "A mismatched project was accepted.");

    await EditProcess(saved =>
    {
        var before = saved.CaptureSnapshot();
        saved.Rename("Updated process");
        Check(!before.HasSameDefinition(saved.CaptureSnapshot()), "Rename was ignored.");
        before = saved.CaptureSnapshot();
        saved.SetOpenCodeProfile("openai/new-model", "New base prompt", "high");
        Check(!before.HasSameDefinition(saved.CaptureSnapshot()), "Effective profile change was ignored.");
        before = saved.CaptureSnapshot();
        saved.Blocks[0].UpdateStageInstructions(saved.Blocks[0].Stages[0].Id, "New first Stage");
        Check(!before.HasSameDefinition(saved.CaptureSnapshot()), "Instructions change was ignored.");
        before = saved.CaptureSnapshot();
        saved.Blocks[0].AddStage("Third Stage", "New third Stage");
        Check(!before.HasSameDefinition(saved.CaptureSnapshot()), "Added Stage was ignored.");
    });
    Check((await ReadDto()).HasProcessChanges, "Changed definition was not detected through HTTP.");

    await using var staleScope = app.Services.CreateAsyncScope();
    var staleProject = (await staleScope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!;
    var staleRepository = staleScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var staleRun = (await staleRepository.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
    staleProject.Tasks.Single().ApplyProcessUpdate("Stale worker title", null);

    transport.FailAbort = true;
    Check((await Refresh(original.Id)).StatusCode == HttpStatusCode.Conflict, "An unconfirmed abort started a new run.");
    Check((await ReadDto()).Id == original.Id && (await ReadDto()).Status == ProcessRunStatus.Stopping && (await History()).Length == 0,
        "An abort failure lost the original run or history.");
    transport.FailAbort = false;
    if (args.Length > 1)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ITR090ProcessRefreshSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), task.Id.ToString(), original.Id.ToString() })
            start.ArgumentList.Add(argument);
        using var browser = System.Diagnostics.Process.Start(start)!;
        await browser.WaitForExitAsync();
        Check(browser.ExitCode == 0, "Browser update scenario failed.");
    }
    else Check((await Refresh(original.Id)).IsSuccessStatusCode, "Refreshing the stopped run failed.");

    var replacement = await ReadDto();
    Check(replacement.Id != original.Id && !replacement.HasProcessChanges && replacement.Status == ProcessRunStatus.Running &&
          replacement.CurrentStageId == block.Stages[0].Id && replacement.StageExecutions.Count == 1 && replacement.TaskLog.Count == 0 && replacement.Stages.Count == 3,
        "Refresh did not start the new definition at its first Stage with a fresh execution/log.");
    Check(transport.Aborts.Contains("ses_old_second"), "The old Stage session was not aborted.");
    var history = await History();
    Check(history.Length == 1 && history[0].Id == original.Id && history[0].Status == ProcessRunStatus.Superseded &&
          history[0].ProcessName == "Old process" && history[0].StageExecutions.Count == 2 &&
          history[0].StageExecutions[0].ChatUrl!.Contains("ses_old_first") && history[0].StageExecutions[1].ChatUrl!.Contains("ses_old_second") &&
          history[0].TaskLog.Any(entry => entry.Text == "Old first conclusion") && history[0].Artifacts.Single().Content == "Saved review comment",
        "History lost the original definition, executions, chats, logs or artifacts.");
    try { await staleRepository.SaveAsync(task.Id, staleRun, CancellationToken.None); throw new Exception("A stale worker wrote over the replacement."); }
    catch (ProcessRunStoppedException) { }
    Check((await ReadDto()).Title == "Saved task title", "The stale worker changed task metadata.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var savedTask = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!.Tasks.Single();
        Check(savedTask.WorktreePath is null && savedTask.WorktreeBranch is null && savedTask.InitialDescription == task.InitialDescription,
            "Refresh retained an active old worktree assignment or lost requirements.");
        Check((await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().ListCurrentStageSessionTaskLinksAsync(CancellationToken.None)).Count == 0,
            "Superseded chats still appear in the active Inbox mapping.");
    }
    Check((await Refresh(original.Id)).StatusCode == HttpStatusCode.Conflict && (await History()).Length == 1,
        "A repeated/stale update created a second revision.");

    using (var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(),
        app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>()))
    {
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while ((await ReadDto()).Status == ProcessRunStatus.Running) await Task.Delay(50, timeout.Token);
            Check((await ReadDto()).Status == ProcessRunStatus.WaitingForUser && (await ReadDto()).StageExecutions.Single().ChatUrl!.Contains("ses_new") &&
                  transport.Prompt!.Value.GetProperty("system").GetString()!.Contains("New base prompt") &&
                  transport.Prompt.Value.GetProperty("model").GetProperty("modelID").GetString() == "new-model",
                "The replacement worker stayed cancelled or did not use the latest profile.");
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    await EditProcess(saved => saved.Rename("Next revision"));
    var duplicateUpdates = await Task.WhenAll(Refresh(replacement.Id), Refresh(replacement.Id));
    Check(duplicateUpdates.Count(response => response.IsSuccessStatusCode) == 1 && duplicateUpdates.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 1 &&
          (await History()).Length == 2, "Concurrent updates created duplicate current runs or lost history.");
    // A completed run can be refreshed without trying to stop a finished Stage.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repo = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await repo.GetByIdAsync(project.Id, CancellationToken.None))!;
        var completedTask = savedProject.CreateTask("Completed task", []);
        completedTask.StartProcess(process);
        completedTask.CompleteCurrentProcessStage(new ProcessStageResult("First done", null, null, "First done", null));
        completedTask.CompleteCurrentProcessStage(new ProcessStageResult("Second done", null, null, "Second done", null));
        await repo.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(completedTask.Id, completedTask.CurrentProcessRun!, CancellationToken.None);
        var completeResponse = await caller.PostAsJsonAsync($"/api/projects/{project.Id}/tasks/{completedTask.Id}/process-run/refresh", new { expectedRunId = completedTask.CurrentProcessRun!.Id });
        Check(completeResponse.IsSuccessStatusCode, "A completed run could not be refreshed.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: existing DB migration, HTTP mismatch detection, abort failure/retry, fresh first Stage, preserved history/chats/artifacts, stale writer rejection, worker restart/latest profile, concurrent updates and completed-run refresh.");

    async Task<ProcessRunDto> ReadDto() => (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint))!;
    async Task<ProcessRunDto[]> History() => (await caller.GetFromJsonAsync<ProcessRunDto[]>($"{endpoint}/history"))!;
    Task<HttpResponseMessage> Refresh(Guid expectedRunId) => caller.PostAsJsonAsync($"{endpoint}/refresh", new { expectedRunId });
    async Task EditProcess(Action<TodoGraph.Domain.Processes.Process> edit)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        edit((await repo.GetByIdAsync(process.Id, CancellationToken.None))!);
        await repo.SaveChangesAsync(CancellationToken.None);
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class StageTransport : HttpMessageHandler
{
    private readonly List<object> messages = [];
    public List<string> Aborts { get; } = [];
    public bool FailAbort { get; set; }
    public string LegacyTitle { get; set; } = "";
    public string LegacyDirectory { get; set; } = "";
    public JsonElement? Prompt { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/abort"))
        {
            Aborts.Add(path.Split('/')[2]);
            return Json(!FailAbort);
        }
        if (request.Method == HttpMethod.Get && path == "/session")
            return Json(new[] { new { id = "ses_old_first", title = LegacyTitle, directory = LegacyDirectory } });
        if (request.Method == HttpMethod.Post && path == "/session")
        {
            var directory = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query)["directory"].ToString();
            return Json(new { id = "ses_new", title = "Fresh Stage", directory });
        }
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Json(messages);
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            messages.Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (path.EndsWith("/prompt_async"))
            {
                Prompt = payload;
                var result = new { title = (string?)null, description = (string?)null, userPrompt = "Fresh question", conclusion = "Fresh conclusion", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null };
                messages.Add(new { info = new { id = "answer", role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {request.RequestUri}");
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
