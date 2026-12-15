using System.Collections.Concurrent;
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
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1)
    throw new InvalidOperationException("Run through invoke-verify.ps1 with an evidence root argument.");
var root = Directory.CreateDirectory(Path.Combine(args[0], $"resume-{Guid.NewGuid():N}")).FullName;
try
{
    var transport = new ResumeTransport();
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(openCode);
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var process = TodoGraph.Domain.Processes.Process.Create("Resume smoke", "Ask for the missing decision");
    process.SetOpenCodeProfile("test/model", "Do only authorized work", null);
    var reviewProcess = TodoGraph.Domain.Processes.Process.Create("Historical review resume", "Prepare review");
    reviewProcess.SetOpenCodeProfile("test/model", "Review only", null);
    reviewProcess.Blocks[0].AddStage("Review", "Review", ProcessStageRole.GitLabReviewFix);
    var project = Project.Create("Resume smoke", root);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(reviewProcess, default);
    }
    await app.StartAsync();
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

    foreach (var initialStatus in new[] { ProcessRunStatus.Running, ProcessRunStatus.WaitingForUser, ProcessRunStatus.Blocked })
    foreach (var hasChat in new[] { true, false })
    foreach (var proseWork in new[] { false, true })
    {
        transport.ProseWork = proseWork;
        var taskId = await Seed(initialStatus, hasChat);
        var original = await Read(taskId);
        await using var staleScope = app.Services.CreateAsyncScope();
        var staleRepo = staleScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var stale = (await staleRepo.GetForProjectTaskAsync(taskId, default))!;
        var stopped = await Post(taskId, "/stop", new { });
        Check(stopped.Status == ProcessRunStatus.Stopped, "Stop did not finish");
        var stoppedTiming = (await Read(taskId)).CurrentStageExecution!.Timing!;
        Check(stoppedTiming.State == ProcessStageTimingState.Finished, "Stopped execution timing did not finish");
        Check((await Resume(taskId, stopped.Id, stopped.TaskLog.Count - 1)).StatusCode == HttpStatusCode.Conflict, "Stale stop sequence accepted");
        Check((await Resume(taskId, Guid.NewGuid(), stopped.TaskLog.Count)).StatusCode == HttpStatusCode.Conflict, "Wrong run accepted");
        await using var stoppedScope = app.Services.CreateAsyncScope();
        var stoppedRepo = stoppedScope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var staleStopped = (await stoppedRepo.GetForProjectTaskAsync(taskId, default))!;
        var response = await Resume(taskId, stopped.Id, stopped.TaskLog.Count);
        Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var resumed = (await response.Content.ReadFromJsonAsync<ProcessRunDto>())!;
        var resumedTiming = (await Read(taskId)).CurrentStageExecution!.Timing!;
        Check(resumedTiming.State == ProcessStageTimingState.Paused && resumedTiming.ProcessingMilliseconds == stoppedTiming.ProcessingMilliseconds &&
            resumedTiming.WaitingMilliseconds == stoppedTiming.WaitingMilliseconds, "Resumption counted stopped time or failed to reopen timing");
        Check(resumed.Status == ProcessRunStatus.Running && resumed.Id == original.Id &&
            resumed.CurrentStageExecutionId == original.CurrentStageExecutionId && resumed.StageExecutions.Count == original.StageExecutions.Count,
            "Resume restarted the run or execution");
        Check(resumed.CurrentUserPrompt is null && !resumed.TaskLog.Any(entry => entry.Kind == "UserComment"), "Resume invented an answer");
        Check(resumed.TaskLog.Last().Kind == "ProcessResumed" && resumed.CurrentStageResumeLogSequence == resumed.TaskLog.Last().Sequence,
            "Resume has no new durable turn identity");
        Check((await Resume(taskId, stopped.Id, stopped.TaskLog.Count)).StatusCode == HttpStatusCode.Conflict, "Duplicate resume accepted");
        await RejectStale(() => staleRepo.SaveAsync(taskId, stale, default));
        await RejectStale(() => stoppedRepo.SaveAsync(taskId, staleStopped, default));
        // A new repository scope and worker exercise persistence/reconstruction, not just the returned DTO.
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
            app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            ProcessRun actual;
            while ((actual = await Read(taskId)).Status == ProcessRunStatus.Running) await Task.Delay(25, timeout.Token);
            Check(actual.Status == ProcessRunStatus.WaitingForUser && actual.CurrentUserPrompt == "Please confirm the remaining decision",
                $"Worker did not resume the current turn: {actual.Status} / {actual.Error}");
            Check(actual.CurrentStageExecution!.Timing?.State == ProcessStageTimingState.Waiting, "Resumed stage did not measure waiting again");
            Check(actual.CurrentStageExecutionId == original.CurrentStageExecutionId && actual.StageExecutions.Count == original.StageExecutions.Count,
                "Worker replaced execution");
            if (hasChat) Check(actual.CurrentStageExecution!.OpenCodeChat == original.CurrentStageExecution!.OpenCodeChat, "Worker replaced original chat");
            var session = actual.CurrentStageExecution!.OpenCodeChat!.SessionId;
            var executionId = actual.CurrentStageExecutionId!.Value;
            var workId = OpenCodeSessionClient.StageWorkMessageId(executionId, resumed.CurrentStageResumeLogSequence);
            var resultId = OpenCodeSessionClient.StageResultMessageId(executionId, resumed.CurrentStageResumeLogSequence);
            var expected = proseWork ? new[] { workId, resultId } : new[] { workId };
            Check(transport.Posts[session].SequenceEqual(expected),
                $"Unexpected resume turn IDs: [{string.Join(", ", transport.Posts[session])}], expected [{string.Join(", ", expected)}]");
            Check(!transport.Posts[session].Contains(OpenCodeSessionClient.InitialStagePromptMessageId(executionId)) &&
                !transport.Posts[session].Contains(OpenCodeSessionClient.ResumeStagePromptMessageId(executionId, resumed.CurrentStageResumeLogSequence!.Value)),
                "Resume replayed an initial or legacy one-turn prompt");
            Check(JsonSerializer.Serialize(actual.ProjectStageRules) == JsonSerializer.Serialize(original.ProjectStageRules), "Resume replaced pinned project rules");
            Check(actual.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.ProcessResumed) == 1, "Resume duplicated history");
        }
        finally { await worker.StopAsync(default); }
        var stoppedAgain = await Post(taskId, "/stop", new { });
        Check((await Resume(taskId, stopped.Id, stopped.TaskLog.Count)).StatusCode == HttpStatusCode.Conflict, "Old request resumed a later stop");
        var resumedAgain = await Resume(taskId, stoppedAgain.Id, stoppedAgain.TaskLog.Count);
        Check(resumedAgain.IsSuccessStatusCode, "Second explicit resume failed");
        await Post(taskId, "/stop", new { });
        Console.WriteLine($"PASS HTTP/SQLite/worker: resume {initialStatus}, existing chat={hasChat}, work={(proseWork ? "prose+format" : "complete JSON")}; exact work/result IDs, same execution, no invented answer, stale/duplicate writes rejected, second stop/resume works.");
    }

    var historicalTask = await Seed(ProcessRunStatus.WaitingForGitLabReview, false);
    var historicalStop = await Post(historicalTask, "/stop", new { });
    var historicalResponse = await Resume(historicalTask, historicalStop.Id, historicalStop.TaskLog.Count);
    Check(historicalResponse.IsSuccessStatusCode, "Historical GitLab wait could not resume");
    var historicalRun = await Read(historicalTask);
    Check(historicalRun.Status == ProcessRunStatus.WaitingForGitLabReview && historicalRun.CurrentStageExecutionId is null &&
        historicalRun.StageExecutions.Count == 1, "Historical resume invented an execution instead of restoring review wait");
    await Post(historicalTask, "/stop", new { });
    Console.WriteLine("PASS: historical GitLab wait resumes without manufacturing an execution.");

    var failed = await Seed(ProcessRunStatus.Running, true);
    transport.FailAbort = true;
    var stopping = await Post(failed, "/stop", new { });
    Check(stopping.Status == ProcessRunStatus.Stopping && (await Resume(failed, stopping.Id, stopping.TaskLog.Count)).StatusCode == HttpStatusCode.Conflict,
        "Stopping accepted resume before abort was confirmed");
    transport.FailAbort = false;
    await Post(failed, "/stop", new { });
    var completed = await Seed(ProcessRunStatus.Completed, false);
    var done = await Read(completed);
    Check((await Resume(completed, done.Id, done.TaskLog.Count)).StatusCode == HttpStatusCode.Conflict, "Completed accepted resume");
    Check((await Resume(Guid.NewGuid(), Guid.NewGuid(), 0)).StatusCode == HttpStatusCode.NotFound, "Missing task accepted resume");
    await app.StopAsync();
    Console.WriteLine("PASS: incomplete stop, completed and missing task cannot resume.");

    string Endpoint(Guid taskId) => $"/api/projects/{project.Id}/tasks/{taskId}/process-run";
    Task<HttpResponseMessage> Resume(Guid taskId, Guid runId, int sequence) => http.PostAsJsonAsync(Endpoint(taskId) + "/resume",
        new { expectedRunId = runId, expectedStopLogSequence = sequence });
    async Task<ProcessRunDto> Post(Guid taskId, string suffix, object data)
    {
        var response = await http.PostAsJsonAsync(Endpoint(taskId) + suffix, data);
        Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ProcessRunDto>())!;
    }
    async Task<ProcessRun> Read(Guid taskId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
    }
    async Task<Guid> Seed(ProcessRunStatus status, bool chat)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var saved = (await projects.GetByIdAsync(project.Id, default))!;
        var task = saved.CreateTask("Resume without redoing prior work", []);
        task.StartProcess(status == ProcessRunStatus.WaitingForGitLabReview ? reviewProcess : process);
        var run = task.CurrentProcessRun!;
        if (chat)
        {
            var session = "ses_" + task.Id.ToString("N");
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, session, "http://127.0.0.1/session/" + session);
            transport.AddOriginalAnswer(session, run.CurrentStageExecutionId.Value);
        }
        await projects.SaveChangesAsync(default);
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        await runs.SaveAsync(task.Id, run, default);
        await runs.StartStageProcessingAsync(task.Id, run.CurrentStageExecutionId!.Value, default);
        if (status == ProcessRunStatus.WaitingForUser) task.CompleteCurrentProcessStage(new(null, null, "Original unanswered question", "Original work", null));
        if (status == ProcessRunStatus.Blocked) run.BlockCurrentStage("Synthetic blocked error");
        if (status == ProcessRunStatus.Completed) task.CompleteCurrentProcessStage(new(null, null, null, "Completed work", null));
        if (status == ProcessRunStatus.WaitingForGitLabReview)
        {
            task.CompleteCurrentProcessStage(new(null, null, null, "Ready for historical review", null));
            var projectRules = run.ProjectStageRules;
            run = ProcessRun.Rehydrate(run.Id, run.Snapshot, ProcessRunStatus.WaitingForGitLabReview,
                run.CurrentBlockId, run.CurrentStageId, null, null, null, run.BackwardLinkRepeatCounts, run.TaskLog,
                run.StageExecutions.Where(execution => execution.StageId != run.CurrentStageId).ToArray(), null);
            if (projectRules is not null) run.PinProjectStageRules(projectRules);
            task.RestoreProcessRun(run);
        }
        await projects.SaveChangesAsync(default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
        return task.Id;
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task RejectStale(Func<Task> save)
{
    try { await save(); } catch (ProcessRunStoppedException) { return; }
    throw new InvalidOperationException("Stale writer overwrote resumed process");
}

sealed class ResumeTransport : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    public ConcurrentDictionary<string, List<string>> Posts { get; } = new();
    public bool FailAbort { get; set; }
    public bool ProseWork { get; set; }
    public void AddOriginalAnswer(string session, Guid execution)
    {
        var initial = OpenCodeSessionClient.InitialStagePromptMessageId(execution);
        messages[session] = [User(OpenCodeSessionClient.TaskContextMessageId(execution)), User(initial), Answer(initial,
            "{\"title\":\"Stale original title\",\"description\":null,\"taskNumber\":null,\"parentBranch\":null,\"userPrompt\":null,\"conclusion\":\"Stale initial answer must not be reused\",\"repeatReason\":null}")];
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/question" or "/permission" or "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session/status") return Json(new { });
        if (path.EndsWith("/abort")) return FailAbort ? new(HttpStatusCode.BadGateway) : Json(true);
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path == "/session" && request.Method == HttpMethod.Post)
            return Json(new { id = "ses_new_" + Guid.NewGuid().ToString("N"), directory = Uri.UnescapeDataString(request.RequestUri.Query["?directory=".Length..]) });
        var session = path.Split('/')[2];
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages.GetOrAdd(session, _ => []).ToArray());
        if (request.Method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var id = body.RootElement.GetProperty("messageID").GetString()!;
            var list = messages.GetOrAdd(session, _ => []);
            list.Add(User(id));
            if (path.EndsWith("/prompt_async"))
            {
                Posts.GetOrAdd(session, _ => []).Add(id);
                var prompt = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
                if (!prompt.Contains("not human approval", StringComparison.OrdinalIgnoreCase) && !prompt.Contains("NOT a new work assignment", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("Invalid smoke prompt: " + prompt);
                    throw new InvalidOperationException("Continuation lost approval boundary");
                }
                var answer = ProseWork && id.EndsWith("_work", StringComparison.Ordinal)
                    ? "Resumed original work. The remaining actual decision still requires human confirmation."
                    : "{\"title\":null,\"description\":null,\"taskNumber\":null,\"parentBranch\":null,\"userPrompt\":\"Please confirm the remaining decision\",\"conclusion\":\"Resumed original work\",\"repeatReason\":null}";
                list.Add(Answer(id, answer));
            }
            return Json(new { });
        }
        Console.Error.WriteLine($"Unexpected {request.Method} {path}");
        throw new InvalidOperationException($"Unexpected {request.Method} {path}");
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Answer(string parent, string text) => new
    {
        info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } },
        parts = new[] { new { type = "text", text } },
    };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
