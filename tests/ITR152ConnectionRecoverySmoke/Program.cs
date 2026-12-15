using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr152-recovery", Guid.NewGuid().ToString("N")))).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    var sessions = new ConcurrentDictionary<string, FixtureSession>();
    await using var server = builder.Build();
    server.MapGet("/permission", () => Results.Json(Array.Empty<object>()));
    server.MapGet("/question", () => Results.Json(Array.Empty<object>()));
    server.MapGet("/session", () => Results.Json(Array.Empty<object>()));
    server.MapGet("/session/status", (HttpContext context) =>
        sessions[context.Request.Query["directory"].ToString()].ReadStatus());
    server.MapMethods("/session/{session}/{action}", ["GET", "POST"], async (string session, string action, HttpContext context) =>
        await sessions[session].RespondAsync(action, context));
    server.MapPatch("/session/{session}", () => Results.Json(new { }));
    await server.StartAsync();
    using var http = new HttpClient();
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions
    { Port = new Uri(server.Urls.Single()).Port, RequestTimeoutSeconds = 600 }));
    await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "recovery.db"))
        .AddSingleton<ProcessRunCancellation>().AddSingleton<OpenCodeInboxState>()
        .AddSingleton<IOpenCodeSessionClient>(client).AddScoped<ProcessRunStopper>().BuildServiceProvider();
    var definition = Definition.Create("Transient connection recovery", "Finish the authorized work once");
    definition.SetOpenCodeProfile("test/model", "Use actual work", null);
    var projects = new Dictionary<string, Project>();
    var tasks = new Dictionary<string, ProjectTask>();
    foreach (var mode in new[] { "read", "status", "sustained", "stop" })
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, mode)).FullName;
        var project = Project.Create("Recovery fixture " + mode, directory);
        projects[mode] = project;
        var task = project.CreateTask(mode, []);
        task.StartProcess(definition);
        var run = task.CurrentProcessRun!;
        run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, mode, "http://fixture/session/" + mode);
        tasks[mode] = task;
        var fixture = new FixtureSession(mode);
        sessions[mode] = fixture;
        // Status is directory-scoped in the OpenCode API. Give each project a distinct directory.
        sessions[directory] = fixture;
    }
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        foreach (var project in projects.Values)
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        foreach (var task in tasks.Values)
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    }
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        await Until(() => Task.FromResult(tasks.Keys.All(mode => sessions[mode].Failures > 0)), 10);
        foreach (var mode in tasks.Keys)
            Check((await Read(mode)).Status == ProcessRunStatus.Running, mode + " became Blocked on its first transient failure.");

        var stopClock = Stopwatch.StartNew();
        await using (var scope = services.CreateAsyncScope())
        {
            var stopped = await scope.ServiceProvider.GetRequiredService<ProcessRunStopper>().StopAsync(projects["stop"].Id, tasks["stop"].Id, default);
            Check(stopped!.Status == ProcessRunStatus.Stopped && stopClock.Elapsed < TimeSpan.FromSeconds(2), "Stopping during recovery did not finish promptly.");
        }
        await Until(async () =>
        {
            var read = await Read("read"); var status = await Read("status");
            Check(read.Status != ProcessRunStatus.Blocked && status.Status != ProcessRunStatus.Blocked, "Transient failure blocked the run before recovery.");
            return read.Status == ProcessRunStatus.Completed && status.Status == ProcessRunStatus.Completed;
        }, 15);
        foreach (var mode in new[] { "read", "status" }) CheckCompleted(await Read(mode), tasks[mode], sessions[mode]);
        Console.WriteLine("PASS: real HTTP history/status 503 recovered without any Blocked transition; same chat/execution and exactly one work/result prompt. Stop during retry finished within two seconds.");
        if (args.Contains("--transient-only")) return;

        var direct = Task.WhenAll(new[] { "timeout", "format-status", "status-sustained", "idle-reset", "not-found", "stop-read", "lost-post" }.Select(CheckDirect));
        await Until(async () => (await Read("sustained")).Status == ProcessRunStatus.Blocked, 40);
        var blocked = await Read("sustained");
        Check(blocked.Error == ProcessRun.OpenCodeStageConnectionUnavailableError && blocked.CanCollectLateStageResult,
            "Sustained outage lost its recoverable connection diagnosis.");
        Check(sessions["sustained"].SinceWork.Elapsed >= TimeSpan.FromSeconds(29) && sessions["sustained"].SinceWork.Elapsed < TimeSpan.FromSeconds(40),
            "Recovery was not bounded around thirty seconds.");
        Check(sessions["sustained"].WorkPosts == 1 && sessions["sustained"].ResultPosts == 0 && sessions["sustained"].Failures < 15,
            "Sustained failure caused prompt resubmission or unbounded rapid polling.");
        sessions["sustained"].Reconnected = true;
        await Until(async () => (await Read("sustained")).Status == ProcessRunStatus.Completed, 15);
        CheckCompleted(await Read("sustained"), tasks["sustained"], sessions["sustained"]);
        await direct;
        Check((await Read("stop")).Status == ProcessRunStatus.Stopped && sessions["stop"].WorkPosts == 1 && sessions["stop"].ResultPosts == 0,
            "A stopped recovery later applied a result or sent another prompt.");
        Console.WriteLine("PASS: sustained outage becomes recoverable Blocked after thirty seconds, then existing late recovery completes once. Timed-out reads, formatting-boundary status outage and idle-grace reset recover; HTTP404 and uncertain prompt POST are not retried; in-flight cancellation stays prompt.");
    }
    finally { await worker.StopAsync(default); }

    async Task<ProcessRun> Read(string mode)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(tasks[mode].Id, default))!;
    }

    async Task CheckDirect(string mode)
    {
        var fixture = new FixtureSession(mode);
        sessions[mode] = fixture;
        using var cancellation = new CancellationTokenSource();
        var pending = client.PromptStageAsync(mode, mode, Guid.NewGuid(), "test/model", null, "Test", "Work", "", null, cancellation.Token);
        if (mode == "stop-read")
        {
            await Until(() => Task.FromResult(fixture.Failures > 0), 10);
            var clock = Stopwatch.StartNew();
            cancellation.Cancel();
            try { await pending; throw new Exception("Canceled read completed."); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            Check(clock.Elapsed < TimeSpan.FromSeconds(2) && fixture.WorkPosts == 1 && fixture.ResultPosts == 0, "Cancellation waited for the recovery deadline.");
        }
        else if (mode == "status-sustained")
        {
            try { await pending; throw new Exception("Successful history reads kept resetting the failed status recovery deadline."); }
            catch (Exception exception) when (exception is TaskCanceledException or TimeoutException)
            {
                Check(fixture.SinceWork.Elapsed >= TimeSpan.FromSeconds(29) && fixture.SinceWork.Elapsed < TimeSpan.FromSeconds(38) &&
                    fixture.WorkPosts == 1 && fixture.ResultPosts == 0 && fixture.Failures < 15,
                    "Partial read success made the recovery window or polling unbounded.");
            }
        }
        else if (mode is "not-found" or "lost-post")
        {
            try { await pending; throw new Exception(mode + " unexpectedly completed."); }
            catch (HttpRequestException exception)
            {
                Check(exception.StatusCode == (mode == "not-found" ? HttpStatusCode.NotFound : HttpStatusCode.ServiceUnavailable) &&
                    fixture.Failures == 1 && fixture.WorkPosts == 1 && fixture.ResultPosts == 0, mode + " was automatically retried.");
            }
        }
        else
        {
            var result = await pending;
            Check(result.Conclusion == "Recovered once" && fixture.WorkPosts == 1 && fixture.ResultPosts == 1 && fixture.Failures > 0,
                mode + " lost the result or repeated work.");
            if (mode == "timeout") Check(fixture.SinceWork.Elapsed >= TimeSpan.FromSeconds(5), "Hung read did not exercise the HTTP timeout.");
        }
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static async Task Until(Func<Task<bool>> condition, int seconds)
{
    var clock = Stopwatch.StartNew();
    while (!await condition())
    {
        if (clock.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException("Recovery fixture did not reach the expected state.");
        await Task.Delay(30);
    }
}
static void CheckCompleted(ProcessRun actual, ProjectTask original, FixtureSession fixture)
{
    Check(actual.Id == original.CurrentProcessRun!.Id && actual.StageExecutions.Count == 1 &&
        actual.StageExecutions[0].Id == original.CurrentProcessRun.CurrentStageExecutionId &&
        actual.StageExecutions[0].OpenCodeChat!.SessionId == fixture.Mode && actual.Error is null &&
        actual.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageConclusion && entry.Text == "Recovered once") == 1 &&
        fixture.WorkPosts == 1 && fixture.ResultPosts == 1, "Recovery changed identities, duplicated a prompt/result or retained an error.");
}

sealed class FixtureSession(string mode)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object gate = new();
    private readonly List<object> messages = [];
    private string? workId;
    private bool answerAdded;
    private bool timeoutUsed;
    public string Mode => mode;
    public Stopwatch SinceWork { get; } = new();
    public int WorkPosts;
    public int ResultPosts;
    public int Failures;
    public volatile bool Reconnected;

    public IResult ReadStatus()
    {
        lock (gate)
        {
            if (workId is not null && (mode == "status-sustained" || (mode == "status" && SinceWork.Elapsed.TotalSeconds < 3) ||
                (mode == "format-status" && Failures < 2)))
            {
                Interlocked.Increment(ref Failures);
                return Results.StatusCode(503);
            }
            return Results.Json(new Dictionary<string, object>());
        }
    }

    public async Task<IResult> RespondAsync(string action, HttpContext context)
    {
        if (action == "abort") return Results.Json(true);
        if (context.Request.Method == "POST")
        {
            using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            lock (gate)
            {
                CheckUnique(id);
                messages.Add(User(id));
                if (action == "prompt_async")
                {
                    if (id.EndsWith("_work"))
                    {
                        workId = id; SinceWork.Start(); Interlocked.Increment(ref WorkPosts);
                        if (mode == "lost-post") { Interlocked.Increment(ref Failures); return Results.StatusCode(503); }
                    }
                    else { Interlocked.Increment(ref ResultPosts); messages.Add(Answer(id, true)); }
                }
                return Results.Json(new { });
            }
        }
        var hang = false;
        lock (gate)
        {
            if (workId is not null)
            {
                if (mode == "not-found") { Interlocked.Increment(ref Failures); return Results.StatusCode(404); }
                if ((mode is "sustained" or "stop") && !Reconnected || mode == "read" && SinceWork.Elapsed.TotalSeconds < 3 ||
                    mode == "idle-reset" && SinceWork.Elapsed.TotalSeconds is >= 7 and < 14)
                {
                    Interlocked.Increment(ref Failures);
                    return Results.StatusCode(503);
                }
                if ((mode is "timeout" or "stop-read") && !timeoutUsed)
                {
                    timeoutUsed = true; hang = true; Interlocked.Increment(ref Failures);
                }
                if (!hang && !answerAdded && mode != "status-sustained" && (mode is not ("status" or "idle-reset") || SinceWork.Elapsed.TotalSeconds >= (mode == "status" ? 4 : 19)))
                { answerAdded = true; messages.Add(Answer(workId, false)); }
            }
            if (!hang) return Results.Json(messages.ToArray());
        }
        await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
        return Results.StatusCode(500);
    }

    private void CheckUnique(string id)
    {
        if (messages.Any(message => JsonSerializer.SerializeToElement(message).GetProperty("info").GetProperty("id").GetString() == id))
            throw new InvalidOperationException("The same message was submitted twice: " + id);
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Answer(string parent, bool result) => new
    {
        info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } },
        parts = new[] { new { type = "text", text = result ? JsonSerializer.Serialize(new ProcessStageResult(null, null, null, "Recovered once", null), Json) : "Work complete." } },
    };
}
