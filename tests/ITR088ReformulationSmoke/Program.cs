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
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

var root = Path.Combine(args.Single(), $"reformulation-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "smoke.db"));
    builder.Services.AddSingleton<IGitWorktreeManager, GitWorktreeManager>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddSingleton<OpenCodeInboxState>();
    builder.Services.AddScoped<ProcessRunStopper>();
    IOpenCodeSessionClient? stopClient = null;
    builder.Services.AddSingleton<IOpenCodeSessionClient>(_ => stopClient ?? throw new InvalidOperationException("Smoke client not initialized."));
    await using var app = builder.Build();
    app.MapProcessRunEndpoints();
    var project = Project.Create("Smoke", root);
    var task = project.CreateTask("Original requirements, not a question", []);
    var process = TodoGraph.Domain.Processes.Process.Create("Clarification", "Ask concrete questions. Do not infer required approval.");
    process.SetOpenCodeProfile("openai/gpt-6-sol", "Legacy base prompt", null);
    task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    var execution = run.CurrentStageExecution!;
    ExpectRecoveryConflict(run);
    run.BlockCurrentStage("Blocked before a result");
    ExpectRecoveryConflict(run);
    // Restore this synthetic blocked state without creating a new execution.
    run = ProcessRun.Rehydrate(run.Id, run.Snapshot, ProcessRunStatus.Running, run.CurrentBlockId, run.CurrentStageId,
        null, null, null, run.BackwardLinkRepeatCounts, run.TaskLog, run.StageExecutions, run.CurrentStageExecutionId);
    task.RestoreProcessRun(run);
    run.SetOpenCodeChat(execution.Id, "ses_smoke", "http://127.0.0.1:4096/session/ses_smoke");
    task.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Which existing option?", "Need an option", null));
    task.SubmitProcessUserResponse("The already confirmed option");
    task.CompleteCurrentProcessStage(new ProcessStageResult("Confirmed title", "Confirmed requirements", task.InitialDescription, "Clarification complete", null));
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
    }
    var transport = new StageTransport(execution.Id);
    using var openCodeHttp = new HttpClient(transport);
    var openCode = new OpenCodeSessionClient(openCodeHttp, Options.Create(new OpenCodeServerOptions()));
    stopClient = openCode;
    await app.StartAsync();
    using var caller = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
    var response = await caller.PostAsJsonAsync($"{endpoint}/reformulate-request", new { });
    Check(response.StatusCode == HttpStatusCode.OK, "Reformulation endpoint failed.");
    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    Check(body.RootElement.GetProperty("status").GetString() == "Running" &&
          body.RootElement.GetProperty("pendingUserResponse").ValueKind == JsonValueKind.Null,
        "Recovery manufactured an answer or did not resume the Stage.");
    Check((await caller.PostAsJsonAsync($"{endpoint}/reformulate-request", new { })).StatusCode == HttpStatusCode.Conflict,
        "A running Stage accepted another recovery.");
    Check((await caller.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{task.Id}/process-run/reformulate-request", new { })).StatusCode == HttpStatusCode.NotFound,
        "A mismatched Project was not rejected.");
    var restored = await LoadRun();
    var recovery = restored.PendingUserPromptReformulation!;
    Check(recovery is not null && recovery.Text.Contains(task.InitialDescription) &&
          restored.CurrentStageExecutionId == execution.Id && restored.StageExecutions.Count == 1 &&
          restored.CurrentStageId == execution.StageId && restored.CurrentStageExecution!.OpenCodeChat!.SessionId == "ses_smoke" &&
          restored.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment) == 1 &&
          restored.TaskLog.Single(entry => entry.Kind == ProcessRunLogEntryKind.UserComment).Text == "The already confirmed option",
        "SQLite recovery lost the old request, prior answers, execution, or chat.");

    await RunWorkerUntil(ProcessRunStatus.WaitingForUser);
    restored = await LoadRun();
    Check(restored.CurrentUserPrompt == "Подтверди конкретное решение?" && restored.PendingUserPromptReformulation is null &&
          restored.CurrentStageExecutionId == execution.Id && restored.StageExecutions.Count == 1,
        "Worker did not replace the unclear request on the original execution.");
    var firstPrompt = transport.Prompts[0];
    Check(firstPrompt.GetProperty("messageID").GetString() == OpenCodeSessionClient.StageWorkMessageId(execution.Id, recovery!.Sequence),
        "Recovery did not use its persisted sequence as its deterministic message ID.");
    var workInstructions = firstPrompt.GetProperty("system").GetString()!;
    Check(workInstructions.StartsWith("Legacy base prompt") && !workInstructions.Contains("TodoGraph Stage result contract"),
        "Work prompt lost the legacy profile or exposed the result format in advance.");
    Check(workInstructions.Contains("call the OpenCode question tool") && workInstructions.Contains("custom:true") &&
          workInstructions.Contains("multiple:false") && workInstructions.Contains("multiple:true") &&
          workInstructions.Contains("wait for the actual tool reply") && workInstructions.Contains("not human approval"),
         "Work prompt did not require selectable questions, custom answers, and an actual human decision.");
    Check(workInstructions.Contains("standalone Telegram message") && workInstructions.Contains("INSIDE each question field") &&
          workInstructions.Contains("important exclusions") && workInstructions.Contains("scope and consequences") &&
          workInstructions.Contains("multi-question request must be understandable on its own"),
        "Work prompt did not require self-contained questions with explanation, scope and option consequences.");
    Check(workInstructions.Contains("Format the question field as readable Markdown") &&
          workInstructions.Contains("option descriptions short plain text"),
        "Work prompt did not require Markdown questions and plain selectable labels/descriptions.");
    using var questionExample = JsonDocument.Parse(workInstructions.Split("Example question tool arguments:")[1].Trim().Split('\n')[0]);
    var exampleQuestion = questionExample.RootElement.GetProperty("questions")[0].GetProperty("question").GetString()!;
    Check(exampleQuestion.Contains("**") && exampleQuestion.Contains("\n\n- "),
        "Question example did not contain real Markdown paragraphs and a list after JSON decoding.");
    var instructions = transport.Prompts[1].GetProperty("system").GetString()!;
    Check(instructions.Contains("Legacy base prompt") && instructions.Contains("This field is NOT the original user prompt") &&
          instructions.Contains("Use null when no human response is required") && instructions.Contains("do not infer consent"),
         "Outgoing common contract did not explain question/null/approval semantics for the legacy profile.");
    Check(!instructions.Contains("call the OpenCode question tool"), "Formatting-only prompt requested an interactive tool call.");
    // Fetch belongs to Stage work, never to the tool-free result-formatting turn.
    Check(workInstructions.Contains("exact git fetch command in the specified repository") &&
          workInstructions.Contains("naming the required remote and refs") &&
          workInstructions.Contains("Ask only for confirmation that it completed successfully") &&
          workInstructions.Contains("do not request command output, logs, screenshots") &&
          workInstructions.Contains("or copied SHA values") &&
          workInstructions.Contains("read the updated local remote-tracking refs") &&
          workInstructions.Contains("Confirmation does not itself"),
        "Work instructions must request fetch confirmation without output and retain local baseline verification.");
    Check(instructions.Contains("Make userPrompt self-contained") && instructions.Contains("standalone Telegram message") &&
          instructions.Contains("important exclusions"),
        "Final waiting question could rely on explanation outside the delivered userPrompt.");
    Check(instructions.Contains("Format userPrompt as readable Markdown") &&
          instructions.Contains("preserve valid JSON with escaped newlines"),
        "Result instructions did not require Markdown inside a valid JSON userPrompt string.");
    using var waitingExample = JsonDocument.Parse(instructions.Split("Example waiting for a decision:")[1]
        .Split("Example completing clarification")[0].Trim());
    var exampleUserPrompt = waitingExample.RootElement.GetProperty("userPrompt").GetString()!;
    Check(exampleUserPrompt.Contains("**") && exampleUserPrompt.Contains("\n\n- "),
        "Result example did not contain real Markdown paragraphs and a list after JSON decoding.");
    var prompt = firstPrompt.GetProperty("parts")[0].GetProperty("text").GetString()!;
    Check(prompt.Contains("NOT an answer") && prompt.Contains("NOT approval") && prompt.Contains(task.InitialDescription) &&
          prompt.Contains("Do not perform implementation"), "Recovery prompt did not distinguish reconsideration from consent.");

    // Re-reading the completed resume after a worker restart must not submit it twice.
    await openCode.PromptStageAsync("ses_smoke", root, execution.Id, "openai/gpt-6-sol", null, "Legacy base prompt", "unused",
        "", recovery.Sequence, CancellationToken.None);
    Check(transport.Prompts.Count == 2, "Recovery duplicated an already completed work/result turn.");

    // A second unclear request gets a fresh durable command, not a fabricated user answer.
    Check((await caller.PostAsJsonAsync($"{endpoint}/reformulate-request", new { })).IsSuccessStatusCode, "Repeated recovery failed.");
    var secondRecovery = (await LoadRun()).PendingUserPromptReformulation!;
    Check(secondRecovery.Sequence > recovery.Sequence, "Repeated recovery reused its old message identity.");
    await RunWorkerUntil(ProcessRunStatus.WaitingForUser);

    // The normal answer path still sends a real UserComment and can complete the Stage.
    transport.Complete = true;
    Check((await caller.PostAsJsonAsync($"{endpoint}/user-response", new { response = "Explicit approval" })).IsSuccessStatusCode,
        "Normal answer failed after recovery.");
    await RunWorkerUntil(ProcessRunStatus.Completed);
    restored = await LoadRun();
    Check(restored.CurrentUserPrompt is null && restored.PendingUserResponse is null && restored.PendingUserPromptReformulation is null &&
          restored.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment) == 2 &&
          restored.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserPromptReformulationRequested) == 2 &&
          transport.NoReplyTexts.Contains("User comment:\nExplicit approval"),
        "Completion lost the distinction between real answers and reformulation requests.");
    Check((await caller.PostAsJsonAsync($"{endpoint}/reformulate-request", new { })).StatusCode == HttpStatusCode.Conflict,
        "A completed Stage accepted recovery.");

    // No-question result after recovery can complete, with no fabricated answer at all.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repo = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await repo.GetByIdAsync(project.Id, CancellationToken.None))!;
        var noQuestionTask = savedProject.CreateTask("Second clarification", []);
        noQuestionTask.StartProcess(process);
        var noQuestionRun = noQuestionTask.CurrentProcessRun!;
        noQuestionRun.SetOpenCodeChat(noQuestionRun.CurrentStageExecutionId!.Value, "ses_no_question", "http://127.0.0.1:4096/session/ses_no_question");
        noQuestionTask.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Copied requirements", "Ready", null));
        noQuestionRun.RequestUserPromptReformulation();
        await repo.SaveChangesAsync(CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(noQuestionTask.Id, noQuestionRun, CancellationToken.None);
        task = noQuestionTask;
    }
    await RunWorkerUntil(ProcessRunStatus.Completed);
    Check(!(await LoadRun()).TaskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.UserComment),
        "No-question recovery manufactured a human answer.");
    await app.StopAsync();
    Console.WriteLine("PASS: HTTP/SQLite/worker recovery preserves Stage/chat/history, survives reconstruction, uses idempotent resume IDs, sends explicit contract and no-consent instructions, returns a concrete question, supports repeated recovery and real answers, and completes without inventing an answer.");

    async Task<ProcessRun> LoadRun()
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
    }

    async Task RunWorkerUntil(ProcessRunStatus status)
    {
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), openCode,
            new ProcessRunCancellation(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while ((await LoadRun()).Status != status)
            {
                var state = await LoadRun();
                Check(state.Status != ProcessRunStatus.Blocked, $"Worker blocked: {state.Error}");
                await Task.Delay(50, timeout.Token);
            }
        }
        finally { await worker.StopAsync(CancellationToken.None); }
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

static void ExpectRecoveryConflict(ProcessRun run)
{
    try { run.RequestUserPromptReformulation(); }
    catch (InvalidOperationException) { return; }
    throw new InvalidOperationException($"Recovery was accepted in state {run.Status}.");
}

sealed class StageTransport(Guid originalExecutionId) : HttpMessageHandler
{
    private readonly List<object> messages = [new { info = new { id = OpenCodeSessionClient.TaskContextMessageId(originalExecutionId), role = "user" }, parts = Array.Empty<object>() }];
    public List<JsonElement> Prompts { get; } = [];
    public List<string> NoReplyTexts { get; } = [];
    public bool Complete { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (request.Method == HttpMethod.Get && path == "/session/status") return Json(new { });
        if (request.Method == HttpMethod.Patch && path.StartsWith("/session/"))
            return Json(new { });
        if (request.Method == HttpMethod.Get && path.EndsWith("/message"))
            return Json(messages);
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            messages.Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (path.EndsWith("/message"))
                NoReplyTexts.Add(payload.GetProperty("parts")[0].GetProperty("text").GetString()!);
            else
            {
                Prompts.Add(payload);
                var result = new { title = (string?)null, description = "Confirmed requirements", userPrompt = Complete ? null : "Подтверди конкретное решение?", conclusion = "Reconsidered", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null };
                // Exercise both outgoing instruction contracts, even when the client can accept JSON directly from work.
                var text = payload.GetProperty("system").GetString()!.Contains("TodoGraph Stage result contract")
                    ? JsonSerializer.Serialize(result) : "Clarification considered; ready to format the existing outcome.";
                messages.Add(new { info = new { id = $"answer_{Prompts.Count}", role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {request.RequestUri}");
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
    };
}
