using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

var root = Directory.CreateDirectory(Path.Combine(args[0], $"legacy-repeat-{Guid.NewGuid():N}")).FullName;
try
{
    await using var services = new ServiceCollection().AddLogging().AddTodoGraphApplication()
        .AddTodoGraphInfrastructure(Path.Combine(root, "repeat.db")).AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
    var transport = new RepeatTransport(root);
    using var http = new HttpClient(transport);
    var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
    var project = Project.Create("Legacy repeat protocol", root);
    var tasks = new Dictionary<string, ProjectTask>();
    var definitions = new List<Definition>();
    foreach (var scenario in new[] { "approved", "rejected", "cached-approved", "review-loop" })
    {
        var definition = Definition.Create(scenario, "Follow the current Stage and actual user evidence.");
        definition.SetOpenCodeProfile("test/model", "A backward link is optional; respect the specific Stage trigger.", null);
        var block = definition.Blocks[0];
        if (scenario == "review-loop")
        {
            block.UpdateStageTitle(block.Stages[0].Id, "Review fixture");
            var commit = block.AddStage("Commit fixture", "After an actual commit, request another review cycle; if the review is merged, finish without repeating.");
            block.SetBackwardLink(commit.Id, block.Stages[0].Id, 2);
        }
        else
        {
            block.UpdateStageTitle(block.Stages[0].Id, "Clarification fixture");
            var scope = block.AddStage("Scope fixture", "Repeat clarification only if the user rejected scope or questions remain. If approved and complete, continue to development.");
            block.AddStage("Development fixture", "Reach implementation only after scope is complete.");
            block.SetBackwardLink(scope.Id, block.Stages[0].Id, 2);
        }
        var task = project.CreateTask(scenario, []);
        task.StartProcess(definition);
        if (scenario == "cached-approved")
        {
            task.CompleteCurrentProcessStage(new(null, null, "Approve scope", "Need actual approval", null));
            task.SubmitProcessUserResponse("approved revised scope");
            task.CompleteCurrentProcessStage(new(null, null, null, "Requirements approved", null));
            var execution = task.CurrentProcessRun!.CurrentStageExecution!;
            task.CurrentProcessRun.SetOpenCodeChat(execution.Id, "ses_cached", "http://localhost:4096/session/ses_cached");
            transport.SeedOldContext(execution.Id, execution.StageId);
        }
        tasks[scenario] = task; definitions.Add(definition);
    }
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        foreach (var definition in definitions) await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        foreach (var task in tasks.Values) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None);
    }
    using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
        services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(CancellationToken.None);
    try
    {
        foreach (var scenario in new[] { "approved", "rejected" })
        {
            await Until(scenario, ProcessRunStatus.WaitingForUser);
            var question = await Read(scenario);
            Check(question.TaskLog.Last(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment).Text.Contains("Переход: ожидание ответа пользователя"),
                "A real human wait was not logged as a wait.");
            await Respond(scenario, scenario == "approved" ? "approved revised scope" : "reject scope; clarify the missing requirement");
        }
        await Until("rejected", ProcessRunStatus.WaitingForUser, minimumExecutions: 3);
        var rejected = await Read("rejected");
        Check(rejected.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.RepeatReason) == 1 &&
              rejected.TaskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment && entry.Text.Contains("запрошен повтор → «Clarification fixture»")),
            "A genuine scope rejection did not request/log exactly one backward repeat.");
        await Respond("rejected", "approved revised scope");
        foreach (var scenario in tasks.Keys) await Until(scenario, ProcessRunStatus.Completed);
        foreach (var scenario in new[] { "approved", "cached-approved" })
        {
            var run = await Read(scenario);
            Check(run.StageExecutions.Count == 3 && run.TaskLog.All(entry => entry.Kind != ProcessRunLogEntryKind.RepeatReason) &&
                  run.TaskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment && entry.Text.Contains("следующий этап → «Development fixture»")) &&
                  run.TaskLog.Last().Text.Contains("Переход: завершение процесса"), "Satisfied scope repeated or its actual continuation/finish was mislabeled.");
            Check(run.TaskLog.Where(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment).All(entry => entry.Text.Contains("Условие: отдельный критерий не задан")),
                "An unconfigured historical criterion was logged as blank.");
        }
        var review = await Read("review-loop");
        Check(review.StageExecutions.Count == 4 && review.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.RepeatReason) == 1 &&
              review.TaskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment && entry.Text.Contains("Пройдено: True") && entry.Text.Contains("запрошен повтор")),
            "A legitimate successful-commit/review repeat was forbidden or looped again after merge.");
        Check(transport.CorrectedCachedContext && transport.FreshBackwardContexts.All(text => !text.Contains("provide a repeatReason when completing without a userPrompt")),
            "The old unconditional instruction survived or a cached old context was not corrected by the current prompt.");
        Console.WriteLine("PASS: real worker/SQLite/session client advances satisfied legacy scope, preserves required rejection/review repeats, corrects an already-cached bad context without rewriting it, and logs actual wait/next/repeat/finish with honest missing-criterion text.");
    }
    finally { await worker.StopAsync(CancellationToken.None); }

    async Task<ProcessRun> Read(string scenario)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(tasks[scenario].Id, CancellationToken.None))!;
    }
    async Task Respond(string scenario, string text)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitUserResponseAsync(project.Id, tasks[scenario].Id, text, CancellationToken.None);
    }
    async Task Until(string scenario, ProcessRunStatus expected, int minimumExecutions = 1)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var run = await Read(scenario);
            Check(run.Status != ProcessRunStatus.Blocked, $"{scenario} blocked: {run.Error}");
            if (run.Status == expected && run.StageExecutions.Count >= minimumExecutions) return;
            if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"{scenario} did not reach {expected}.");
            await Task.Delay(30);
        }
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed class RepeatTransport(string root) : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, List<object>> messages = new();
    private readonly ConcurrentDictionary<string, string> contexts = new();
    public List<string> FreshBackwardContexts { get; } = [];
    public bool CorrectedCachedContext;
    public void SeedOldContext(Guid execution, Guid stage)
    {
        var text = $"TodoGraph Stage execution context\nCurrent refined task description: cached-approved\nStage: Scope fixture ({stage}); execution 1\nBackward repeat: target Stage old; provide a repeatReason when completing without a userPrompt, and null when waiting for user input.";
        contexts["ses_cached"] = text;
        messages["ses_cached"] = [new { info = new { id = OpenCodeSessionClient.TaskContextMessageId(execution), role = "user" }, parts = new[] { new { type = "text", text } } }];
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/session" && request.Method == HttpMethod.Get) return Json(Array.Empty<object>());
        if (path == "/session" && request.Method == HttpMethod.Post)
        {
            var id = "ses_" + Guid.NewGuid().ToString("N"); messages[id] = [];
            return Json(new { id, directory = root });
        }
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        var session = path.Split('/')[2];
        if (request.Method == HttpMethod.Patch) return Json(new { });
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) { lock (messages[session]) return Json(messages[session].ToArray()); }
        if (request.Method == HttpMethod.Post && (path.EndsWith("/message") || path.EndsWith("/prompt_async")))
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var payload = document.RootElement.Clone();
            var id = payload.GetProperty("messageID").GetString()!;
            var text = payload.GetProperty("parts")[0].GetProperty("text").GetString()!;
            lock (messages[session]) messages[session].Add(new { info = new { id, role = "user" }, parts = payload.GetProperty("parts") });
            if (text.StartsWith("TodoGraph Stage execution context"))
            {
                contexts[session] = text;
                if (text.Contains("Backward repeat: OPTIONAL")) FreshBackwardContexts.Add(text);
            }
            if (path.EndsWith("/prompt_async"))
            {
                var context = contexts[session];
                var title = Regex.Match(context, @"Stage: (.+) \([0-9a-f-]+\); execution").Groups[1].Value;
                var allText = context + "\n" + string.Join('\n', messages[session].Select(item => JsonSerializer.Serialize(item)));
                var result = new ProcessStageResult(null, null, null, "Current Stage work complete", null) { Decision = new(true, "Current evidence checked", null) };
                if (title == "Clarification fixture" && !allText.Contains("User comment:"))
                    result = result with { UserPrompt = "Confirm or reject the scope", Decision = new(false, "Human answer is required", null) };
                if (title == "Scope fixture")
                {
                    if (!text.Contains("Current backward-link rule")) result = result with { RepeatReason = "The old host context requires a repeat when no question is needed" };
                    else if (context.Contains("rejected") && !allText.Contains("approved revised scope"))
                        result = result with { RepeatReason = "The user rejected the scope; clarify the missing requirement", Decision = new(false, "Actual user disagreement", null) };
                    if (session == "ses_cached") CorrectedCachedContext = text.Contains("Current backward-link rule") && contexts[session].Contains("provide a repeatReason when completing without a userPrompt");
                }
                if (title == "Review fixture") result = result with { Conclusion = context.Contains("Need the next review cycle") ? "Review reported merged" : "One review comment fixed" };
                if (title == "Commit fixture" && !context.Contains("Review reported merged"))
                    result = result with { Conclusion = "Local commit complete", RepeatReason = "Need the next review cycle" };
                lock (messages[session]) messages[session].Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
                    parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)) } } });
            }
            return Json(new { });
        }
        throw new InvalidOperationException($"Unexpected legacy fixture call: {request.Method} {path}");
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
