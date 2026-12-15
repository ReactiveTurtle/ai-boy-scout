using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Inbox;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;

if (args.Contains("--stage-context", StringComparer.Ordinal))
{
    var definition = TodoGraph.Domain.Processes.Process.Create("Stage context", "First instructions");
    definition.SetOpenCodeProfile("openai/gpt-6-sol", "Base", null);
    var firstBlock = definition.Blocks[0];
    firstBlock.UpdateStageTitle(firstBlock.Stages[0].Id, "First");
    firstBlock.AddStage("Second", "Second instructions");
    var lastBlock = definition.AddBlock("Third instructions");
    lastBlock.UpdateStageTitle(lastBlock.Stages[0].Id, "Third");
    var project = Project.Create("Stage context", Path.GetFullPath(Path.GetTempPath()));
    var task = project.CreateTask("Stage context", []);
    task.StartProcess(definition);
    var run = task.CurrentProcessRun!;
    definition.Blocks[0].UpdateStageTitle(firstBlock.Stages[0].Id, "Changed after start");
    definition.ReorderBlocks([lastBlock.Id, firstBlock.Id]);
    for (var index = 0; index < 3; index++)
    {
        var dto = ProcessRunDto.From(task.Id, task, run);
        if (!dto.Stages.Select(stage => stage.Title).SequenceEqual(["First", "Second", "Third"]) ||
            !dto.Stages.Select(stage => stage.Position).SequenceEqual(["1.1", "1.2", "2.1"]) ||
            dto.CurrentStageId != dto.Stages[index].StageId)
            throw new InvalidOperationException("Stage context did not preserve the run's original ordered snapshot across block boundaries.");
        if (index == 1)
        {
            run.BlockCurrentStage("Retry test");
            run.RetryBlockedStage();
            var retried = ProcessRunDto.From(task.Id, task, run);
            if (retried.Stages.Count != 3 || retried.CurrentStageId != dto.CurrentStageId ||
                retried.StageExecutions.Last().StageTitle != "Second")
                throw new InvalidOperationException("A retry changed the Stage context or lost its title.");
        }
        task.CompleteCurrentProcessStage(new ProcessStageResult($"Task stage {index}", null, null, "done", null));
    }
    if (ProcessRunDto.From(task.Id, task, run).CurrentStageId is not null)
        throw new InvalidOperationException("A completed run still has a current Stage.");

    var legacyTask = project.CreateTask("Legacy caption", []);
    legacyTask.StartProcess(definition);
    var original = legacyTask.CurrentProcessRun!;
    var instructions = "Saved legacy caption\nOriginal instructions, not today's catalog";
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { model = "openai/gpt-6-sol", basePrompt = "Base", instructions, backwardLink = (object?)null });
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    var legacyStage = ProcessStageSnapshot.Rehydrate(hash, "openai/gpt-6-sol", "Base", instructions, null);
    var originalBlock = original.Snapshot.Blocks[0];
    var legacySnapshot = ProcessSnapshot.Rehydrate(original.Snapshot.ProcessId, original.Snapshot.Name,
        [ProcessBlockSnapshot.Rehydrate(originalBlock.BlockId, 0, [new ProcessStageSnapshotReference(original.CurrentStageId!.Value, hash, 0)])],
        [legacyStage]);
    var legacyRun = ProcessRun.Rehydrate(original.Id, legacySnapshot, original.Status, original.CurrentBlockId, original.CurrentStageId,
        null, null, null, original.BackwardLinkRepeatCounts, original.TaskLog, original.StageExecutions, original.CurrentStageExecutionId);
    var legacyDto = ProcessRunDto.From(legacyTask.Id, legacyTask, legacyRun);
    if (legacyDto.Stages.Single().Title != "Saved legacy caption" || legacyDto.StageExecutions.Single().StageTitle != "Saved legacy caption")
        throw new InvalidOperationException("An unnamed legacy Stage did not get its caption from its saved instructions.");
    Console.WriteLine("PASS: Stage summaries preserve snapshot names/order, traverse blocks, survive retries, clear current on completion, and label legacy snapshots from their own instructions.");
    return;
}

if (args.Contains("--recover-blocked", StringComparer.Ordinal))
{
    var process = TodoGraph.Domain.Processes.Process.Create("Resume smoke", "Stage instructions");
    process.SetOpenCodeProfile("openai/gpt-6-sol", "Base instructions", null);
    var project = Project.Create("Resume smoke", Path.GetFullPath(Path.GetTempPath()));
    var task = project.CreateTask("TRAVELLINE-001 resume", []);
    task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    var execution = run.CurrentStageExecution!;
    run.SetOpenCodeChat(execution.Id, "ses_wait", "http://127.0.0.1:4096/session/ses_wait");
    foreach (var error in new[] { ProcessRun.OpenCodeStageRequestTimedOutError, ProcessRun.OpenCodeStagePromptIncompleteError, ProcessRun.OpenCodeStageExecutionFailedError,
        ProcessRun.OpenCodeStageIdleWithoutResultError, ProcessRun.OpenCodeStageConnectionUnavailableError })
    {
        run.BlockCurrentStage(error);
        if (run.ResumeBlockedStageForOpenCodeWait("ses_previous") ||
            !run.ResumeBlockedStageForOpenCodeWait("ses_wait") ||
            run.Status != ProcessRunStatus.Running ||
            run.Error is not null ||
            run.CurrentStageExecutionId != execution.Id ||
            run.ResumeBlockedStageForOpenCodeWait("ses_wait"))
            throw new InvalidOperationException("A waiting Stage was not safely resumed on its original execution.");
    }

    Console.WriteLine("PASS: an OpenCode-wait timeout resumes only the matching current StageExecution and does not create a retry.");
    return;
}

if (args.Contains("--live", StringComparer.Ordinal))
{
    using var liveHttpClient = new HttpClient();
    var liveClient = new OpenCodeSessionClient(liveHttpClient, Options.Create(new OpenCodeServerOptions()));
    var liveDatabasePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "todo-graph-v2",
        "todo-graph.db");
    var liveConnectionString = new SqliteConnectionStringBuilder
    {
        DataSource = liveDatabasePath,
        Mode = SqliteOpenMode.ReadOnly,
    }.ToString();
    var liveDbOptions = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(liveConnectionString).Options;
    await using var liveDb = new TodoGraphDbContext(liveDbOptions);
    var directories = await new EfProjectRepository(liveDb).ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken.None);
    var currentLinks = await new EfProcessRunRepository(liveDb).ListCurrentStageSessionTaskLinksAsync(CancellationToken.None);
    var currentSessionIds = currentLinks.Select(link => link.SessionId).ToHashSet(StringComparer.Ordinal);
    var openCodeItems = await liveClient.ListPendingInboxItemsAsync(directories, CancellationToken.None);
    var liveItems = openCodeItems.Where(item => currentSessionIds.Contains(item.SessionId)).ToArray();
    foreach (var link in currentLinks)
        Console.WriteLine($"CURRENT SESSION {link.SessionId} task={link.ProjectTaskId} run={link.ProcessRunId} title={link.TaskTitle}");
    foreach (var item in liveItems)
        Console.WriteLine($"LIVE CURRENT REQUEST kind={item.Kind} id={item.Id} session={item.SessionId} directory={item.ProjectDirectory}");
    if (!liveItems.Any(item => item.Id == "que_1b0ccfa70001YfvPmPnopQ4Yjd" && item.SessionId == "ses_e4f358a7dffeT0d8oq3sGLNLSm") ||
        liveItems.Any(item => item.SessionId == "ses_e4f45883effegxfjf7IVUnTHaF"))
        throw new InvalidOperationException("The active Stage Question was not linked to the current StageExecution or a previous Stage session was included.");
    Console.WriteLine("PASS: the current Stage Question is linked to the active ProcessRun; the previous Stage session is excluded.");
    return;
}

if (args.Contains("--wait-no-timeout", StringComparer.Ordinal) || args.Contains("--permission-no-timeout", StringComparer.Ordinal) || args.Contains("--final-error", StringComparer.Ordinal))
{
    var executionId = Guid.NewGuid();
    var permissionWait = args.Contains("--permission-no-timeout", StringComparer.Ordinal);
    var finalError = args.Contains("--final-error", StringComparer.Ordinal);
    var waitTransport = new WaitingOpenCodeTransport(OpenCodeSessionClient.InitialStagePromptMessageId(executionId), permissionWait, finalError);
    using var waitHttpClient = new HttpClient(waitTransport);
    var waitClient = new OpenCodeSessionClient(waitHttpClient, Options.Create(new OpenCodeServerOptions { RequestTimeoutSeconds = 1 }));
    ProcessStageResult result;
    try
    {
        result = await waitClient.PromptStageAsync(
        "ses_wait",
        "C:\\projects\\demo",
        executionId,
        "openai/gpt-6-sol",
        null,
        "base prompt",
        "stage prompt",
        "",
        null,
        CancellationToken.None);
    }
    catch (OpenCodeStagePromptIncompleteException) when (finalError)
    {
        Console.WriteLine("PASS: a genuine final OpenCode error is still reported after intermediate tool calls.");
        return;
    }
    if (finalError) throw new InvalidOperationException("A genuine final error was silently ignored.");
    if (result.Conclusion != "done" || waitTransport.PendingQuestionChecks < 2 || waitTransport.AsyncPromptCount != 2)
        throw new InvalidOperationException("A pending Question did not pause the Stage timeout or the Stage prompt was duplicated.");
    Console.WriteLine($"PASS: a {(permissionWait ? "Permission" : "Question")} pending beyond the one-second timeout, after completed intermediate tool steps, resumes to the original Stage result without duplicating its prompt.");
    return;
}

await InboxDirectoryChecks.RunAsync();
var transport = new FakeOpenCodeTransport();
using var httpClient = new HttpClient(transport);
var client = new OpenCodeSessionClient(httpClient, Options.Create(new OpenCodeServerOptions()));

var projectRepository = new FakeProjectRepository(["C:\\projects\\service-management", "C:\\projects\\sm-34755"]);
var processRunRepository = new FakeProcessRunRepository([
    new OpenCodeSessionTaskLink("ses_permission", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Permission task", "TRAVELLINE-1"),
    new OpenCodeSessionTaskLink("ses_question", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Question task", "TRAVELLINE-2"),
    new OpenCodeSessionTaskLink("ses_worktree", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Worktree task", "TRAVELLINE-3"),
]);
var fakeInboxState = new OpenCodeInboxState();
var replyStore = new FakeInboxReplyRepository();
var coordinator = new OpenCodeInboxCoordinator(client, projectRepository, processRunRepository, fakeInboxState, replyStore, []);
var items = await coordinator.RefreshAsync(CancellationToken.None, fromEventStream: false);
if (items.Count != 4) throw new InvalidOperationException($"Expected requests from all four sessions, got {items.Count}.");
if (items.Single(item => item.Id == "que_previous").ProjectTaskId is not null)
    throw new InvalidOperationException("An unlinked session was falsely attributed to the current Stage.");
var permission = items.Single(item => item.Kind == "Permission");
if (permission.Permission?.Permission != "external_directory" ||
    permission.Permission.Patterns.Single() != "C:\\projects\\service-management" ||
    permission.SessionTitle != "TRAVELLINE-34759 Review" ||
    permission.ProjectDirectory != "C:\\projects\\service-management" ||
    permission.ProjectId is null || permission.ProjectTaskId is null || permission.TaskNumber != "TRAVELLINE-1")
    throw new InvalidOperationException("Permission details or session context were not mapped correctly.");

var question = items.Single(item => item.Id == "que_decisions");
if (question.Question?.Questions.Length != 2 ||
    question.Question.Questions[0].Custom ||
    !question.Question.Questions[1].Multiple ||
    !question.Question.Questions[1].Custom)
    throw new InvalidOperationException("Question options or multi/custom boundaries were not preserved.");
var worktreeQuestion = items.Single(item => item.Id == "que_worktree");
if (worktreeQuestion.ProjectDirectory != "C:\\projects\\sm-34755")
    throw new InvalidOperationException("The Inbox did not query the OpenCode project worktree as well as its repository root.");

await client.ReplyToPermissionAsync("per_access", "C:\\projects\\service-management", "always", CancellationToken.None);
await client.ReplyToQuestionAsync("que_decisions", "C:\\projects\\service-management", [
    ["После всех шагов"],
    ["Показывать на странице", "Введите свой ответ: C:\\projects\\notes"],
], CancellationToken.None);
await client.RejectQuestionAsync("que_reject", "C:\\projects\\service-management", CancellationToken.None);

var eventTypes = new List<string>();
await foreach (var eventType in client.ListenForInboxEventsAsync(CancellationToken.None)) eventTypes.Add(eventType);
if (!eventTypes.SequenceEqual(["server.connected", "question.asked", "question.replied"]))
    throw new InvalidOperationException("OpenCode global SSE envelopes were not unwrapped into event types.");

var replyRequests = transport.Requests.Where(request => request.Method == HttpMethod.Post).ToArray();
if (replyRequests.Length != 3 ||
    new Uri(replyRequests[0].Uri).AbsolutePath != "/permission/per_access/reply" ||
    !replyRequests[0].Body!.Contains("\"reply\":\"always\"", StringComparison.Ordinal) ||
    !Uri.UnescapeDataString(new Uri(replyRequests[0].Uri).Query).Contains("C:\\projects\\service-management", StringComparison.Ordinal) ||
    new Uri(replyRequests[1].Uri).AbsolutePath != "/question/que_decisions/reply" ||
    new Uri(replyRequests[2].Uri).AbsolutePath != "/question/que_reject/reject" ||
    replyRequests[2].Body is not null)
    throw new InvalidOperationException("The permission/question replies did not preserve their OpenCode contracts.");
using (var replyDocument = JsonDocument.Parse(replyRequests[1].Body!))
{
    var answers = replyDocument.RootElement.GetProperty("answers");
    if (answers.GetArrayLength() != 2 ||
        answers[0][0].GetString() != "После всех шагов" ||
        answers[1].GetArrayLength() != 2 ||
        answers[1][1].GetString() != "Введите свой ответ: C:\\projects\\notes")
        throw new InvalidOperationException("Question answers were not submitted in their original order.");
}

Console.WriteLine("PASS: Inbox maps permission and multi-question requests, session context, permission choices, ordered answers, and rejection to OpenCode HTTP calls.");

transport.Requests.Clear();
using var portReservation = new TcpListener(IPAddress.Loopback, 0);
portReservation.Start();
var apiPort = ((IPEndPoint)portReservation.LocalEndpoint).Port;
portReservation.Stop();
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls($"http://127.0.0.1:{apiPort}");
builder.Services.AddSingleton<IOpenCodeSessionClient>(client);
builder.Services.AddSingleton<IProjectRepository>(projectRepository);
builder.Services.AddSingleton<IProcessRunRepository>(processRunRepository);
builder.Services.AddSingleton(fakeInboxState);
builder.Services.AddSingleton<IInboxReplyRepository>(replyStore);
builder.Services.AddScoped<OpenCodeInboxCoordinator>();
await using var app = builder.Build();
app.MapInboxEndpoints();
await app.StartAsync();
try
{
    using var apiCaller = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
    var inboxResponse = await apiCaller.GetAsync("/api/inbox");
    if (inboxResponse.StatusCode != HttpStatusCode.OK)
        throw new InvalidOperationException($"Inbox API returned {(int)inboxResponse.StatusCode}.");
    using var inboxDocument = JsonDocument.Parse(await inboxResponse.Content.ReadAsStringAsync());
    if (inboxDocument.RootElement.GetArrayLength() != 4)
        throw new InvalidOperationException("Inbox API did not combine pending permissions and questions.");

    var replyResponse = await apiCaller.PostAsJsonAsync("/api/inbox/permissions/per_access/reply", new { reply = "once" });
    var invalidResponse = await apiCaller.PostAsJsonAsync("/api/inbox/permissions/per_access/reply", new { reply = "allow" });
    var staleResponse = await apiCaller.PostAsJsonAsync("/api/inbox/permissions/per_stale/reply", new { reply = "reject" });
    transport.Unavailable = true;
    var unavailableResponse = await apiCaller.GetAsync("/api/inbox");
    if (replyResponse.StatusCode != HttpStatusCode.OK ||
        invalidResponse.StatusCode != HttpStatusCode.BadRequest ||
        staleResponse.StatusCode != HttpStatusCode.Conflict ||
        unavailableResponse.StatusCode != HttpStatusCode.ServiceUnavailable)
        throw new InvalidOperationException("Inbox API response statuses did not distinguish success, invalid choice, stale request, and unavailable OpenCode.");
    Console.WriteLine("PASS: Inbox HTTP endpoints return 200 for pending items/replies, 400 for invalid choices, 409 for stale requests, and 503 when OpenCode is unavailable.");
}
finally
{
    await app.StopAsync();
}

sealed class FakeOpenCodeTransport : HttpMessageHandler
{
    public List<CapturedRequest> Requests { get; } = [];
    public bool Unavailable { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unavailable) throw new HttpRequestException("Fake OpenCode server unavailable.");
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new CapturedRequest(request.Method, request.RequestUri!.ToString(), body));
        if (request.RequestUri.AbsolutePath == "/permission/per_stale/reply")
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        var responseBody = request.RequestUri.AbsolutePath switch
        {
            "/project" => """[{"id":"global","worktree":"/","sandboxes":[]},{"id":"service-management","worktree":"C:\\projects\\service-management","sandboxes":["C:\\projects\\sm-34755"]}]""",
            "/permission" when request.RequestUri.Query.Contains("sm-34755", StringComparison.OrdinalIgnoreCase) => "[]",
            "/permission" => """[{"id":"per_access","sessionID":"ses_permission","permission":"external_directory","patterns":["C:\\projects\\service-management"],"metadata":{"path":"C:\\projects\\service-management"},"always":["C:\\projects\\service-management/**"],"tool":{"messageID":"msg_permission","callID":"call_permission"}}]""",
            "/question" when request.RequestUri.Query.Contains("sm-34755", StringComparison.OrdinalIgnoreCase) => """[{"id":"que_worktree","sessionID":"ses_worktree","questions":[{"question":"Review worktree change?","header":"Worktree","options":[{"label":"Yes","description":"Continue."}],"multiple":false,"custom":false}]}]""",
            "/question" => """[{"id":"que_decisions","sessionID":"ses_question","questions":[{"question":"When should the service be created?","header":"Timing","options":[{"label":"After all steps","description":"Save existing sale and booking setup."}],"multiple":false,"custom":false},{"question":"Which pages should be shown?","header":"Pages","options":[{"label":"Booking page","description":"Show booking."}],"multiple":true}]},{"id":"que_previous","sessionID":"ses_previous","questions":[{"question":"Old stage request","header":"Old stage","options":[{"label":"Ignore","description":"Previous StageExecution."}],"multiple":false,"custom":false}]}]""",
            "/session/ses_permission" => """{"id":"ses_permission","title":"TRAVELLINE-34759 Review","directory":"C:\\projects\\service-management"}""",
            "/session/ses_question" => """{"id":"ses_question","title":"Clarification","directory":"C:\\projects\\service-management"}""",
            "/session/ses_previous" => """{"id":"ses_previous","title":"Previous Stage","directory":"C:\\projects\\service-management"}""",
            "/session/ses_worktree" => """{"id":"ses_worktree","title":"Worktree question","directory":"C:\\projects\\sm-34755"}""",
            "/global/event" => "data: {\"payload\":{\"type\":\"server.connected\",\"properties\":{}}}\n\ndata: {\"payload\":{\"type\":\"question.asked\",\"properties\":{}}}\n\ndata: {\"payload\":{\"type\":\"question.replied\",\"properties\":{}}}\n\n",
            _ when request.Method == HttpMethod.Post => "true",
            _ => throw new InvalidOperationException($"Unexpected OpenCode request: {request.Method} {request.RequestUri}")
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
        };
    }
}

sealed class FakeProjectRepository(IReadOnlyList<string> directories) : IProjectRepository
{
    public Task AddAsync(Project project, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Project>>([]);
    public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken cancellationToken) => Task.FromResult(directories);
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<Project?>(null);
    public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProjectTask>?>(null);
    public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

sealed class FakeProcessRunRepository(IReadOnlyList<OpenCodeSessionTaskLink> links) : IProcessRunRepository
{
    public Task<IReadOnlyList<ProcessInboxEntry>> ListInboxEntriesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProcessInboxEntry>>([]);
    public Task<ProcessRun?> GetForProjectTaskAsync(Guid projectTaskId, CancellationToken cancellationToken) => Task.FromResult<ProcessRun?>(null);
    public Task<IReadOnlyList<ProcessRun>> ListSupersededAsync(Guid projectTaskId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ProcessRun>>([]);
    public Task ReplaceAsync(Guid projectTaskId, Guid expectedRunId, ProcessRun replacement, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task ClearDeletedOpenCodeChatAsync(Guid completedRunId, Guid executionId, string sessionId, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<IReadOnlyList<OpenCodeSessionTaskLink>> ListCurrentStageSessionTaskLinksAsync(CancellationToken cancellationToken) => Task.FromResult(links);
    public Task<bool> ResumeBlockedStageForOpenCodeWaitAsync(Guid projectTaskId, string sessionId, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task StartStageProcessingAsync(Guid projectTaskId, Guid executionId, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SetOpenCodeWaitingAsync(Guid projectTaskId, string sessionId, bool waiting, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SaveAsync(Guid projectTaskId, ProcessRun processRun, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SaveResumedAsync(Guid projectTaskId, ProcessRun processRun, int expectedStopLogSequence, CancellationToken cancellationToken) => throw new NotSupportedException();
}

sealed class WaitingOpenCodeTransport(string promptMessageId, bool permissionWait, bool finalError) : HttpMessageHandler
{
    private DateTimeOffset? promptStartedAt;
    public int PendingQuestionChecks { get; private set; }
    public int AsyncPromptCount { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/session/status") return Json("{}");
        if (request.Method == HttpMethod.Post && path == "/session/ses_wait/prompt_async")
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            promptMessageId = body.RootElement.GetProperty("messageID").GetString()!;
            AsyncPromptCount++;
            promptStartedAt = DateTimeOffset.UtcNow;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var elapsed = promptStartedAt is null ? TimeSpan.Zero : DateTimeOffset.UtcNow - promptStartedAt.Value;
        if (request.Method == HttpMethod.Get && path == "/session/ses_wait/message")
        {
            if (promptStartedAt is null) return Json("[]");
            var messages = new List<object>
            {
                new { info = new { id = promptMessageId, role = "user" }, parts = Array.Empty<object>() },
                new { info = new { id = "msg_tool", role = "assistant", parentID = promptMessageId, finish = "tool-calls", time = new { completed = 1 } }, parts = new object[] { new { type = "text", text = "Checking the project before asking for input." }, new { type = "tool", tool = "read", state = new { status = "completed" } } } },
            };
            if (elapsed < TimeSpan.FromSeconds(2.5))
                messages.Add(new { info = new { id = "msg_wait", role = "assistant", parentID = promptMessageId }, parts = new[] { new { type = "tool", tool = permissionWait ? "bash" : "question", state = new { status = "running" } } } });
            else if (finalError)
                messages.Add(new { info = new { id = "msg_error", role = "assistant", parentID = promptMessageId, error = new { name = "APIError" } }, parts = Array.Empty<object>() });
            else
                messages.Add(new { info = new { id = "msg_done", role = "assistant", parentID = promptMessageId, finish = "stop", time = new { completed = 2 } }, parts = new[] { new { type = "text", text = "{\"title\":null,\"description\":null,\"userPrompt\":null,\"conclusion\":\"done\",\"repeatReason\":null,\"taskNumber\":null,\"parentBranch\":null}" } } });
            return Json(JsonSerializer.Serialize(messages));
        }
        if (request.Method == HttpMethod.Get && path == "/permission")
        {
            if (!permissionWait) return Json("[]");
            PendingQuestionChecks++;
            return Json(elapsed < TimeSpan.FromSeconds(2.5)
                ? "[{\"id\":\"per_wait\",\"sessionID\":\"ses_wait\",\"permission\":\"external_directory\",\"patterns\":[\"C:\\\\projects\"],\"metadata\":{},\"always\":[],\"tool\":{\"messageID\":\"msg_wait\",\"callID\":\"call_wait\"}}]"
                : "[]");
        }
        if (request.Method == HttpMethod.Get && path == "/question")
        {
            PendingQuestionChecks++;
            return Json(elapsed < TimeSpan.FromSeconds(2.5)
                ? "[{\"id\":\"que_wait\",\"sessionID\":\"ses_wait\",\"questions\":[{\"question\":\"Continue?\",\"header\":\"Confirm\",\"options\":[{\"label\":\"Yes\",\"description\":\"Continue\"}]}]}]"
                : "[]");
        }
        throw new InvalidOperationException($"Unexpected wait test request: {request.Method} {request.RequestUri}");
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}

sealed record CapturedRequest(HttpMethod Method, string Uri, string? Body);

sealed class FakeInboxReplyRepository : IInboxReplyRepository
{
    private readonly Dictionary<InboxRequestIdentity, InboxRequestReply> replies = [];
    public Task RecordAsync(InboxRequestReply reply, CancellationToken cancellationToken) { replies.TryAdd(reply.Request, reply); return Task.CompletedTask; }
    public Task<InboxRequestReply?> FindAsync(InboxRequestIdentity request, CancellationToken cancellationToken) => Task.FromResult(replies.GetValueOrDefault(request));
}
