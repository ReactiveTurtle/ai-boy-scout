using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], $"stage-timing-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "timing.db"));
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<ProcessRunStopper>();
    var transport = new TimingTransport(root);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    await using var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapProcessEndpoints();
    app.MapProjectEndpoints();
    app.MapProcessRunEndpoints();
    app.MapInboxEndpoints();
    app.MapPost("/test/complete", () => { transport.Complete(false); return new { ok = true }; });
    app.MapFallbackToFile("index.html");
    var definition = Definition.Create("Stage timing fixture", "Measure actual work");
    definition.SetOpenCodeProfile("test/model", "Return a Stage result", null);
    var project = Project.Create("Timing smoke", root);
    var legacy = project.CreateTask("Historical execution without timing", []);
    legacy.StartProcess(definition);
    legacy.CurrentProcessRun!.RequestStop();
    legacy.CurrentProcessRun.RecordStopResult(null);
    var task = project.CreateTask("Measure processing and human wait separately", []);
    task.StartProcess(definition);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var context = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await context.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(legacy.Id, legacy.CurrentProcessRun, CancellationToken.None);
        await runs.SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
        // Recreate populated pre-timing storage and upgrade it, preserving unknown historical times.
        var migrations = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
        var timingMigration = Array.FindIndex(migrations, item => item.EndsWith("AddStageExecutionTiming"));
        Check(timingMigration > 0, "Timing migration was not applied.");
        await context.GetService<IMigrator>().MigrateAsync(migrations[timingMigration - 1]);
        context.ChangeTracker.Clear();
        await context.Database.MigrateAsync();
        Check((await runs.GetForProjectTaskAsync(legacy.Id, CancellationToken.None))!.StageExecutions.Single().Timing is null,
            "Migration invented historical measurements.");
    }
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    json.Converters.Add(new JsonStringEnumConverter());
    Check((await Read()).StageExecutions.Single().Timing is null, "Queued execution has a start time.");
    await Task.Delay(250);
    var beforePickup = DateTimeOffset.UtcNow;
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await Until(() => Task.FromResult(transport.PromptCount == 1));
        var active = (await Read()).StageExecutions.Single().Timing!;
        Check(active.StartedAt >= beforePickup && active.State == ProcessStageTimingState.Processing, "Worker did not record actual pickup.");
        await Task.Delay(250);
        transport.WaitForHuman = true;
        await RefreshInbox();
        var wait = (await Read()).StageExecutions.Single().Timing!;
        Check(wait.State == ProcessStageTimingState.Waiting && wait.ProcessingMilliseconds >= 200, "OpenCode wait did not pause processing.");
        await Task.Delay(450);
        await RefreshInbox();
        var repeated = (await Read()).StageExecutions.Single().Timing!;
        Check(repeated == wait, "An identical Inbox snapshot reset or double-counted an interval.");
        // Resolve one overlapping request; the other request must keep the timer waiting.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var inbox = scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>();
            Check(await inbox.ReplyToPermissionAsync("per_fixture", "once", CancellationToken.None), "Permission reply was not sent.");
        }
        Check((await Read()).StageExecutions.Single().Timing!.State == ProcessStageTimingState.Waiting, "One reply ended an overlapping wait.");
        // Simulate an external question answer and reconcile it from the normal Inbox refresh path.
        transport.WaitForHuman = false;
        await RefreshInbox();
        var resumed = (await Read()).StageExecutions.Single().Timing!;
        Check(resumed.State == ProcessStageTimingState.Processing && resumed.WaitingMilliseconds >= 400 &&
              resumed.ProcessingMilliseconds == wait.ProcessingMilliseconds && resumed.StartedAt == active.StartedAt,
            "External answer failed to accumulate wait/resume the same execution.");
        await Task.Delay(250);
        transport.Complete(true);
        await Until(async () => (await Read()).Status == ProcessRunStatus.WaitingForUser);
        var structuredWait = (await Read()).StageExecutions.Single().Timing!;
        Check(structuredWait.State == ProcessStageTimingState.Waiting && structuredWait.ProcessingMilliseconds > resumed.ProcessingMilliseconds &&
              structuredWait.WaitingMilliseconds == resumed.WaitingMilliseconds, "Worker save overwrote independent Inbox timing.");
        if (args.Length > 1)
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/ITR099StageTimingSmoke/browser.cjs", args[1], app.Urls.Single(), project.Id.ToString(), task.Id.ToString() })
                start.ArgumentList.Add(argument);
            using var browser = System.Diagnostics.Process.Start(start)!;
            await browser.WaitForExitAsync();
            Check(browser.ExitCode == 0, "Browser timing scenario failed.");
        }
        else
        {
            await Task.Delay(350);
            (await caller.PostAsJsonAsync(endpoint + "/user-response", new { response = "Confirmed" })).EnsureSuccessStatusCode();
            await Until(() => Task.FromResult(transport.PromptCount == 2));
            transport.Complete(false);
        }
        await Until(async () => (await Read()).Status == ProcessRunStatus.Completed);
        var final = (await Read()).StageExecutions.Single().Timing!;
        Check(final.State == ProcessStageTimingState.Finished && final.StartedAt == active.StartedAt &&
              final.WaitingMilliseconds > structuredWait.WaitingMilliseconds, "Final timing lost human wait/start or kept running.");
        await Task.Delay(150);
        Check((await Read()).StageExecutions.Single().Timing == final, "Completed timing continued accumulating.");
    }
    finally { await worker.StopAsync(CancellationToken.None); }

    // Exercise durable lifecycle/retry/stop and a stale in-memory aggregate concurrently with independent timer writes.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var stoppedTask = savedProject.CreateTask("Timing lifecycle", []);
        stoppedTask.StartProcess(definition);
        await projects.SaveChangesAsync(CancellationToken.None);
        var run = stoppedTask.CurrentProcessRun!;
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        await runs.StartStageProcessingAsync(stoppedTask.Id, run.CurrentStageExecutionId!.Value, CancellationToken.None);
        run.SetOpenCodeChat(run.CurrentStageExecutionId.Value, "ses_lifecycle", "http://localhost:4096/session/ses_lifecycle");
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        await Task.Delay(100);
        run.BlockCurrentStage("Fixture error");
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        var blocked = run.CurrentStageExecution!.Timing!;
        Check(blocked.State == ProcessStageTimingState.Paused, "Blocked execution kept processing.");
        var retry = run.RetryBlockedStage();
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        Check(run.CurrentStageExecution!.Timing is null && run.StageExecutions[0].Timing!.ProcessingMilliseconds == blocked.ProcessingMilliseconds,
            "Retry reused old timing or queued retry started counting.");
        await runs.StartStageProcessingAsync(stoppedTask.Id, retry.Id, CancellationToken.None);
        run.SetOpenCodeChat(retry.Id, "ses_retry", "http://localhost:4096/session/ses_retry");
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var concurrentScope = app.Services.CreateAsyncScope();
            await concurrentScope.ServiceProvider.GetRequiredService<IProcessRunRepository>()
                .SetOpenCodeWaitingAsync(stoppedTask.Id, "ses_retry", true, CancellationToken.None);
        }));
        await Task.Delay(120);
        run.RequestStop();
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        run.RecordStopResult(null);
        await runs.SaveAsync(stoppedTask.Id, run, CancellationToken.None);
        var stopped = run.CurrentStageExecution!.Timing!;
        Check(stopped.State == ProcessStageTimingState.Finished && stopped.WaitingMilliseconds >= 100, "Stop lost/fails to freeze a wait.");
        await runs.SetOpenCodeWaitingAsync(stoppedTask.Id, "ses_retry", false, CancellationToken.None);
        Check((await runs.GetForProjectTaskAsync(stoppedTask.Id, CancellationToken.None))!.CurrentStageExecution!.Timing == stopped,
            "Late Inbox update changed stopped timing.");
        stoppedTask.RestartProcess(definition.CaptureSnapshot(), definition.Blocks[0].Stages[0].Id, "Fixture-selected continuation Stage");
        await runs.ReplaceAsync(stoppedTask.Id, run.Id, stoppedTask.CurrentProcessRun!, CancellationToken.None);
        var historical = (await runs.ListSupersededAsync(stoppedTask.Id, CancellationToken.None)).Single();
        Check(historical.StageExecutions.Last().Timing == stopped && stoppedTask.CurrentProcessRun!.CurrentStageExecution!.Timing is null,
            "Process replacement lost historical measurements or reused timing for its new execution.");
    }
    Console.WriteLine("PASS: populated migration, actual worker pickup, overlapping OpenCode waits/external reply, structured user wait/resume, stale worker save, completion, blocked retry and stop retain separate durable counters.");
    await app.StopAsync();

    async Task<ProcessRunDto> Read() => (await caller.GetFromJsonAsync<ProcessRunDto>(endpoint, json))!;
    async Task RefreshInbox()
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>().RefreshAsync(CancellationToken.None, fromEventStream: true);
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> predicate)
{
    var timeout = Stopwatch.StartNew();
    while (!await predicate())
    {
        if (timeout.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Fixture transition did not occur.");
        await Task.Delay(50);
    }
}

sealed class TimingTransport(string directory) : HttpMessageHandler
{
    private readonly object sync = new();
    private readonly List<object> messages = [];
    private string? promptId;
    public int PromptCount;
    public bool WaitForHuman;
    private bool permissionResolved;
    private const string Session = "ses_timing";

    public void Complete(bool ask)
    {
        lock (sync)
            messages.Add(new { info = new { id = "answer_" + PromptCount, role = "assistant", parentID = promptId, finish = "stop", time = new { completed = 1 } },
                parts = new[] { new { type = "text", text = JsonSerializer.Serialize(new { title = (string?)null, description = (string?)null,
                    userPrompt = ask ? "Confirm the timing result?" : null, conclusion = "Measured work", repeatReason = (string?)null,
                    taskNumber = (string?)null, parentBranch = (string?)null }) } } });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/session/status") return Json(new Dictionary<string, object> { [Session] = new { type = "busy" } });
        if (path == "/project") return Json(new[] { new { id = "project", worktree = directory, sandboxes = Array.Empty<string>() } });
        if (path == "/permission") return Json(WaitForHuman && !permissionResolved ? new object[] { new {
            id = "per_fixture", sessionID = Session, permission = "edit", patterns = new[] { "file.txt" }, metadata = new { }, always = Array.Empty<string>(),
            tool = new { messageID = "msg_tool", callID = "call_tool" } } } : Array.Empty<object>());
        if (path == "/question") return Json(WaitForHuman ? new object[] { new { id = "que_fixture", sessionID = Session,
            questions = new[] { new { question = "Continue?", header = "Timing", options = new[] { new { label = "Yes", description = "Continue" } } } } } } : Array.Empty<object>());
        if (path == "/permission/per_fixture/reply") { permissionResolved = true; return Json(new { }); }
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post) return Json(new { id = Session, directory });
        if (path == "/session/" + Session && request.Method == HttpMethod.Get) return Json(new { id = Session, title = "Stage timing", directory });
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) { lock (sync) return Json(messages.ToArray()); }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            lock (sync)
            {
                messages.Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
                if (path.EndsWith("/prompt_async")) { promptId = id; Interlocked.Increment(ref PromptCount); }
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected fixture request: {request.Method} {path}");
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
