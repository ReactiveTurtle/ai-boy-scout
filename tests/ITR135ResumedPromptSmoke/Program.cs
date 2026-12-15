using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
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
using System.Net.Http.Json;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr135-resume", Guid.NewGuid().ToString("N")))).FullName;
if (args.Length == 7 && args[0] == "--resume-live")
{
    var projectId = Guid.Parse(args[1]); var taskId = Guid.Parse(args[2]);
    var expectedRun = Guid.Parse(args[3]); var expectedExecution = Guid.Parse(args[4]);
    var expectedSequence = int.Parse(args[5]); var expectedSession = args[6];
    var database = Environment.GetEnvironmentVariable("TODO_GRAPH_DB") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db");
    await using var services = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(database).BuildServiceProvider();
    await using var scope = services.CreateAsyncScope();
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, default)
        ?? throw new InvalidOperationException("Live project missing; no recovery applied.");
    var run = await runs.GetForProjectTaskAsync(taskId, default)
        ?? throw new InvalidOperationException("Live run missing; no recovery applied.");
    Check(project.Tasks.Any(task => task.Id == taskId) && run.Id == expectedRun &&
        run.CurrentStageExecutionId == expectedExecution && run.CurrentStageResumeLogSequence == expectedSequence &&
        run.CurrentStageExecution!.OpenCodeChat!.SessionId == expectedSession, "live execution/chat/continuation changed; no recovery applied");
    if (run.Status != ProcessRunStatus.Blocked) { Console.WriteLine($"Live run is already {run.Status}; no recovery applied."); return; }
    Check(run.Error?.StartsWith(ProcessRun.OpenCodeStageInvalidResultError) == true &&
        run.Error.Contains("A revision must replace the exact current edition"), "live error is not the verified replay failure");
    var directory = run.DirectoryForExecution(expectedExecution, project.FullPath);
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    var query = Uri.EscapeDataString(directory);
    using var messages = await http.GetFromJsonAsync<JsonDocument>($"http://127.0.0.1:4096/session/{expectedSession}/message?directory={query}");
    var expectedPrompt = OpenCodeSessionClient.ResumeStagePromptMessageId(expectedExecution, expectedSequence);
    Check(messages!.RootElement.EnumerateArray().Any(message => message.GetProperty("info").GetProperty("id").GetString() == expectedPrompt),
        "the exact original continuation is absent; no recovery applied");
    using var clientHttp = new HttpClient();
    var client = new OpenCodeSessionClient(clientHttp, Options.Create(new OpenCodeServerOptions()));
    Check(await client.IsSessionWaitingAsync(expectedSession, directory, default),
        "the original continuation is no longer active/waiting; collect its exact result through the HTTP endpoint instead");
    Check(run.ResumeRecoverableStageWait(expectedExecution, expectedSession), "live stage cannot resume its original wait");
    await runs.SaveAsync(taskId, run, default);
    Console.WriteLine($"Recovered original live wait: run={run.Id}, execution={expectedExecution}, session={expectedSession}, resume={expectedSequence}; no prompt sent and no artifact IDs changed.");
    return;
}
foreach (var commentAlreadySent in new[] { true, false })
{
    await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
        .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, $"{commentAlreadySent}.db"))
        .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
    var definition = Definition.Create("Resume identity", "Publish API results");
    definition.SetOpenCodeProfile("test/model", "Use actual work only", null);
    definition.Blocks[0].AddStage("UI", "Verify UI");
    var project = Project.Create("Resume fixture", root);
    var task = project.CreateTask("Resume the current turn, not its initial result", []);
    task.StartProcess(definition);
    var run = task.CurrentProcessRun!;
    task.CompleteCurrentProcessStage(new(null, null, null, "API done", null)
    {
        Artifacts = [new("Implementation.md", "# API edition", null) { DocumentType = ArtifactDocumentType.EngineeringDecisions }],
    });
    var oldEditionId = run.Artifacts.Single().Id;
    var executionId = run.CurrentStageExecutionId!.Value;
    var sessionId = "ses_resume_" + commentAlreadySent;
    run.SetOpenCodeChat(executionId, sessionId, "http://localhost:4096/session/" + sessionId);
    var originalAnswer = new ProcessStageResult(null, null, "Stop the old frontend before UI verification", "Initial UI question", null)
    {
        Artifacts = [new("Implementation.md", "# UI before verification", oldEditionId) { DocumentType = ArtifactDocumentType.EngineeringDecisions }],
    };
    task.CompleteCurrentProcessStage(originalAnswer);
    var currentEditionId = run.Artifacts.Last().Id;
    task.SubmitProcessUserResponse("Остановлены");
    var comment = run.EnsurePendingUserCommentLogged();
    var resume = run.CurrentStageResumeLogSequence!.Value;
    run.BlockCurrentStage(ProcessRun.OpenCodeStageRequestTimedOutError);
    Check(run.PendingUserResponse is null && resume == run.CurrentStageResumeLogSequence, "fixture did not reproduce cleared pending / durable continuation");
    var result = new ProcessStageResult(null, null, "Review the completed UI verification", "Correct continued result", null)
    {
        Artifacts = [new("Implementation.md", "# Verified UI edition", currentEditionId) { DocumentType = ArtifactDocumentType.EngineeringDecisions }],
    };
    var transport = new ResumeTransport(sessionId, executionId, resume, originalAnswer, result, commentAlreadySent);
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
    }
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        var watch = Stopwatch.StartNew();
        ProcessRun actual;
        while (true)
        {
            await using var scope = services.CreateAsyncScope();
            actual = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
            if (actual.Status == ProcessRunStatus.WaitingForUser) break;
            if (actual.Error?.StartsWith(ProcessRun.OpenCodeStageInvalidResultError) == true)
                throw new InvalidOperationException("REGRESSION: recovered continuation replayed its already-published initial answer. " + actual.Error);
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"Recovery did not finish: {actual.Status} / {actual.Error}");
            await Task.Delay(30);
        }
        Check(actual.Id == run.Id && actual.CurrentStageExecutionId == executionId && actual.StageExecutions.Count == 2, "recovery restarted execution");
        Check(actual.CurrentStageExecution!.OpenCodeChat!.SessionId == sessionId, "recovery changed chat");
        Check(actual.Artifacts.Count == 3 && actual.Artifacts.Last().SourceArtifactId == currentEditionId &&
            actual.Artifacts.Last().Content == "# Verified UI edition", "wrong document edition was applied");
        Check(actual.TaskLog.Count(entry => entry.Text == "Correct continued result") == 1, "continuation was applied more than once");
        Check(transport.ModelPosts == 0, "recovery resent a model prompt");
        Check(transport.CommentPosts == (commentAlreadySent ? 0 : 1), "human comment was lost or duplicated");
        if (!commentAlreadySent) Check(transport.CommentText.Contains(comment.Text), "the missing real human answer was not forwarded");
        Console.WriteLine($"PASS: busy resumed turn after timeout uses durable prompt identity; exact latest edition is revised once; original chat/execution retained; no model resend; commentAlreadySent={commentAlreadySent}.");
    }
    finally { await worker.StopAsync(default); }
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class ResumeTransport : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly List<object> messages = [];
    private readonly string sessionId;
    private readonly string resumedPrompt;
    private readonly ProcessStageResult correctResult;
    private bool busyWasRead;
    private bool completed;
    public int ModelPosts;
    public int CommentPosts;
    public string CommentText = "";

    public ResumeTransport(string session, Guid execution, int sequence, ProcessStageResult original, ProcessStageResult result, bool commentAlreadySent)
    {
        sessionId = session; correctResult = result;
        var initial = OpenCodeSessionClient.InitialStagePromptMessageId(execution);
        resumedPrompt = OpenCodeSessionClient.ResumeStagePromptMessageId(execution, sequence);
        messages.Add(User(OpenCodeSessionClient.TaskContextMessageId(execution)));
        messages.Add(User(initial)); messages.Add(Answer(initial, original)); messages.Add(User(resumedPrompt));
        if (commentAlreadySent) messages.Add(User(OpenCodeSessionClient.UserCommentMessageId(execution, sequence)));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status") { busyWasRead = true; return Json(new Dictionary<string, object> { [sessionId] = new { type = "busy" } }); }
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get)
        {
            if (busyWasRead && !completed) { completed = true; messages.Add(Answer(resumedPrompt, correctResult)); }
            return Json(messages.ToArray());
        }
        if (request.Method == HttpMethod.Post)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (path.EndsWith("/prompt_async")) ModelPosts++;
            else
            {
                CommentPosts++;
                CommentText = body.RootElement.GetProperty("parts")[0].GetProperty("text").GetString()!;
            }
            messages.Add(User(body.RootElement.GetProperty("messageID").GetString()!));
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected resume transport request: {request.Method} {path}");
    }
    private static object User(string id) => new { info = new { id, role = "user" }, parts = Array.Empty<object>() };
    private static object Answer(string parent, ProcessStageResult result) => new
    {
        info = new { id = "answer_" + parent, role = "assistant", parentID = parent, finish = "stop", time = new { completed = 1 } },
        parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result, Options) } },
    };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, Options), Encoding.UTF8, "application/json") };
}
