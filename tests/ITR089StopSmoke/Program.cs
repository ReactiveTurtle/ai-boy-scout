using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.GitLab;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;

var root = Path.Combine(args[0], $"stop-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
var database = Path.Combine(root, "smoke.db");
try
{
    if (args.Contains("--real-abort", StringComparer.Ordinal))
    {
        using var realHttp = new HttpClient();
        var realClient = new OpenCodeSessionClient(realHttp, Options.Create(new OpenCodeServerOptions()));
        var taskId = Guid.NewGuid();
        var chat = await realClient.CreateStageExecutionSessionAsync(root, OpenCodeSessionClient.ReviewSessionTitlePrefix(taskId) + "isolated abort smoke", "openai/gpt-6-sol", CancellationToken.None);
        try
        {
            await realClient.AbortSessionAsync(chat.SessionId, root, CancellationToken.None);
            await realClient.AbortReviewSessionsAsync(taskId, root, CancellationToken.None);
            Console.WriteLine("PASS: the real local OpenCode server accepted the adapter's directory-scoped abort for an isolated session; no prompt or user task was run.");
        }
        finally
        {
            using var deleted = await realHttp.DeleteAsync($"session/{chat.SessionId}?directory={Uri.EscapeDataString(root)}");
            deleted.EnsureSuccessStatusCode();
        }
        return;
    }
    var transport = new StopTransport(root);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database);
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    builder.Services.AddSingleton<IGitWorktreeManager, GitWorktreeManager>();
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Stop smoke", "Clarify this task");
    process.SetOpenCodeProfile("openai/gpt-6-sol", "Base", null);
    process.Blocks[0].AddStage("Must not run", "Do not run this Stage after stop");
    var reviewProcess = TodoGraph.Domain.Processes.Process.Create("Review stop smoke", "Review");
    reviewProcess.SetOpenCodeProfile("openai/gpt-6-sol", "Base", null);
    reviewProcess.Blocks[0].AddStage("Review", "Review", ProcessStageRole.GitLabReviewFix);
    var project = Project.Create("Stop smoke", root);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        Check(!db.Database.HasPendingModelChanges(), "Concurrency-only metadata has pending migration changes.");
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        await definitions.AddAsync(process, CancellationToken.None);
        await definitions.AddAsync(reviewProcess, CancellationToken.None);
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var registry = app.Services.GetRequiredService<ProcessRunCancellation>();

    // An actual blocked worker request must be cancelled, aborted, and never advance.
    var active = await Seed(ProcessRunStatus.Running, true);
    var originalExecution = (await Load(active)).CurrentStageExecutionId;
    var session = (await Load(active)).CurrentStageExecution!.OpenCodeChat!.SessionId;
    using (var worker = NewWorker())
    {
        await worker.StartAsync(CancellationToken.None);
        await Until(() => Task.FromResult(transport.Prompted.ContainsKey(session)));
        var result = await Stop(active);
        Check(result.Status == ProcessRunStatus.Stopped && result.CurrentStageExecutionId == originalExecution &&
              result.StageExecutions.Count == 1 && transport.Aborted.ContainsKey(session), "Active Stage did not stop on its original execution/session.");
        await Task.Delay(700);
        Check(transport.Prompted.Count == 1 && (await Load(active)).Status == ProcessRunStatus.Stopped,
            "A stopped Stage resumed or advanced to its next Stage.");
        await worker.StopAsync(CancellationToken.None);
    }
    Check(!transport.Aborted.ContainsKey("ses_unrelated"), "Stop touched another task's session.");

    // All existing inactive waits can be terminated without an answer/retry.
    foreach (var status in new[] { ProcessRunStatus.WaitingForUser, ProcessRunStatus.Blocked, ProcessRunStatus.WaitingForGitLabReview })
    {
        var id = await Seed(status, true);
        var before = await Load(id);
        var stopped = await Stop(id);
        Check(stopped.Status == ProcessRunStatus.Stopped && stopped.CurrentUserPrompt is null && stopped.PendingUserResponse is null &&
              stopped.StageExecutions.Count == before.StageExecutions.Count && !stopped.TaskLog.Any(entry => entry.Kind == "UserComment" && entry.Text != "https://gitlab.example/group/project/-/merge_requests/1"),
            $"Stopping {status} manufactured an answer or a retry.");
        var again = await Stop(id);
        Check(again.TaskLog.Count == stopped.TaskLog.Count, "Duplicate stop duplicated history.");
        await using var scope = app.Services.CreateAsyncScope();
        Check(!(await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().ListCurrentStageSessionTaskLinksAsync(CancellationToken.None))
            .Any(link => link.ProjectTaskId == id), "Stopped task still exposes actionable Inbox requests.");
        Check((await caller.PostAsJsonAsync(Endpoint(id) + "/user-response", new { response = "Must not be accepted" })).StatusCode == HttpStatusCode.Conflict,
            "Stopped task accepted an answer.");
        Check((await caller.PostAsJsonAsync(Endpoint(id) + "/retry", new { })).StatusCode == HttpStatusCode.Conflict,
            "Stopped task accepted a retry.");
    }

    // Failed external interruption remains durable Stopping, then can finish after reconstruction.
    var failed = await Seed(ProcessRunStatus.WaitingForUser, true);
    transport.FailAbort = true;
    var stopping = await Stop(failed);
    Check(stopping.Status == ProcessRunStatus.Stopping && stopping.Error is not null && (await Load(failed)).Status == ProcessRunStatus.Stopping,
        "A failed abort was reported as Stopped or lost its stop intent.");
    transport.FailAbort = false;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var reconstructed = new ProcessRunStopper(scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(), new ProcessRunCancellation(), openCode,
            app.Services.GetRequiredService<OpenCodeInboxState>(), app.Services.GetRequiredService<ILogger<ProcessRunStopper>>());
        Check((await reconstructed.StopAsync(project.Id, failed, CancellationToken.None))!.Status == ProcessRunStatus.Stopped,
            "Persisted Stage stop could not finish after host-state reconstruction.");
    }

    // Stale results must not overwrite task metadata or the stop state.
    var late = await Seed(ProcessRunStatus.Running, false);
    await using (var staleScope = app.Services.CreateAsyncScope())
    {
        var staleRepo = staleScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var stale = (await staleRepo.GetForProjectTaskAsync(late, CancellationToken.None))!;
        var staleProject = (await staleScope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!;
        var staleTask = staleProject.Tasks.Single(task => task.Id == late);
        staleTask.RestoreProcessRun(stale);
        await Stop(late);
        staleTask.CompleteCurrentProcessStage(new ProcessStageResult("Late title", "Late replacement", null, "Late completion", null));
        await ExpectStopped(() => staleRepo.SaveAsync(late, stale, CancellationToken.None));
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var savedProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!;
        Check(savedProject.Tasks.Single(task => task.Id == late).Description != "Late replacement" && (await Load(late)).StageExecutions.Count == 1,
            "A late worker result changed the stopped task.");
    }

    // Pause a log/execution-only save AFTER reading its Run row; the SQL concurrency check must roll it back.
    var racing = await Seed(ProcessRunStatus.Running, false);
    var pause = new PauseSave();
    var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite($"Data Source={database}").AddInterceptors(pause).Options;
    await using (var db = new TodoGraphDbContext(options))
    {
        var repo = new EfProcessRunRepository(db);
        var stale = (await repo.GetForProjectTaskAsync(racing, CancellationToken.None))!;
        stale.SetOpenCodeChat(stale.CurrentStageExecutionId!.Value, "ses_late", "http://127.0.0.1/session/ses_late");
        var save = repo.SaveAsync(racing, stale, CancellationToken.None);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Stop(racing);
        pause.Release.TrySetResult();
        await ExpectStopped(() => save);
    }
    Check((await Load(racing)).Status == ProcessRunStatus.Stopped && (await Load(racing)).CurrentStageExecution!.OpenCodeChat is null,
        "An execution-only stale save survived the stop race.");

    // In-flight review synchronization has a different transient session, which must also be aborted.
    var reviewing = await Seed(ProcessRunStatus.WaitingForGitLabReview, true);
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<IGitLabUserSettingsRepository>().SetUserIdAsync(1, CancellationToken.None);
    using (var reviewWorker = new GitLabReviewSnapshotWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode, registry,
        app.Services.GetRequiredService<ILogger<GitLabReviewSnapshotWorker>>()))
    {
        await reviewWorker.StartAsync(CancellationToken.None);
        await transport.SnapshotStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        transport.FailAbort = true;
        Check((await Stop(reviewing)).Status == ProcessRunStatus.Stopping, "Failed review abort was falsely reported as stopped.");
        transport.FailAbort = false;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var restartedStopper = new ProcessRunStopper(scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(), new ProcessRunCancellation(), openCode,
                app.Services.GetRequiredService<OpenCodeInboxState>(), app.Services.GetRequiredService<ILogger<ProcessRunStopper>>());
            Check((await restartedStopper.StopAsync(project.Id, reviewing, CancellationToken.None))!.Status == ProcessRunStatus.Stopped,
                "Review session ownership could not be recovered from the server after reconstruction.");
        }
        Check(transport.Aborted.ContainsKey("ses_snapshot"), "Stop did not abort the in-flight review snapshot session.");
        Check(!transport.Aborted.ContainsKey("ses_wrong_task") && !transport.Aborted.ContainsKey("ses_wrong_directory"),
            "Review session discovery aborted an unrelated session.");
        Check((await Load(reviewing)).Status == ProcessRunStatus.Stopped, "Review synchronization resurrected the stopped run.");
        await reviewWorker.StopAsync(CancellationToken.None);
    }

    var finished = await Seed(ProcessRunStatus.Completed, false);
    Check((await caller.PostAsJsonAsync(Endpoint(finished) + "/stop", new { })).StatusCode == HttpStatusCode.Conflict,
        "A completed run accepted stop.");
    Check((await caller.PostAsJsonAsync(Endpoint(Guid.NewGuid()) + "/stop", new { })).StatusCode == HttpStatusCode.NotFound,
        "A nonexistent task accepted stop.");
    using (var restartedWorker = NewWorker())
    {
        var promptCount = transport.Prompted.Count;
        await restartedWorker.StartAsync(CancellationToken.None);
        await Task.Delay(700);
        await restartedWorker.StopAsync(CancellationToken.None);
        Check(transport.Prompted.Count == promptCount, "Worker restart resumed a stopped process.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS: HTTP/SQLite/worker stop aborts only the current task, handles active AI and all waits, cancels review sync, preserves history, survives reconstruction, handles abort failure/retry, rejects late results and racing execution-only saves, and never resumes stopped runs.");

    string Endpoint(Guid id) => $"/api/projects/{project.Id}/tasks/{id}/process-run";
    async Task<ProcessRunDto> Stop(Guid id)
    {
        var response = await caller.PostAsJsonAsync(Endpoint(id) + "/stop", new { });
        Check(response.IsSuccessStatusCode, $"Stop returned {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ProcessRunDto>())!;
    }
    async Task<ProcessRun> Load(Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, CancellationToken.None))!;
    }
    OpenCodeProcessRunWorker NewWorker() => new(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        registry, app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    async Task<Guid> Seed(ProcessRunStatus status, bool chat)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await repo.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = savedProject.CreateTask("Original requirements", []);
        task.StartProcess(status == ProcessRunStatus.WaitingForGitLabReview ? reviewProcess : process);
        var run = task.CurrentProcessRun!;
        var execution = run.CurrentStageExecution!;
        if (chat)
        {
            var sessionId = $"ses_{task.Id:N}";
            run.SetOpenCodeChat(execution.Id, sessionId, $"http://127.0.0.1/session/{sessionId}");
            transport.AddContext(sessionId, execution.Id);
        }
        if (status == ProcessRunStatus.WaitingForUser)
            task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "A real question?", "Waiting", null));
        if (status == ProcessRunStatus.Blocked) run.BlockCurrentStage("Synthetic failure");
        if (status == ProcessRunStatus.WaitingForGitLabReview)
        {
            task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "MR URL?", "Waiting", null));
            task.SubmitProcessUserResponse("https://gitlab.example/group/project/-/merge_requests/1");
            task.CompleteCurrentProcessStage(new ProcessStageResult("Ready for review", null, null, "Ready", null));
            // Import a historical wait explicitly: instruction-only execution no longer enters this host state.
            var reviewStageId = run.CurrentStageId;
            run = ProcessRun.Rehydrate(run.Id, run.Snapshot, ProcessRunStatus.WaitingForGitLabReview,
                run.CurrentBlockId, reviewStageId, null, null, null, run.BackwardLinkRepeatCounts, run.TaskLog,
                run.StageExecutions.Where(item => item.StageId != reviewStageId).ToArray(), null);
            task.RestoreProcessRun(run);
        }
        if (status == ProcessRunStatus.Completed)
        {
            task.CompleteCurrentProcessStage(new ProcessStageResult("Done", null, null, "Done", null));
            task.CompleteCurrentProcessStage(new ProcessStageResult("Done", null, null, "Done", null));
        }
        await repo.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
        return task.Id;
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task ExpectStopped(Func<Task> action)
{
    try { await action(); }
    catch (ProcessRunStoppedException) { return; }
    throw new InvalidOperationException("A stale save was accepted after stop.");
}
static async Task Until(Func<Task<bool>> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (!await condition()) await Task.Delay(25, timeout.Token);
}

sealed class PauseSave : SaveChangesInterceptor
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
        return result;
    }
}

sealed class StopTransport(string directory) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private string? reviewTitle;
    public ConcurrentDictionary<string, bool> Prompted { get; } = new();
    public ConcurrentDictionary<string, bool> Aborted { get; } = new();
    public TaskCompletionSource SnapshotStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool FailAbort { get; set; }
    public void AddContext(string session, Guid execution) => messages[session] = [new
    {
        info = new { id = OpenCodeSessionClient.TaskContextMessageId(execution), role = "user" }, parts = Array.Empty<object>(),
    }];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (request.Method == HttpMethod.Get && path == "/session/status")
            return Json(Prompted.Keys.Where(session => !Aborted.ContainsKey(session)).ToDictionary(session => session, _ => new { type = "busy" }));
        if (request.Method == HttpMethod.Get && path is "/question" or "/permission") return Json(Array.Empty<object>());
        if (request.Method == HttpMethod.Get && path == "/session")
            return reviewTitle is null ? Json(Array.Empty<object>()) : Json(new[]
            {
                new { id = "ses_snapshot", title = reviewTitle, directory },
                new { id = "ses_wrong_task", title = "TodoGraph review another-task", directory },
                new { id = "ses_wrong_directory", title = reviewTitle, directory = Path.Combine(directory, "other") },
            });
        if (request.Method == HttpMethod.Post && path == "/session")
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            reviewTitle = document.RootElement.GetProperty("title").GetString();
            return Json(new { id = "ses_snapshot", directory });
        }
        if (parts.Length >= 2 && parts[0] == "session")
        {
            var session = parts[1];
            if (path.EndsWith("/abort"))
            {
                CheckDirectory();
                if (FailAbort) return new HttpResponseMessage(HttpStatusCode.BadGateway);
                Aborted[session] = true;
                return Json(true);
            }
            if (request.Method == HttpMethod.Get && path.EndsWith("/message"))
                return Json(messages.GetOrAdd(session, _ => []));
            if (request.Method == HttpMethod.Post && path.EndsWith("/prompt_async"))
            {
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                messages.GetOrAdd(session, _ => []).Add(new { info = new { id = doc.RootElement.GetProperty("messageID").GetString(), role = "user" }, parts = Array.Empty<object>() });
                Prompted[session] = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/message") && session == "ses_snapshot")
            {
                SnapshotStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            if (request.Method == HttpMethod.Patch) return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode request: {request.Method} {request.RequestUri}");

        void CheckDirectory()
        {
            if (!Uri.UnescapeDataString(request.RequestUri.Query).Contains(directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Abort did not target the original project directory.");
        }
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
    };
}
