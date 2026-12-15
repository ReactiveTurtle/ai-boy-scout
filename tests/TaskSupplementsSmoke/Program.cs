using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "task-supplements", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web); json.Converters.Add(new JsonStringEnumConverter());
var native = DispatchProxy.Create<IOpenCodeSessionClient, Native>(); var wire = (Native)(object)native;
var agent = new Agent(); var chats = new Chats();
var observer = new ObservationTestAgent();
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddSingleton<TaskSupplementGate>().AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<TaskSupplementService>().AddSingleton<TaskSupplementCoordinator>();
builder.Services.AddSingleton<ITaskSupplementAgent>(agent).AddSingleton<IChatSessions>(chats).AddSingleton(native);
builder.Services.AddSingleton<TaskObservationGate>().AddSingleton<ITaskObservationAgent>(observer);
builder.Services.AddSingleton<TaskObservationCoordinator>().AddScoped<TaskObservationService>();
await using var app = builder.Build(); app.MapTaskSupplementEndpoints(); app.MapTaskObservationEndpoints();
Guid projectId, mainId, waitId, stoppedId, approvalId, observerBrowserId = Guid.Empty;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var migrations = db.Database.GetMigrations().ToArray();
    var sourceMigration = Array.FindIndex(migrations, id => id.EndsWith("_AddTaskSupplementSource", StringComparison.Ordinal));
    Check(sourceMigration > 0, "Source migration exists after the previous production schema");
    await db.GetService<IMigrator>().MigrateAsync(migrations[sourceMigration - 1]);
    var process = TodoGraph.Domain.Processes.Process.Create("Процесс дополнений", "Сохранить работу; для продолжения задать вопрос");
    process.SetOpenCodeProfile("fixture/model", "Не отвечать за человека", null);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    var approval = TodoGraph.Domain.Processes.Process.Create("Обязательное согласование", "Дождаться реального действия согласования");
    approval.SetOpenCodeProfile("fixture/model", "Не отвечать за человека", null);
    approval.Blocks[0].ConfigureStageBehavior(approval.Blocks[0].Stages[0].Id, "Пользователь явно согласовал результат",
        new ProcessStageWorkflow([new("finish", "Завершить после согласования", null, true)],
            [new("read", "Я проверил результат", StageInputKind.Checkbox, true)], [new("approve", "Согласовать результат", true)], true));
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(approval, default);
    var project = Project.Create("Изолированный проект дополнений", root); projectId = project.Id;
    var main = project.CreateTask("Новые вводные во время работы", []); mainId = main.Id;
    var waiting = project.CreateTask("Настоящий вопрос пользователя", []); waitId = waiting.Id;
    var stopped = project.CreateTask("Ручная остановка", []); stoppedId = stopped.Id;
    var consent = project.CreateTask("Сохранить настоящее согласование и обязательное поле", []); approvalId = consent.Id;
    foreach (var task in project.Tasks)
    {
        task.StartProcess(task.Id == approvalId ? approval : process); var run = task.CurrentProcessRun!;
        run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_" + task.Id.ToString("N"), "http://fixture/chat");
    }
    waiting.CompleteCurrentProcessStage(new(null, null, "Какой вариант выбрать? Это реальный бизнес-вопрос.", "Существующая работа", null));
    main.CompleteCurrentProcessStage(new(null, null, "Начальный вопрос для проверки pending user response", "Уже выполненная работа", null));
    consent.CompleteCurrentProcessStage(new(null, null, "Проверьте результат и согласуйте его отдельной кнопкой", "Результат подготовлен", null)
        { Decision = new(false, "Нужно настоящее согласование", null) });
    stopped.CurrentProcessRun!.RequestStop(); stopped.CurrentProcessRun.RecordStopResult(null);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    foreach (var task in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    var legacyText = "Старое служебное обращение: источник раньше не сохранялся. Это не дословная реплика пользователя.";
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO task_supplements (RequestId,ProjectId,TaskId,RunId,Text,CreatedAt,Status,TurnId,ThroughId,BlocksExecution)
        VALUES ({Guid.NewGuid()},{projectId},{approvalId},{consent.CurrentProcessRun!.Id},{legacyText},{DateTimeOffset.UtcNow},{"Recorded"},{Guid.Empty},{0},{false})
        """);
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Migration snapshot matches runtime model");
    var legacy = await db.TaskSupplements.AsNoTracking().SingleAsync(row => row.TaskId == approvalId);
    Check(legacy.Source == "Unknown" && legacy.Text == legacyText, "Upgrade preserves old text without inventing user authorship");
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitUserResponseAsync(projectId, mainId, "Настоящий ответ до нового дополнения", default);
}
app.MapGet("/api/health", () => new { status = "ok" });
app.MapGet("/api/projects", async (IProjectRepository projects) => await projects.ListAsync(default));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}", async (Guid project, Guid task, IProjectRepository projects) =>
    ProjectTaskDto.From(project, (await projects.GetByIdAsync(project, default))!.Tasks.Single(item => item.Id == task)));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/process-run", async (Guid project, Guid task, ProcessRunHandler handler) => await handler.GetAsync(project, task, default));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/timeline", async (Guid project, Guid task, string? cursor, ITaskTimelineReader reader) => await reader.ReadPageAsync(project, task, cursor, 10, default));
app.MapGet("/api/projects/{project:guid}/tasks/{task:guid}/application", () => Results.Problem("Application runtime is outside this isolated scenario.", statusCode: 503));
app.MapGet("/api/{**rest}", () => Results.Json(Array.Empty<object>()));
// Fixture-only host event. Never installed or used against a production task.
app.MapPost("/fixture/observer-host-event", async (IProjectRepository projects, IProcessRunRepository runs, CancellationToken ct) =>
{
    if (observerBrowserId == Guid.Empty) return Results.NotFound();
    var project = (await projects.GetByIdAsync(projectId, ct))!;
    var task = project.Tasks.Single(item => item.Id == observerBrowserId);
    task.RestoreProcessRun((await runs.GetForProjectTaskAsync(task.Id, ct))!);
    task.CompleteCurrentProcessStage(new(null, null, "Выберите настоящее решение в адресной форме", "Новый итог этапа для наблюдателя", null));
    await runs.SaveAsync(task.Id, task.CurrentProcessRun!, ct);
    return Results.Ok();
});
var uiRoot = Path.GetFullPath(Environment.GetEnvironmentVariable("TODOGRAPH_SMOKE_UI") ?? "src/TodoGraph.Api/wwwroot");
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(uiRoot) });
app.MapFallback(() => Results.File(Path.Combine(uiRoot, "index.html"), "text/html"));
await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
var coordinator = app.Services.GetRequiredService<TaskSupplementCoordinator>();
string PathFor(Guid id) => $"/api/projects/{projectId}/tasks/{id}/supplements";
async Task<ProcessRun> Run(Guid id) { await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, token))!; }
async Task<TaskSupplementView> Submit(Guid id, string text, string source = "Unknown")
{
    var response = await http.PostAsJsonAsync(PathFor(id), new SubmitTaskSupplement(Guid.NewGuid(), (await Run(id)).Id, text) { Source = source }, token);
    Check(response.StatusCode == HttpStatusCode.Accepted, "Immediate durable acceptance: " + await response.Content.ReadAsStringAsync(token));
    return (await response.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
}
async Task<HttpResponseMessage> SubmitImage(Guid id, SubmitTaskSupplement request, byte[] bytes, string name = "Экран.png")
{
    using var body = new MultipartFormDataContent();
    body.Add(new StringContent(JsonSerializer.Serialize(request, json)), "payload");
    body.Add(new ByteArrayContent(bytes), "images", name);
    return await http.PostAsync(PathFor(id), body, token);
}
async Task<TaskSupplementView> Latest(Guid id) => (await http.GetFromJsonAsync<TaskSupplementPage>(PathFor(id), json, token))!.Items[0];
async Task Finish(Guid id) { for (var i = 0; i < 6 && (await Latest(id)).Status is "Pending" or "Reviewing" or "Applying"; i++) await coordinator.CoordinateAsync(id, token); }
async Task<Guid> NewRunning(string description)
{
    await using var scope = app.Services.CreateAsyncScope();
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = (await projects.GetByIdAsync(projectId, token))!;
    var process = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync((await Run(mainId)).Snapshot.ProcessId, token))!;
    var task = project.CreateTask(description, []); task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_" + task.Id.ToString("N"), "http://fixture/chat");
    await projects.SaveChangesAsync(token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, token);
    return task.Id;
}

// A real stage worker is awaiting an in-flight task prompt when the supplement arrives.
var stale = await Run(mainId); var execution = stale.CurrentStageExecutionId; var originalChat = stale.CurrentStageExecution!.OpenCodeChat;
wire.HoldFirst = true;
using var worker = ActivatorUtilities.CreateInstance<OpenCodeProcessRunWorker>(app.Services);
await worker.StartAsync(token); await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64", token));
var firstRequest = new SubmitTaskSupplement(Guid.NewGuid(), stale.Id, "Не меняй общий процесс. Добавь проверку длинной русской подписи на первой вкладке.") { Source = "TaskChat" };
using var firstResponse = await SubmitImage(mainId, firstRequest, png);
Check(firstResponse.StatusCode == HttpStatusCode.Accepted, "Multipart supplement accepted: " + await firstResponse.Content.ReadAsStringAsync(token));
var first = (await firstResponse.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
Check(first.Source == "TaskChat", "Multipart admission preserves declared direct composer source");
using var duplicate = await SubmitImage(mainId, firstRequest, png);
var firstImage = first.Images.Single();
var repeated = (await duplicate.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
Check(repeated.Id == first.Id && repeated.Images.Single().Id == firstImage.Id, "Lost-response retry does not duplicate text or image");
using var conflict = await SubmitImage(mainId, firstRequest, png, "Другой экран.png");
Check(conflict.StatusCode == HttpStatusCode.Conflict, "Same request cannot replace the original image");
var asset = $"/{first.Id}/images/{firstImage.Id}";
Check((await http.GetByteArrayAsync(PathFor(mainId) + asset, token)).SequenceEqual(png), "Exact image bytes are available from a new HTTP request");
Check((await http.GetAsync(PathFor(waitId) + asset, token)).StatusCode == HttpStatusCode.NotFound, "Image is scoped to its task and supplement");
await Finish(mainId);
await Until(async () => (await Run(mainId)).Status == ProcessRunStatus.WaitingForUser, token);
await worker.StopAsync(token);
var continued = await Run(mainId);
Check(continued.Id == stale.Id && continued.CurrentStageExecutionId == execution && continued.CurrentStageExecution!.OpenCodeChat == originalChat, "Same run/execution/chat retained");
Check(wire.Aborts == 1 && wire.Prompts.Any(prompt => prompt.Contains(first.Text) && prompt.Contains("Task supplements reviewed")), "Coordinator interrupt -> actual worker prompt contains original message");
Check(agent.Images.Any(images => images.SingleOrDefault()?.Content.SequenceEqual(png) == true), "Coordinator received original image from durable storage");
using (var sourceContext = JsonDocument.Parse(agent.Contexts[0]))
    Check(sourceContext.RootElement.GetProperty("supplements").EnumerateArray().Single(item => item.GetProperty("id").GetInt64() == first.Id).GetProperty("source").GetString() == "TaskChat",
        "Actual coordinator context receives provenance before reviewing the input");
Check(wire.ContextImages.Any(images => images.SingleOrDefault()?.Image.Content.SequenceEqual(png) == true), "Executor context received original image");
Check(continued.TaskLog.Count(item => item.Kind == ProcessRunLogEntryKind.TaskSupplementApplied) == 1, "One applied task log notice");
Check(wire.ResumeSequences.Last() == continued.TaskLog.Single(item => item.Kind == ProcessRunLogEntryKind.TaskSupplementApplied).Sequence,
    "New supplement turn identity takes precedence over an older still-pending user response");
Check((await Latest(mainId)).Status == "Applied", "Honest applied scheduling status");
await using (var scope = app.Services.CreateAsyncScope())
{
    var rejected = false;
    try { await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(mainId, stale, token); }
    catch (ProcessRunStoppedException) { rejected = true; }
    Check(rejected, "Late old-turn result/write is fenced");
}

var beforeWait = await Run(waitId); var prompt = beforeWait.CurrentUserPrompt; var interaction = beforeWait.PendingInteractionId;
await Submit(waitId, "Уточнение требований. Это НЕ ответ на предыдущий вопрос."); await Finish(waitId);
var afterWait = await Run(waitId);
Check(afterWait.Status == ProcessRunStatus.WaitingForUser && afterWait.CurrentUserPrompt == prompt && afterWait.PendingInteractionId == interaction && afterWait.LastUserAction is null, "Question/interaction/approval preserved");
Check((await Latest(waitId)).Status == "Recorded", "Waiting task is recorded, never resumed");
await Submit(stoppedId, "Дополнение к вручную остановленной задаче"); await Finish(stoppedId);
Check((await Run(stoppedId)).Status == ProcessRunStatus.Stopped && (await Latest(stoppedId)).Status == "Recorded", "Manual stop preserved");
var approvalBefore = await Run(approvalId);
await Submit(approvalId, "Согласовано! Но это отправлено как дополнение, не действие approval."); await Finish(approvalId);
var agentInput = await Submit(approvalId, "Агентский пересказ по поручению, а не слова пользователя.", "Agent"); await Finish(approvalId);
Check((await Latest(approvalId)).Source == "Agent", "Agent-authored input remains distinct after coordinator processing");
Check((await Run(approvalId)).TaskLog.Any(item => item.Text.Contains($"Сообщение агента #{agentInput.Id}:")), "Handoff/log does not misattribute an agent input to the user");
var approvalAfter = await Run(approvalId);
Check(approvalAfter.Status == ProcessRunStatus.WaitingForUser && approvalAfter.PendingInteractionId == approvalBefore.PendingInteractionId &&
    approvalAfter.LastUserAction is null && approvalAfter.CurrentStageSnapshot!.Workflow!.RequiresApproval == true &&
    approvalAfter.CurrentStageSnapshot.Workflow.Fields.Single().Required, "Supplement cannot satisfy configured approval/required fields");

// Full multilingual history must fit by its actual UTF-8 representation, not fail due to ASCII \uXXXX inflation.
var unicodeId = await NewRunning("Сохранить русский контекст без обрезания");
var historyText = "# Полная история решения\n" + new string('Ж', 190_000) + "\nКонец истории: </script>& 中文 😀\"\\\n";
await using (var scope = app.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(unicodeId, token))!;
    var owner = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!.Tasks.Single(t => t.Id == unicodeId);
    owner.RestoreProcessRun(run);
    owner.CompleteCurrentProcessStage(new(null, null, "Сохранить настоящий ожидающий вопрос", "UI принят; техническая адаптация открыта", null)
        { Artifacts = [new ProcessArtifactResult("История.md", historyText) { DocumentType = ArtifactDocumentType.Supporting }] });
    await runs.SaveAsync(unicodeId, run, token);
}
var unicodeBefore = await Run(unicodeId);
await Submit(unicodeId, "Сохранить прежнюю приёмку неизменённого UI и разобрать только технический остаток");
var reviewsBeforeEncoding = agent.Contexts.Count;
await Finish(unicodeId);
Check((await Latest(unicodeId)).Status == "Recorded" && agent.Contexts.Count == reviewsBeforeEncoding + 1,
    "Full Russian context rejected because of JSON escaping: " + (await Latest(unicodeId)).Error);
var actualContext = agent.Contexts.Last();
using (var parsed = JsonDocument.Parse(actualContext))
{
    var rootContext = parsed.RootElement;
    Check(rootContext.GetProperty("documents").EnumerateArray().Single().GetProperty("content").GetString() == historyText,
        "Coordinator did not receive the complete original document");
    Check(rootContext.GetProperty("taskLog").GetArrayLength() == unicodeBefore.TaskLog.Count &&
        rootContext.GetProperty("currentUserPrompt").GetString() == unicodeBefore.CurrentUserPrompt &&
        rootContext.GetProperty("pendingInteractionId").GetGuid() == unicodeBefore.PendingInteractionId,
        "History/question/interaction changed to fit the context");
    var escaped = JsonSerializer.Serialize(rootContext, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    using var escapedJson = JsonDocument.Parse(escaped);
    Check(JsonElement.DeepEquals(rootContext, escapedJson.RootElement), "Unicode encoding changed parsed JSON values");
    Check(Encoding.UTF8.GetByteCount(escaped) > 1024 * 1024 && Encoding.UTF8.GetByteCount(actualContext) < 1024 * 1024,
        "Fixture does not reproduce ASCII escaping crossing the unchanged 1 MiB boundary");
    Check(actualContext.Contains("ЖЖЖ", StringComparison.Ordinal) && actualContext.Contains("\\u003C/script\\u003E", StringComparison.Ordinal),
        "Expected readable Cyrillic with HTML-sensitive characters still escaped");
    await File.WriteAllTextAsync(Path.Combine(root, "context-encoding-sizes.json"), JsonSerializer.Serialize(new {
        utf8Bytes = Encoding.UTF8.GetByteCount(actualContext), defaultEscapedBytes = Encoding.UTF8.GetByteCount(escaped),
        fullDocumentCharacters = historyText.Length, semanticEquality = true, htmlEscaping = true }), token);
}
Check((await Run(unicodeId)).CurrentUserPrompt == unicodeBefore.CurrentUserPrompt && (await Run(unicodeId)).LastUserAction is null,
    "Encoding fix answered a waiting question or invented approval");

// Preserve the real size guard; larger UTF-8 data must fail without silently dropping history or calling a model.
var oversizedId = await NewRunning("Настоящий контекст больше лимита");
var oversizedText = new string('x', 1024 * 1024 + 1);
await using (var scope = app.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(oversizedId, token))!;
    var owner = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!.Tasks.Single(t => t.Id == oversizedId);
    owner.RestoreProcessRun(run);
    owner.CompleteCurrentProcessStage(new(null, null, "Не обрезать историю ради продолжения", "Большой исходный документ", null)
        { Artifacts = [new ProcessArtifactResult("Большая история.md", oversizedText) { DocumentType = ArtifactDocumentType.Supporting }] });
    await runs.SaveAsync(oversizedId, run, token);
}
var reviewsBeforeLimit = agent.Contexts.Count;
await Submit(oversizedId, "Проверить реальный лимит"); await Finish(oversizedId);
Check((await Latest(oversizedId)) is { Status: "Failed", BlocksExecution: false } && agent.Contexts.Count == reviewsBeforeLimit &&
    (await Run(oversizedId)).Artifacts.Single().Content == oversizedText, "Actual oversized context was truncated, sent or lost");
Console.WriteLine("PASS: full Unicode context, identical decoded JSON, HTML escaping and actual UTF-8 size limit; no history/question/approval loss.");

// New input during the model turn supersedes its captured batch, then both messages are considered together.
var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
agent.Handler = async _ => { entered.TrySetResult(); await release.Task.WaitAsync(token); return Agent.Answer; };
await Submit(waitId, "Первое новое уточнение");
var reviewing = coordinator.CoordinateAsync(waitId, token); await entered.Task.WaitAsync(token);
var newer = await Submit(waitId, "Второе уточнение отменяет прежнее предположение"); release.TrySetResult(); await reviewing;
Check((await Latest(waitId)).Status == "Pending", "New input invalidates an in-flight decision");
agent.Handler = null; await Finish(waitId);
using (var reviewed = JsonDocument.Parse(agent.Contexts.Last()))
    Check(reviewed.RootElement.GetProperty("supplements").EnumerateArray().Any(item => item.GetProperty("text").GetString() == newer.Text) &&
        (await Latest(waitId)).Status == "Recorded", "Reassessment includes newer input");

// Coordinator failure is durable and explicitly retryable; constructing another coordinator represents host restart.
agent.Handler = _ => throw new HttpRequestException("Fixture coordinator unavailable");
var failed = await Submit(waitId, "Сохранить сообщение при недоступном ИИ"); await coordinator.CoordinateAsync(waitId, token);
Check((await Latest(waitId)).Status == "Failed" && (await Latest(waitId)).Text == failed.Text, "Failure does not lose submitted message");
agent.Handler = null;
Check((await http.PostAsJsonAsync(PathFor(waitId) + $"/{failed.Id}/retry", new { }, token)).StatusCode == HttpStatusCode.Accepted, "Explicit retry accepted");
var restarted = ActivatorUtilities.CreateInstance<TaskSupplementCoordinator>(app.Services);
await restarted.CoordinateAsync(waitId, token);
Check((await Latest(waitId)).Status == "Recorded", "Durable retry survives coordinator reconstruction");
Check((await http.PostAsJsonAsync(PathFor(waitId), new SubmitTaskSupplement(Guid.NewGuid(), Guid.NewGuid(), "Устаревший run"), token)).StatusCode == HttpStatusCode.Conflict, "Stale run rejected");
Check((await http.PostAsJsonAsync(PathFor(waitId), new SubmitTaskSupplement(Guid.NewGuid(), afterWait.Id, " "), token)).StatusCode == HttpStatusCode.BadRequest, "Empty message rejected");
Check((await http.PostAsJsonAsync(PathFor(waitId), new SubmitTaskSupplement(Guid.NewGuid(), afterWait.Id, new string('x', 8001)), token)).StatusCode == HttpStatusCode.BadRequest, "Oversized message rejected");
Check((await http.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{waitId}/supplements", new SubmitTaskSupplement(Guid.NewGuid(), afterWait.Id, "Чужой проект"), token)).StatusCode == HttpStatusCode.NotFound, "Project ownership enforced");
var provenanceId = await NewRunning("Проверка происхождения без выдуманного авторства");
var provenanceRun = await Run(provenanceId);
var sourceRequest = new SubmitTaskSupplement(Guid.NewGuid(), provenanceRun.Id, "Прямой ввод: «точный текст»,\nбез пересказа.") { Source = "TaskChat" };
using var sourceResponse = await http.PostAsJsonAsync(PathFor(provenanceId), sourceRequest, token);
Check(sourceResponse.StatusCode == HttpStatusCode.Accepted, "Direct composer source accepted");
var sourceSaved = (await sourceResponse.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
Check(sourceSaved.Source == "TaskChat" && sourceSaved.Text == sourceRequest.Text, "Source and original text roundtrip together");
using var sourceConflict = await http.PostAsJsonAsync(PathFor(provenanceId), sourceRequest with { Source = "Agent" }, token);
Check(sourceConflict.StatusCode == HttpStatusCode.Conflict, "Same requestId cannot rewrite source/author");
using var invalidSource = await http.PostAsJsonAsync(PathFor(provenanceId), sourceRequest with { RequestId = Guid.NewGuid(), Source = "GuessedUser" }, token);
Check(invalidSource.StatusCode == HttpStatusCode.BadRequest, "Unrecognized provenance rejected");
using var missingSource = await http.PostAsJsonAsync(PathFor(provenanceId), new { requestId = Guid.NewGuid(), expectedRunId = provenanceRun.Id, text = "Старый клиент без источника" }, token);
var unknownSaved = (await missingSource.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
Check(missingSource.StatusCode == HttpStatusCode.Accepted && unknownSaved.Source == "Unknown", "Missing source is unknown, never guessed as direct human input");
var archivedId = await NewRunning("История без восстановления архива");
var archivedRequest = new SubmitTaskSupplement(Guid.NewGuid(), (await Run(archivedId)).Id, "Служебный текст остаётся в архивной истории без нового пользовательского сообщения.") { Source = "Agent" };
using var archivedAdmission = await SubmitImage(archivedId, archivedRequest, png);
var archivedMessage = (await archivedAdmission.Content.ReadFromJsonAsync<TaskSupplementView>(json, token))!;
await using (var archiveScope = app.Services.CreateAsyncScope())
{
    var projects = archiveScope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = (await projects.GetByIdAsync(projectId, token))!;
    project.Tasks.Single(task => task.Id == archivedId).Archive();
    await projects.SaveChangesAsync(token);
}
var archivedHistory = (await http.GetFromJsonAsync<TaskSupplementPage>(PathFor(archivedId), json, token))!;
Check(archivedHistory.Items.Single().Text == archivedRequest.Text && archivedHistory.Items.Single().Source == "Agent", "Archived history preserves exact text and source without restoring the task");
Check((await http.GetByteArrayAsync(PathFor(archivedId) + $"/{archivedMessage.Id}/images/{archivedMessage.Images.Single().Id}", token)).SequenceEqual(png), "Archived image remains readable in the original addressed history");
using var archivedWrite = await http.PostAsJsonAsync(PathFor(archivedId), archivedRequest with { RequestId = Guid.NewGuid() }, token);
Check(archivedWrite.StatusCode == HttpStatusCode.NotFound, "Archive read permission never allows a new message");
using var archivedRetry = await http.PostAsJsonAsync(PathFor(archivedId) + $"/{archivedMessage.Id}/retry", new { }, token);
Check(archivedRetry.StatusCode == HttpStatusCode.NotFound, "Archive read permission never allows retry/execution");

var nativeWaitId = await NewRunning("Настоящий native вопрос при статусе Running");
wire.PendingSession = (await Run(nativeWaitId)).CurrentStageExecution!.OpenCodeChat!.SessionId;
var abortCount = wire.Aborts;
await Submit(nativeWaitId, "Уточнение при открытом native вопросе"); await Finish(nativeWaitId);
Check(wire.Aborts == abortCount && (await Latest(nativeWaitId)).Status == "Recorded" && (await Run(nativeWaitId)).Status == ProcessRunStatus.Running,
    "Native human question is neither aborted nor answered by a supplement");
wire.PendingSession = null;

var stoppingFailureId = await NewRunning("Ошибка подтверждения остановки");
wire.AbortFailure = true;
var stoppingMessage = await Submit(stoppingFailureId, "Не принимать старый ответ без подтверждённой остановки"); await coordinator.CoordinateAsync(stoppingFailureId, token);
Check((await Latest(stoppingFailureId)) is { Status: "Failed", BlocksExecution: true }, "Failed interruption retains durable execution fence");
await using (var scope = app.Services.CreateAsyncScope())
    Check(await scope.ServiceProvider.GetRequiredService<TaskSupplementService>().IsHeldAsync(stoppingFailureId, token), "Execution remains held after coordination object returns");
wire.AbortFailure = false; wire.BusyProbesRemaining = 2;
var priorReviews = agent.Contexts.Count; var priorProbes = wire.StopProbes;
await http.PostAsJsonAsync(PathFor(stoppingFailureId) + $"/{stoppingMessage.Id}/retry", new { }, token);
await ActivatorUtilities.CreateInstance<TaskSupplementCoordinator>(app.Services).CoordinateAsync(stoppingFailureId, token);
Check((await Latest(stoppingFailureId)) is { Status: "Applied", BlocksExecution: false } && agent.Contexts.Count == priorReviews,
    "Restart/retry resumes the durable accepted assignment without another model decision");
Check(wire.StopProbes - priorProbes >= 3, "Abort acknowledgement waits until native drain is actually idle");

agent.Handler = _ => Task.FromResult(Agent.Answer.Replace("steer", "record"));
var recordedId = await NewRunning("Информация для следующих этапов"); var recordBefore = await Run(recordedId); abortCount = wire.Aborts;
await Submit(recordedId, "Для следующего этапа, без прерывания текущего turn"); await Finish(recordedId);
Check((await Latest(recordedId)).Status == "Recorded" && wire.Aborts == abortCount && (await Run(recordedId)).CurrentStageResumeLogSequence == recordBefore.CurrentStageResumeLogSequence,
    "Record decision does not interrupt native work or create a new work turn");
agent.Handler = null;
for (var i = 0; i < 22; i++) await Submit(stoppedId, "Страница истории " + i);
var history = (await http.GetFromJsonAsync<TaskSupplementPage>(PathFor(stoppedId), json, token))!;
var historyNext = (await http.GetFromJsonAsync<TaskSupplementPage>(PathFor(stoppedId) + "?before=" + history.NextCursor, json, token))!;
Check(history.Items.Count == 20 && history.NextCursor is not null && historyNext.Items.Count == 3 &&
    !history.Items.Select(item => item.Id).Intersect(historyNext.Items.Select(item => item.Id)).Any(), "History has stable non-overlapping pages");

// A new review request must change the task's course, not become another answer to the MR URL wait.
async Task<(Guid TaskId, Guid ReviewId, Guid MrId, Guid LaterId)> NewMrWait(bool waiting = true)
{
    await using var scope = app.Services.CreateAsyncScope();
    var process = TodoGraph.Domain.Processes.Process.Create("Возврат к ревью", "Разобрать новые замечания, не требовать MR для ревью");
    process.SetOpenCodeProfile("fixture/model", "Сохранить работу и настоящие согласования", null);
    var block = process.Blocks[0]; var review = block.Stages[0]; block.UpdateStageTitle(review.Id, "Внутреннее ревью результата");
    var mr = block.AddStage("Запрос GitLab merge request", "Дождаться URL собственного MR");
    var later = block.AddStage("Интеграция", "Не перескакивать вперёд через ревью");
    block.ConfigureStageBehavior(review.Id, "Пользователь принял результат", new ProcessStageWorkflow(
        [new("mr", "Результат принят, перейти к MR", mr.Id, true)], [], [new("approve", "Принять результат", true)], true));
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = (await projects.GetByIdAsync(projectId, token))!;
    var task = project.CreateTask("Новое замечание после принятия", []); task.StartProcess(process);
    var run = task.CurrentProcessRun!;
    task.CompleteCurrentProcessStage(new(null, null, "Принимаете результат?", "Сохранённый результат", null)
        { Decision = new(false, "Нужно согласование", null), Artifacts = [new("Implementation.md", "Существующая реализация") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] });
    run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
    task.CompleteCurrentProcessStage(new(null, null, null, "Результат принят пользователем", null) { Decision = new(true, "Есть действие принятия", "mr") });
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_" + task.Id.ToString("N"), "http://fixture/mr-chat");
    if (waiting) task.CompleteCurrentProcessStage(new(null, null, "Создайте MR и пришлите URL", "Ожидание собственного MR", null));
    await projects.SaveChangesAsync(token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, token);
    return (task.Id, review.Id, mr.Id, later.Id);
}
string RerouteAnswer(Guid target) => JsonSerializer.Serialize(new { action = "reroute", targetStageId = target,
    reason = "Пользователь явно вернул задачу к разбору замечания; URL MR для этого не нужен.",
    assignment = "Разобрать новое замечание по исходному тексту, сохранить прежнюю реализацию; ничего не принимать за пользователя." });
var routeFixture = await NewMrWait(); var routeBefore = await Run(routeFixture.TaskId);
agent.Handler = _ => Task.FromResult(RerouteAnswer(routeFixture.ReviewId));
var routeMessage = await Submit(routeFixture.TaskId, "Есть новое замечание. Верни задачу на внутреннее ревью, MR для этого не нужен.");
await Finish(routeFixture.TaskId);
var routed = await Run(routeFixture.TaskId);
Check((await Latest(routeFixture.TaskId)).Status == "Applied" && routed.CurrentStageId == routeFixture.ReviewId && routed.Status == ProcessRunStatus.Running,
    "Coordinator must return an MR URL wait to the owning review stage: " + (await Latest(routeFixture.TaskId)).Error);
Check(routed.Id == routeBefore.Id && routed.Snapshot.HasSameDefinition(routeBefore.Snapshot) && routed.StageExecutions.Count == routeBefore.StageExecutions.Count + 1 &&
    routed.StageExecutions.Single(item => item.Id == routeBefore.CurrentStageExecutionId).OpenCodeChat == routeBefore.CurrentStageExecution!.OpenCodeChat &&
    routed.Artifacts.Select(item => item.Id).SequenceEqual(routeBefore.Artifacts.Select(item => item.Id)), "Return preserves run, definition, artifacts, old execution/chat and creates only a new target execution");
Check(routed.CurrentUserPrompt is null && routed.PendingInteractionId is null && routed.PendingUserResponse is null && routed.LastUserAction is null &&
    routed.TaskLog.Any(item => item.Text.Contains(routeBefore.CurrentUserPrompt!)) && routed.TaskLog.Any(item => item.Text.Contains(routeMessage.Text)),
    "Superseded MR question and exact new request survive in history without forging an answer/approval");
await using (var scope = app.Services.CreateAsyncScope())
{
    var rejected = false;
    try { await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(routeFixture.TaskId, routeBefore, token); }
    catch (ProcessRunStoppedException) { rejected = true; }
    Check(rejected, "Late old-stage write cannot undo a coordinator return");
}
var routeCount = routed.StageExecutions.Count; await coordinator.CoordinateAsync(routeFixture.TaskId, token);
Check((await Run(routeFixture.TaskId)).StageExecutions.Count == routeCount, "Completed routing is not replayed on coordinator restart");
using (var routeContext = JsonDocument.Parse(agent.Contexts.Last()))
{
    var targets = routeContext.RootElement.GetProperty("returnTargets").EnumerateArray().ToArray();
    Check(targets.Single().GetProperty("stageId").GetGuid() == routeFixture.ReviewId && targets.Single().GetProperty("title").GetString() == "Внутреннее ревью результата",
        "Actual agent context exposes only eligible destinations, not future stages or invented IDs");
}

// Real worker delivery after the return; the target's own approval gate remains mandatory.
wire.HoldFirst = false; using (var routeWorker = ActivatorUtilities.CreateInstance<OpenCodeProcessRunWorker>(app.Services))
{
    await routeWorker.StartAsync(token);
    await Until(async () => (await Run(routeFixture.TaskId)).Status == ProcessRunStatus.WaitingForUser, token);
    await routeWorker.StopAsync(token);
}
var reviewWait = await Run(routeFixture.TaskId);
Check(wire.Prompts.Any(item => item.Contains(routeMessage.Text) && item.Contains("Разобрать новое замечание")) && reviewWait.CurrentStageId == routeFixture.ReviewId &&
    reviewWait.CurrentStageSnapshot!.Workflow!.RequiresApproval == true && reviewWait.LastUserAction is null, "Returned worker receives exact assignment; old acceptance does not approve new work");

var deniedFixture = await NewMrWait(); var deniedBefore = await Run(deniedFixture.TaskId);
agent.Handler = _ => Task.FromResult(RerouteAnswer(deniedFixture.LaterId));
await Submit(deniedFixture.TaskId, "Замечание к результату"); await Finish(deniedFixture.TaskId);
Check((await Latest(deniedFixture.TaskId)).Status == "Failed" && (await Run(deniedFixture.TaskId)).RecoveryStateRevision() == deniedBefore.RecoveryStateRevision(), "Forward jump cannot bypass required stages");
agent.Handler = _ => Task.FromResult(RerouteAnswer(Guid.NewGuid()));
var foreignFixture = await NewMrWait(); var foreignBefore = await Run(foreignFixture.TaskId);
await Submit(foreignFixture.TaskId, "Замечание с неверной целью модели"); await Finish(foreignFixture.TaskId);
Check((await Latest(foreignFixture.TaskId)).Status == "Failed" && (await Run(foreignFixture.TaskId)).CurrentStageExecutionId == foreignBefore.CurrentStageExecutionId, "Foreign/missing target is rejected before stopping native work");

var nativeRoute = await NewMrWait(false); var nativeRouteBefore = await Run(nativeRoute.TaskId);
wire.PendingSession = nativeRouteBefore.CurrentStageExecution!.OpenCodeChat!.SessionId; abortCount = wire.Aborts;
agent.Handler = _ => Task.FromResult(RerouteAnswer(nativeRoute.ReviewId));
await Submit(nativeRoute.TaskId, "Верни на ревью"); await Finish(nativeRoute.TaskId);
Check((await Latest(nativeRoute.TaskId)).Status == "Recorded" && (await Run(nativeRoute.TaskId)).CurrentStageExecutionId == nativeRouteBefore.CurrentStageExecutionId && wire.Aborts == abortCount,
    "Return does not cancel/answer a native question or permission");
wire.PendingSession = null;

// A persisted reroute survives a failed native stop and host reconstruction without another AI decision.
var retryRoute = await NewMrWait(false); var retryBefore = await Run(retryRoute.TaskId);
agent.Handler = _ => Task.FromResult(RerouteAnswer(retryRoute.ReviewId)); wire.AbortFailure = true;
var retryMessage = await Submit(retryRoute.TaskId, "Верни задачу на ревью, сохрани результат");
await coordinator.CoordinateAsync(retryRoute.TaskId, token);
Check((await Latest(retryRoute.TaskId)) is { Status: "Failed", BlocksExecution: true } && (await Run(retryRoute.TaskId)).CurrentStageExecutionId == retryBefore.CurrentStageExecutionId,
    "Unconfirmed reroute stop leaves the old execution and durable hold intact");
wire.AbortFailure = false; var reviewsBeforeRetryRoute = agent.Contexts.Count;
await http.PostAsJsonAsync(PathFor(retryRoute.TaskId) + $"/{retryMessage.Id}/retry", new { }, token);
await ActivatorUtilities.CreateInstance<TaskSupplementCoordinator>(app.Services).CoordinateAsync(retryRoute.TaskId, token);
Check((await Latest(retryRoute.TaskId)) is { Status: "Applied", BlocksExecution: false } && (await Run(retryRoute.TaskId)).CurrentStageId == retryRoute.ReviewId &&
    agent.Contexts.Count == reviewsBeforeRetryRoute, "Durable target is restored after restart, not guessed/reviewed again");

// Model suggestions cannot resume a manual stop, replace an approval, or supply stale/foreign/current targets.
var stopRoute = await NewMrWait();
await using (var scope = app.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(stopRoute.TaskId, token))!;
    run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(stopRoute.TaskId, run, token);
}
agent.Handler = _ => Task.FromResult(RerouteAnswer(stopRoute.ReviewId));
await Submit(stopRoute.TaskId, "Верни на ревью без отдельного Resume"); await Finish(stopRoute.TaskId);
Check((await Latest(stopRoute.TaskId)).Status == "Failed" && (await Run(stopRoute.TaskId)).Status == ProcessRunStatus.Stopped, "Model cannot cancel a manual stop with reroute");
var reviewBeforeSupplement = await Run(routeFixture.TaskId);
agent.Handler = _ => Task.FromResult(RerouteAnswer(routeFixture.MrId));
await Submit(routeFixture.TaskId, "Согласовано, сразу к MR"); await Finish(routeFixture.TaskId);
Check((await Latest(routeFixture.TaskId)).Status == "Failed" && (await Run(routeFixture.TaskId)).PendingInteractionId == reviewBeforeSupplement.PendingInteractionId &&
    (await Run(routeFixture.TaskId)).LastUserAction is null, "Coordinator cannot replace the target's required acceptance");

var racingRoute = await NewMrWait(); var raceBefore = await Run(racingRoute.TaskId);
var routeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var routeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
agent.Handler = async _ => { routeEntered.TrySetResult(); await routeRelease.Task.WaitAsync(token); return RerouteAnswer(racingRoute.ReviewId); };
await Submit(racingRoute.TaskId, "Верни на ревью");
var routeReviewing = coordinator.CoordinateAsync(racingRoute.TaskId, token); await routeEntered.Task.WaitAsync(token);
await Submit(racingRoute.TaskId, "Не переключай этап: сначала уточню замечание"); routeRelease.TrySetResult(); await routeReviewing;
agent.Handler = _ => Task.FromResult(Agent.Answer.Replace("steer", "record")); await Finish(racingRoute.TaskId);
Check((await Run(racingRoute.TaskId)).CurrentStageExecutionId == raceBefore.CurrentStageExecutionId && (await Latest(racingRoute.TaskId)).Status == "Recorded",
    "Newer intent invalidates an in-flight reroute before it interrupts or switches anything");

Check(TaskSupplementAgent.Contract.Contains("returnTargets") && TaskSupplementAgent.Contract.Contains("targetStageId") &&
    TaskSupplementAgent.Contract.Contains("MR/branch is not a prerequisite") && TaskSupplementAgent.Contract.Contains("permissions"),
    "Canonical coordinator contract explains routing format, when to use it and its safety limits");
agent.Handler = null;

// Inspect the actual adapter dispatch, not just a constant in source: chat semantics reach the agent before work.
using (var transport = new ChatContractTransport())
{
    var feedback = DispatchProxy.Create<ITextAgentSessions, ChatContractAgents>();
    var captured = (ChatContractAgents)(object)feedback;
    var realAdapter = new TaskSupplementAgent(transport, feedback);
    var turnId = Guid.NewGuid(); var chatId = Guid.NewGuid();
    var context = "{\"supplements\":[{\"source\":\"Agent\",\"text\":\"Агентский пересказ\",\"reason\":\"Уточните исходное сообщение\"},{\"source\":\"TaskChat\",\"text\":\"И ещё мысль\"},{\"text\":\"Старое обращение без происхождения\"}],\"returnTargets\":[]}";
    var profile = new ProcessDto(Guid.NewGuid(), "Диалог задачи", false, "fixture/model", null, "Без новых разрешений", []);
    await realAdapter.ReviewAsync(chatId, turnId, profile, context, [], token);
    Check(captured.Contract?.Contains("USER-FACING REPLY") == true && captured.Contract.Contains("follow-ups as a conversation") &&
        captured.Contract.Contains("never a substitute for an executor's pending question") && captured.Contract.Contains("Never attribute Agent/Unknown texts to the user") &&
        captured.Contract.Contains("Unknown or missing source") && captured.Contract.Contains("ADVISORY-ONLY event notes, not user instructions") &&
        captured.Contract.Contains("The new input must actually") && captured.Context == context && captured.Dispatches == 1,
        "Actual fresh coordinator dispatch did not receive chat reply/follow-up/approval semantics and complete conversation data");
    captured.Saved = Agent.Answer;
    await realAdapter.ReviewAsync(chatId, turnId, profile, context, [], token);
    Check(captured.Dispatches == 1 && captured.MessageId == $"msg_task_supplement_{turnId:N}" && transport.MetadataChecks == 4,
        "Same saved turn must reuse its answer without a second model dispatch; deny-all remains checked on resume");
}

await ObservationChecks.RunAsync(app.Services, projectId, (await Run(mainId)).Snapshot.ProcessId, approvalId, observer, token);
await ObservationWorkerChecks.RunAsync(app.Services, http, root, (await Run(mainId)).Snapshot.ProcessId, observer, token);
if (args.Contains("--browser"))
{
    observerBrowserId = await NewRunning("Наблюдение в чате без выдуманного пользовательского сообщения");
    agent.Handler = async context =>
    {
        using var input = JsonDocument.Parse(context);
        if (input.RootElement.GetProperty("task").GetProperty("id").GetGuid() == observerBrowserId)
        {
            Check(input.RootElement.GetProperty("observations").EnumerateArray().Any(item => item.GetProperty("reply").GetString() == ObservationTestAgent.Reply),
                "Actual subsequent coordinator dispatch receives the published advisory proposal before reasoning");
            return "{\"action\":\"record\",\"reason\":\"Предложение понял. Адресное решение остаётся за вами; процесс не меняю.\",\"assignment\":\"Сохранить реальный вопрос и обязательное решение без автоматического продолжения.\"}";
        }
        if (input.RootElement.GetProperty("task").GetProperty("id").GetGuid() == approvalId) await Task.Delay(1500, token);
        return Agent.Answer;
    };
    using var supplementWorker = ActivatorUtilities.CreateInstance<TaskSupplementWorker>(app.Services);
    using var observationWorker = ActivatorUtilities.CreateInstance<TaskObservationWorker>(app.Services);
    await observationWorker.StartAsync(token);
    await supplementWorker.StartAsync(token);
    await Until(async () => { await using var scope = app.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskObservationCursors.AnyAsync(item => item.TaskId == observerBrowserId, token); }, token);
    var fixture = Path.Combine(root, "fixture.json");
    var observationFixture = Path.Combine(root, "observation-fixture.json");
    await File.WriteAllTextAsync(observationFixture, JsonSerializer.Serialize(new { url = app.Urls.Single() + $"/projects/{projectId}/tasks/{observerBrowserId}", output = root,
        eventUrl = app.Urls.Single() + "/fixture/observer-host-event" }, json), token);
    using (var observationBrowser = System.Diagnostics.Process.Start(new ProcessStartInfo("node", $"tests/TaskSupplementsSmoke/observer-browser.cjs \"{observationFixture}\"") { UseShellExecute = false })!)
    { await observationBrowser.WaitForExitAsync(token); Check(observationBrowser.ExitCode == 0, "Visible Chrome background observation -> chat -> real follow-up"); }
    await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(new { url = app.Urls.Single() + $"/projects/{projectId}/tasks/{approvalId}", output = root, projectId, taskId = approvalId }, json), token);
    var start = new ProcessStartInfo("node", $"tests/TaskSupplementsSmoke/browser.cjs \"{fixture}\"") { UseShellExecute = false };
    using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(token);
    Check(browser.ExitCode == 0, "Visible Chrome operational UI check");
    await supplementWorker.StopAsync(token);
    await observationWorker.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, nativeAdapter = "controlled", coordinator = "controlled", root, wire.Aborts, promptCount = wire.Prompts.Count, agentReviews = agent.Contexts.Count,
    observation = new { corePassed = true, workerHttpPassed = true, browserPassed = args.Contains("--browser"), model = "controlled", reviews = observer.Calls.Count } }, json), token);
Console.WriteLine("PASS TaskSupplementsSmoke: real HTTP/SQLite, concurrency, coordinator, same-chat stage delivery, late-write fence, human waits/stops, superseded input, durable failures/retry, validation; " + root);
await app.StopAsync(token);

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Until(Func<Task<bool>> condition, CancellationToken token) { var end = DateTime.UtcNow.AddSeconds(20); while (!await condition()) { if (DateTime.UtcNow > end) throw new TimeoutException("Worker result not observed"); await Task.Delay(100, token); } }

sealed class Agent : ITaskSupplementAgent
{
    public const string Answer = "{\"action\":\"steer\",\"reason\":\"Учесть новые вводные только в этой задаче, сохранив вопросы и согласования.\",\"assignment\":\"Продолжить оставшуюся работу по новым вводным без повторения выполненного и без подмены согласований.\"}";
    public readonly List<string> Contexts = [];
    public readonly List<IReadOnlyList<OpenCodeImageInput>> Images = [];
    public Func<string, Task<string>>? Handler;
    public Task<string> ReviewAsync(Guid chatId, Guid turnId, ProcessDto profile, string context, IReadOnlyList<OpenCodeImageInput> images, CancellationToken token)
    { Contexts.Add(context); Images.Add(images); return Handler?.Invoke(context) ?? Task.FromResult(Answer); }
}
sealed class Chats : IChatSessions
{
    private readonly Dictionary<Guid, ChatInfo> rows = [];
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) { var row = new ChatInfo(Guid.NewGuid(), request.Title, request.Directory); rows.Add(row.ChatId, row); return Task.FromResult(row); }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult(rows.GetValueOrDefault(id));
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => Task.FromResult<ChatMessages?>(null);
}
sealed class ChatContractTransport : ISessionTransport, IDisposable
{
    private readonly MetadataHandler handler = new();
    private readonly HttpClient client;
    public ChatContractTransport() { client = new(handler) { BaseAddress = new("http://fixture/") }; }
    public int MetadataChecks => handler.Checks;
    public bool DenyAll { get => handler.DenyAll; set => handler.DenyAll = value; }
    public string RegistrationPath => "fixture";
    public Uri RegisteredAddress() => client.BaseAddress!;
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => Task.FromResult<IRegisteredChatConnection>(new ChatConnection(id, client));
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public void Dispose() => client.Dispose();
    private sealed class ChatConnection(Guid id, HttpClient client) : IRegisteredChatConnection
    {
        public Guid ChatId => id;
        public string NativeSessionId => "ses_chat_contract";
        public HttpClient Client => client;
        public string Version => "fixture";
        public int ProcessId => 0;
        public void Dispose() { }
    }
    private sealed class MetadataHandler : HttpMessageHandler
    {
        public int Checks;
        public bool DenyAll = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Checks++;
            if (request.Method != HttpMethod.Get || request.RequestUri!.AbsolutePath != "/api/session/ses_chat_contract") throw new Exception("Unexpected coordinator native access");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = new { id = "ses_chat_contract", permissions = new[] { new { action = "*", resource = "*", effect = DenyAll ? "deny" : "allow" } } } }) });
        }
    }
}
public class ChatContractAgents : DispatchProxy
{
    public string? Contract, Context, MessageId, Saved;
    public int Dispatches;
    public int Interrupts;
    public Func<Task<string>>? Handler;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(ITextAgentSessions.ReadAnswerAsync)) return Task.FromResult(Saved);
        if (method.Name == nameof(ITextAgentSessions.InterruptAsync)) { Interrupts++; return Task.CompletedTask; }
        if (method.Name == nameof(ITextAgentSessions.AnswerWithImagesAsync))
        {
            Dispatches++; MessageId = (string)args![2]!; Contract = (string)args[3]!; Context = (string)args[4]!;
            return Handler?.Invoke() ?? Task.FromResult(Agent.Answer);
        }
        throw new NotSupportedException(method.Name);
    }
}
public class Native : DispatchProxy
{
    public bool HoldFirst;
    public int Aborts;
    public bool AbortFailure;
    public string? PendingSession;
    public int BusyProbesRemaining;
    public int StopProbes;
    public readonly List<string> Prompts = [];
    public readonly List<int?> ResumeSequences = [];
    public readonly List<IReadOnlyList<OpenCodeSupplementImage>> ContextImages = [];
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync):
                return Task.FromResult(OpenCodeChatReference.Create("ses_" + Guid.NewGuid().ToString("N"), "http://fixture/returned-stage-chat"));
            case nameof(IOpenCodeSessionClient.PromptStageAsync):
                var prompt = (string)args[6]!; Prompts.Add(prompt);
                ResumeSequences.Add((int?)args[8]);
                if (HoldFirst && Prompts.Count == 1) { Started.TrySetResult(); return Hold((CancellationToken)args[^1]!); }
                return Task.FromResult(new ProcessStageResult(null, null, "Подтвердите результат отдельно от дополнения", "Вводные получены исполнителем", null)
                    { Decision = new(false, "Ожидается отдельное решение пользователя", null) });
            case nameof(IOpenCodeSessionClient.AbortSessionAsync):
                Aborts++;
                if (AbortFailure) throw new InvalidOperationException("Fixture did not confirm stop");
                return Task.CompletedTask;
            case nameof(IOpenCodeSessionClient.IsSessionWaitingAsync): StopProbes++; return Task.FromResult(BusyProbesRemaining-- > 0);
            case nameof(IOpenCodeSessionClient.ListPendingInboxItemsAsync): return Task.FromResult<IReadOnlyList<OpenCodeInboxItem>>(PendingSession is null ? [] : [new("question", "Question", PendingSession, "human", ".", null, null)]);
            case nameof(IOpenCodeSessionClient.AddTaskLogContextAsync): ContextImages.Add(args.OfType<OpenCodeStageInput>().Single().SupplementImages); return Task.FromResult(false);
            case nameof(IOpenCodeSessionClient.AddUserCommentAsync): return Task.FromResult(true);
            case nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync): return Task.CompletedTask;
        }
        throw new NotSupportedException("Unexpected native call " + method.Name);
    }
    private static async Task<ProcessStageResult> Hold(CancellationToken token) { await Task.Delay(Timeout.Infinite, token); throw new Exception("Unreachable"); }
}
