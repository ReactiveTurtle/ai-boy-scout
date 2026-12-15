using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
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

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "ui-acceptance-order", Guid.NewGuid().ToString("N")))).FullName;
if (args.Length == 2 && args[0] == "--check-catalog")
{
    var source = await File.ReadAllTextAsync(args[1]);
    var proposed = ProcessTextCodec.Read(source);
    proposed.ValidateBudget();
    Check(ProcessTextCodec.Write(proposed) == source, "Prepared source is not canonical/lossless.");
    var proposedGate = proposed.Blocks.SelectMany(b => b.Stages).Single(s => s.Title == "Согласование результата и следующего шага: UI");
    Check(proposedGate.Instructions.Contains("A technical-only return does not reopen") &&
        proposedGate.Instructions.Contains("Agree only its exact scope through configured approval, then implement") &&
        proposedGate.CompletionCriteria!.Contains("applicable acceptance of unchanged content remains valid"),
        "Prepared catalog loses technical-return purpose or existing product acceptance.");
    Console.WriteLine("PASS: prepared catalog parses, round-trips and meets the unchanged 27 KB instruction budget.");
}
else if (args.Length != 0) throw new ArgumentException("Usage: [--check-catalog path]");
var template = ProcessTemplateLoader.CreateEditable();
var gate = template.Blocks.Single().Stages.Single(stage => stage.Title == "Согласование результата и следующего шага: UI");
var commit = template.Blocks.Single().Stages.Single(stage => stage.Title == "Локальный коммит после UI");
Check(gate.Instructions.Contains("сначала повтори затронутый согласованный сценарий") &&
    gate.Instructions.Contains("не выбирай commit") && gate.Instructions.Contains("ещё не реализованной доработки") &&
    gate.Instructions.Contains("разрешение запроси отдельно через question") &&
    gate.Instructions.Contains("ранее записанное применимое approve не повторяй"), "Template lost UI order, proposal exception or separate permission channel.");
Check(gate.Instructions.Contains("Технический возврат для адаптации тестов/хранения не открывает приёмку неизменённого UI заново") &&
    gate.Instructions.Contains("согласуй только этот остаток и выбери implement"), "Template reopens product acceptance instead of handling the technical return.");
Check(commit.Instructions.Contains("это не отменяет обязательного текущего показа") &&
    gate.CompletionCriteria!.Contains("до согласования результата и перехода к коммиту"), "Commit/criteria bypass the current demonstration.");
Check(gate.Workflow!.RequiresApproval == true && gate.Workflow.Actions.Select(action => action.Id).SequenceEqual(["approve", "revise"]),
    "Configured Stage approvals changed.");
// Restrict the fixture to this actual gate. No business application, real model or browser is started.
var definition = TodoGraph.Domain.Processes.Process.Create("UI approval order", gate.Instructions);
definition.SetOpenCodeProfile("test/model", template.OpenCodePrompt!, null);
var block = definition.Blocks.Single();
block.UpdateStageTitle(block.Stages[0].Id, gate.Title!);
block.ConfigureStageBehavior(block.Stages[0].Id, gate.CompletionCriteria, new ProcessStageWorkflow(
    [new("finish", "Finish", null, true)], gate.Workflow.Fields, gate.Workflow.Actions, true));
var project = Project.Create("UI acceptance order fixture", root);
var task = project.CreateTask("Show WIDTH-03 before acceptance", []);
task.StartProcess(definition);
var executionId = task.CurrentProcessRun!.CurrentStageExecutionId!.Value;
task.CurrentProcessRun.SetOpenCodeChat(executionId, "ses_ui_order", "http://localhost:4096/session/ses_ui_order");
await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
    .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"))
    .AddSingleton<ProcessRunCancellation>().BuildServiceProvider();
await using (var scope = services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun, default);
}
using var transport = new CapturingTransport();
using var http = new HttpClient(transport);
var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
using var worker = new OpenCodeProcessRunWorker(services.GetRequiredService<IServiceScopeFactory>(), client,
    services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
await worker.StartAsync(default);
try
{
    var first = await WaitFor(ProcessRunStatus.WaitingForUser);
    Check(first.CurrentUserPrompt == CapturingTransport.PermissionQuestion, "Initial turn requests document approval instead of the missing permission.");
    await worker.StopAsync(default);
    await Change(run => { task.RestoreProcessRun(run); task.SubmitProcessUserResponse("Разрешаю один запуск ExtranetApi и ExtranetWeb для показа."); });
    using var resumed = NewWorker();
    await resumed.StartAsync(default);
    try
    {
        var second = await WaitFor(ProcessRunStatus.WaitingForUser, first.PendingInteractionId);
        Check(second.LastUserAction is null && second.CurrentStageExecutionId == executionId,
            "Operational permission became Stage approval or restarted the execution.");
        Check(second.CurrentUserPrompt == CapturingTransport.AcceptanceQuestion, "Demonstration did not precede the configured approval question.");
        await resumed.StopAsync(default);
        await Change(run => run.SubmitStageAction(executionId, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), []));
        using var approved = NewWorker();
        await approved.StartAsync(default);
        try
        {
            var completed = await WaitFor(ProcessRunStatus.Completed);
            Check(completed.StageExecutions.Last().Id == executionId && completed.StageExecutions.Last().OpenCodeChat!.SessionId == "ses_ui_order",
                "Approval changed the execution/chat.");
        }
        finally { await approved.StopAsync(default); }
    }
    finally { await resumed.StopAsync(default); }
    Check(transport.WorkCount == 3 && transport.ResultCount == 3, "Expected initial work, permission resume and approval resume with formatting.");
    await File.WriteAllTextAsync(Path.Combine(root, "outgoing-prompts.json"), JsonSerializer.Serialize(transport.Prompts, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine("PASS: actual worker initial/resumed work and formatting carry prerequisites-before-approval and explicit separate runtime permission instructions.");
    Console.WriteLine("PASS: SQLite state retains permission separately from Stage approval; same execution/chat; template current-show/proposal exception and future-E2E distinction.");
    Console.WriteLine("Controlled HTTP transport only: no live model, UI demonstration or Service Management runtime claimed. Evidence: " + root);
}
finally { await worker.StopAsync(default); }

OpenCodeProcessRunWorker NewWorker() => new(services.GetRequiredService<IServiceScopeFactory>(), client,
    services.GetRequiredService<ProcessRunCancellation>(), services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
async Task Change(Action<ProcessRun> change)
{
    await using var scope = services.CreateAsyncScope();
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(task.Id, default))!;
    change(run);
    await runs.SaveAsync(task.Id, run, default);
}
async Task<ProcessRun> WaitFor(ProcessRunStatus status, Guid? priorInteraction = null)
{
    var watch = Stopwatch.StartNew();
    while (true)
    {
        await using var scope = services.CreateAsyncScope();
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
        if (run.Status == status && (priorInteraction is null || run.PendingInteractionId != priorInteraction)) return run;
        if (run.Status == ProcessRunStatus.Blocked || watch.Elapsed > TimeSpan.FromSeconds(30))
            throw new InvalidOperationException($"Expected {status}, got {run.Status}: {run.Error}");
        await Task.Delay(30);
    }
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class CapturingTransport : HttpMessageHandler
{
    public const string PermissionQuestion = "Канал question недоступен в fixture. Разрешаете один запуск ExtranetApi и ExtranetWeb для показа? Ответьте явно, не кнопкой согласования документов.";
    public const string AcceptanceQuestion = "Сценарий и показ выполнены в контролируемом сценарии. Соответствует ли показанный результат ожиданиям? Согласуйте актуальный результат настроенным действием.";
    private readonly List<object> messages = [];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public List<JsonElement> Prompts { get; } = [];
    public int WorkCount;
    public int ResultCount;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path is "/permission" or "/question") return Json(Array.Empty<object>());
        if (path == "/session/status" || request.Method == HttpMethod.Patch) return Json(new { });
        if (path.EndsWith("/message") && request.Method == HttpMethod.Get) return Json(messages);
        if (request.Method != HttpMethod.Post || !(path.EndsWith("/message") || path.EndsWith("/prompt_async")))
            throw new InvalidOperationException("Unexpected operation: " + request.Method + " " + path);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var prompt = body.RootElement;
        var id = prompt.GetProperty("messageID").GetString()!;
        var text = prompt.GetProperty("parts")[0].GetProperty("text").GetString()!;
        messages.Add(new { info = new { id, role = "user" }, parts = Array.Empty<object>() });
        if (!path.EndsWith("/prompt_async")) return Json(new { });
        if (!text.Contains("First satisfy this Stage's required pre-approval work") ||
            !text.Contains("explicit allow/deny options and the exact scope/components") ||
            !text.Contains("do not repeat the same permission request through unchanged Stage approval buttons") ||
            !text.Contains("Formatting-only turns must not call tools or invent a grant") ||
            !text.Contains("A technical-only return does not require a new product demonstration or acceptance") ||
            !prompt.GetProperty("system").GetString()!.Contains("Later recorded demonstration/acceptance takes precedence"))
            throw new InvalidOperationException("Actual outgoing prompt lost prerequisite/permission order or formatting safety.");
        Prompts.Add(prompt.Clone());
        string answer;
        if (id.EndsWith("_work"))
        {
            WorkCount++;
            answer = "Controlled work turn " + WorkCount;
        }
        else
        {
            ResultCount++;
            answer = JsonSerializer.Serialize(new ProcessStageResult(null, null,
                WorkCount == 1 ? PermissionQuestion : WorkCount == 2 ? AcceptanceQuestion : null,
                "Scripted evidence only", null) { Decision = new(WorkCount == 3, "Scripted assessment", WorkCount == 3 ? "finish" : null) }, JsonOptions);
        }
        messages.Add(new { info = new { id = "answer_" + id, role = "assistant", parentID = id, finish = "stop", time = new { completed = 1 } },
            parts = new[] { new { type = "text", text = answer } } });
        return Json(new { });
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: JsonOptions) };
}
