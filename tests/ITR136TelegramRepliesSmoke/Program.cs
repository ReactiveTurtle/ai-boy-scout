using System.Net;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Telegram;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "itr136", Guid.NewGuid().ToString("N")))).FullName;
var telegram = new TelegramTransport();
var native = new OpenCodeTransport(root);
var state = new OpenCodeInboxState();
var definition = Definition.Create("Native questions", "Ask a question");
definition.SetOpenCodeProfile("test/model", "Base", null);
var workflow = new ProcessStageWorkflow([new("finish", "Finish", null, true)],
    [new("name", "Ваше имя", StageInputKind.Text, true), new("notes", "Замечания", StageInputKind.Multiline, false),
     new("read", "Прочитал документ", StageInputKind.Checkbox, true)],
    [new("approve", "Принять результат", true), new("revise", "Нужны доработки", false)], true);
var workflowDefinition = Definition.Create("Approval", "Review the document");
workflowDefinition.SetOpenCodeProfile("test/model", "Base", null);
workflowDefinition.Blocks[0].ConfigureStageBehavior(workflowDefinition.Blocks[0].Stages[0].Id, "Explicit user approval", workflow);
var project = Project.Create("Telegram replies", root);
var nativeTask = project.CreateTask("Native task", []);
nativeTask.StartProcess(definition);
nativeTask.CurrentProcessRun!.SetOpenCodeChat(nativeTask.CurrentProcessRun.CurrentStageExecutionId!.Value, "ses_native", "http://localhost/session/ses_native");
const string proposalExplanation = "Предлагаю изменить только доставку ответов из Telegram, чтобы агент получал их без повторов.";
const string proposalScope = "Границы: выбор кнопкой и свой текст; UI и запросы разрешений не входят.";
const string proposalQuestion = proposalExplanation + "\n\n" + proposalScope + "\n\nПодтверждаете такой объём?";
var screenshot = ArtifactImage.FromBytes(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j6XQAAAAASUVORK5CYII="));
var plainTask = project.CreateTask("Plain process wait", []);
plainTask.StartProcess(definition);
plainTask.CompleteCurrentProcessStage(new(null, null, "Прошлый вопрос", "Previous wait", null)
{ Artifacts = [new("old.png", "") { Image = screenshot }] });
plainTask.SubmitProcessUserResponse("Продолжить");
plainTask.CompleteCurrentProcessStage(new(null, null, proposalQuestion, "Need input", null));
var approvalTask = project.CreateTask("Workflow process wait", []);
approvalTask.StartProcess(workflowDefinition);
approvalTask.CompleteCurrentProcessStage(new(null, null, "Принимаете результат?", "Need approval", null)
{ Decision = new(false, "Wait for approval", null), Artifacts = [new("Engineering.md", "# Exact version") { DocumentType = ArtifactDocumentType.EngineeringDecisions }, new("Экран.png", "") { Image = screenshot }] });

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
    builder.Services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")), options => options.SetApplicationName("TodoGraph")));
    builder.Services.AddSingleton(new TelegramBotClient(new HttpClient(telegram, false)));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(new HttpClient(native, false), Options.Create(new OpenCodeServerOptions())));
    builder.Services.AddSingleton(state);
    builder.Services.AddSingleton<TelegramGate>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddScoped<ProcessRunStopper>();
    builder.Services.AddScoped<TelegramSettingsService>();
    builder.Services.AddScoped<TelegramTokenProtector>();
    builder.Services.AddScoped<TelegramInboxNotifier>();
    builder.Services.AddScoped<TelegramInboxReplies>();
    builder.Services.AddScoped<TelegramResolutionSync>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    var app = builder.Build();
    app.MapInboxEndpoints();
    app.MapProcessInboxEndpoints();
    app.MapProcessRunEndpoints();
    app.MapTelegramSettingsEndpoints();
    return app;
}
var app = Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.GetService<IMigrator>().MigrateAsync("20261109150908_AddProcessDefinitionVersions");
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Pending EF model changes.");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(workflowDefinition, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    foreach (var task in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
}
await app.StartAsync();
var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

async Task Poll()
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TelegramInboxNotifier>().PollAsync(default);
}
async Task Sync()
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>().RefreshAsync(default, true);
}
async Task<ProcessRun> Run(Guid taskId)
{
    await using var scope = app.Services.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
}
async Task<long> Prompt(string requestId)
{
    await using var scope = app.Services.CreateAsyncScope();
    var records = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TelegramInteractions.Where(record => !record.Completed).ToArrayAsync();
    return records.Single(record => JsonDocument.Parse(record.RequestJson).RootElement.GetProperty("item").GetProperty("id").GetString() == requestId).MessageId;
}
async Task<long> ProcessPrompt(Guid taskId)
{
    await using var scope = app.Services.CreateAsyncScope();
    var records = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TelegramInteractions.Where(record => !record.Completed).ToArrayAsync();
    return records.Single(record => JsonDocument.Parse(record.RequestJson).RootElement.GetProperty("item").GetProperty("projectTaskId").GetGuid() == taskId).MessageId;
}
async Task Rewind(long updateId)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    (await db.TelegramSettings.SingleAsync()).UpdateOffset = updateId;
    await db.SaveChangesAsync();
}
async Task Restart()
{
    http.Dispose();
    await app.StopAsync(); await app.DisposeAsync();
    app = Build(); await app.StartAsync();
    http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static OpenCodeQuestion Question(string text, bool multiple = false, bool custom = true) => new(text, "Question",
    [new("Первый", "First option"), new("Второй", "Second option")], multiple, custom);
async Task AddQuestion(string id, params OpenCodeQuestion[] questions)
{
    native.Questions[id] = new(id, "ses_native", questions, null);
    await Sync(); await Poll();
}
async Task<(Guid ProjectId, Guid TaskId)> SeedWait(bool withWorkflow, bool legacyDocument = false)
{
    var owner = Project.Create("Extra process scenario", root);
    var task = owner.CreateTask("Additional wait", []);
    task.StartProcess(withWorkflow ? workflowDefinition : definition);
    task.CompleteCurrentProcessStage(new(null, null, "Тот же вопрос", "Wait", null)
    {
        Decision = withWorkflow ? new(false, "Wait", null) : null,
        Artifacts = legacyDocument ? [new("Legacy.md", "# Original version")] : [],
    });
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(owner, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    await Poll();
    return (owner.Id, task.Id);
}
async Task FillForm(Guid taskId)
{
    telegram.Text("Денис", await ProcessPrompt(taskId)); await Poll();
    telegram.Callback(await ProcessPrompt(taskId), "Пропустить"); await Poll();
    telegram.Callback(await ProcessPrompt(taskId), "Да"); await Poll();
}
try
{
    (await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = "123456:abcdefghijklmnopqrstuvwxyz0123456789", appUrl = "http://desktop:5207" })).EnsureSuccessStatusCode();
    var settings = (await http.GetFromJsonAsync<TelegramSettingsDto>("/api/settings/telegram"))!;
    telegram.Text($"/start {new Uri(settings.BindingUrl!).Query.Split('=')[1]}");
    await Poll();
    var (imageMessage, image) = telegram.Images.Single();
    Check(imageMessage < await ProcessPrompt(approvalTask.Id) && image.Chat == 100 && image.Caption.Contains("Экран.png") &&
        image.ContentType == screenshot.ContentType && image.Bytes.SequenceEqual(screenshot.ReadValidated()),
        "The current approval screenshot was not uploaded before its question and to the bound chat.");
    await Poll();
    Check(telegram.Images.Count == 1, "A repeated poll delivered the screenshot again.");

    foreach (var reply in new[] { ("once", "Разрешить один раз"), ("always", "Разрешать всегда"), ("reject", "Отклонить") })
    {
        var id = "per_" + reply.Item1;
        native.Permissions[id] = new(id, "ses_native", "bash", ["git status"], JsonSerializer.SerializeToElement(new { }), [], new("m", "c"));
        await Sync(); await Poll();
        var message = await Prompt(id);
        Check(telegram.Messages[message].Text.StartsWith("🟡 Надо решить"), "Pending request omitted its explicit open status.");
        var permissionUpdate = telegram.Callback(message, reply.Item2);
        await Poll();
        Check(native.Replies.Count(request => request.Path == $"/permission/{id}/reply" && request.Json.GetProperty("reply").GetString() == reply.Item1) == 1,
            "Permission reply was not routed to OpenCode.");
        await Rewind(permissionUpdate); await Poll();
        Check(native.Replies.Count(request => request.Path == $"/permission/{id}/reply") == 1, "Permission update replay submitted twice.");
        Check(telegram.Messages[message].Keyboard!.Rows.Length == 0, "Resolved permission retained buttons.");
        Check(telegram.Messages[message].Text.Contains(reply.Item1 == "once" ? "Разрешено один раз" : reply.Item1 == "always" ? "Разрешать всегда" : "Отклонено") &&
            telegram.Messages[message].Text.StartsWith(reply.Item1 == "reject" ? "⛔" : "✅"), "Original permission message omitted final status/actual answer.");
        Check(!telegram.Messages[message].Text.Contains("🟡 Надо решить"), "Resolved message retained its open-state marker.");
    }
    Console.WriteLine("PASS: all permission choices, keyboard removal and replay suppression.");

    var processQuestionText = telegram.Messages[await ProcessPrompt(plainTask.Id)].Text;
    Check(processQuestionText.Contains(proposalQuestion), "Process question lost its explanation or scope in Telegram.");
    await AddQuestion("que_single", new OpenCodeQuestion(proposalQuestion, "Объём изменения",
        [new("Первый", "Только кнопки: текстовые ответы не менять."), new("Второй", "Кнопки и свой текст: оба способа доставки.")], false, false));
    var singleMessage = await Prompt("que_single");
    Check(telegram.Messages[singleMessage].Text.Contains(proposalQuestion) &&
          telegram.Messages[singleMessage].Text.Contains("Только кнопки: текстовые ответы не менять.") &&
          telegram.Messages[singleMessage].Text.Contains("Кнопки и свой текст: оба способа доставки."),
        "Native Telegram question lost explanation, scope, decision or option consequences.");
    telegram.Messages[singleMessage] = telegram.Messages[singleMessage] with { Text = telegram.Messages[singleMessage].Text[("🟡 Надо решить".Length + 2)..] };
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var legacy = await db.TelegramInteractions.SingleAsync(record => record.MessageId == singleMessage);
        var json = JsonNode.Parse(legacy.StateJson)!;
        json["prompts"] = new JsonArray();
        legacy.StateJson = json.ToJsonString();
        await db.SaveChangesAsync();
    }
    await Poll();
    Check(telegram.Messages[singleMessage].Text.StartsWith("🟡 Надо решить") && telegram.Messages[singleMessage].Keyboard!.Rows.Length > 0,
        "An already sent legacy question was not upgraded in place to the pending status.");
    telegram.Text("Неизвестный", singleMessage); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_single/reply"), "Custom=false accepted free text.");
    telegram.Callback(singleMessage, "Первый", user: 200); await Poll();
    telegram.Callback(singleMessage, "Первый", chat: 200); await Poll();
    telegram.Callback(singleMessage, "Первый", chatType: "group"); await Poll();
    telegram.Text("Первый"); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_single/reply"), "Wrong sender/chat/group/unthreaded input submitted.");
    telegram.Callback(singleMessage, "Первый"); await Poll();
    Check(native.Replies.Single(request => request.Path == "/question/que_single/reply").Json.GetProperty("answers")[0][0].GetString() == "Первый", "Option not submitted.");
    Check(telegram.Messages[singleMessage].Text.StartsWith("✅ Решено") && telegram.Messages[singleMessage].Text.Contains("Ответ:\nПервый"), "Single question was not edited in place with its answer.");

    await AddQuestion("que_feedback_queue", Question("После подсказки"));
    telegram.Text("Сообщение без привязки к вопросу");
    telegram.Callback(await Prompt("que_feedback_queue"), "Первый");
    await Poll();
    Check(native.Replies.Any(request => request.Path == "/question/que_feedback_queue/reply"),
        "Ordinary bot feedback blocked the following queued callback.");

    await AddQuestion("que_pages", new OpenCodeQuestion("Много вариантов", "Pages", Enumerable.Range(0, 12).Select(index => new OpenCodeQuestionOption($"Вариант {index}", $"Описание {index}")).ToArray(), false, false));
    var pagedMessage = await Prompt("que_pages");
    telegram.Callback(pagedMessage, "Варианты →"); await Poll();
    Check(telegram.Messages[pagedMessage].Text.Contains("Описание 11"), "Paging updated buttons without the option descriptions.");
    telegram.Callback(pagedMessage, "Вариант 11"); await Poll();
    Check(native.Replies.Single(request => request.Path == "/question/que_pages/reply").Json.GetProperty("answers")[0][0].GetString() == "Вариант 11", "Paged option index was misrouted.");
    await AddQuestion("que_command_text", Question("Какую команду использовать?"));
    telegram.Text("/start server", await Prompt("que_command_text")); await Poll();
    Check(native.Replies.Single(request => request.Path == "/question/que_command_text/reply").Json.GetProperty("answers")[0][0].GetString() == "/start server",
        "Explicitly threaded answer was mistaken for a bot command.");

    await AddQuestion("que_many", Question("Первый вопрос", multiple: true), Question("Свободный ответ"));
    var manyMessage = await Prompt("que_many");
    var oldButton = telegram.Messages[manyMessage].Keyboard!.Rows[0][0].Data;
    var selection = telegram.Callback(manyMessage, "Первый"); await Poll();
    await Rewind(selection); await Poll();
    Check(telegram.Messages[manyMessage].Keyboard!.Rows[0][0].Text.StartsWith("✓"), "Replayed update toggled selection off.");
    telegram.RawCallback(manyMessage, oldButton); await Poll();
    Check(telegram.Messages[manyMessage].Keyboard!.Rows[0][0].Text.StartsWith("✓"), "Old revision toggled selection.");
    await Restart();
    telegram.Callback(manyMessage, "Второй"); await Poll();
    telegram.Text("Свой вариант", manyMessage); await Poll();
    telegram.FailNextPrompt = true;
    telegram.Callback(manyMessage, "Готово", startsWith: true); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_many/reply"), "Partial question answers forwarded.");
    await Poll(); // failed next prompt is restored from persisted draft without toggling/advancing again
    var nextMessage = await Prompt("que_many");
    Check(nextMessage != manyMessage && telegram.Messages[nextMessage].Text.Contains("Вопрос 2 из 2"), "Question advance/recovery failed.");
    Check(telegram.Messages[manyMessage].Text.StartsWith("📝 Ответ сохранён"), "Earlier prompt did not show saved intermediate answers.");
    telegram.Text("Старый ответ", manyMessage); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_many/reply"), "Reply to old question prompt answered newer question.");
    native.FailNextReply = true;
    telegram.Text("Подробный ответ\nсо второй строкой", nextMessage); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_many/reply"), "Failed native reply was treated as accepted.");
    Check(telegram.Messages.Values.Any(message => message.Text.Contains("OpenCode недоступен")), "Native failure did not provide retry feedback.");
    telegram.Text("Подробный ответ\nсо второй строкой", nextMessage); await Poll();
    var answers = native.Replies.Single(request => request.Path == "/question/que_many/reply").Json.GetProperty("answers");
    Check(answers.GetArrayLength() == 2 && answers[0].EnumerateArray().Select(answer => answer.GetString()).SequenceEqual(["Первый", "Второй", "Свой вариант"]) &&
        answers[1][0].GetString() == "Подробный ответ\nсо второй строкой", "Ordered multiple/custom question answers lost across restart/retry.");
    Check(telegram.Messages[manyMessage].Text.StartsWith("✅ Решено") && telegram.Messages[manyMessage].Text.Contains("Свой вариант") &&
        telegram.Messages[nextMessage].Text.StartsWith("✅ Решено") && telegram.Messages[nextMessage].Text.Contains("Подробный ответ\nсо второй строкой"),
        "Final completion did not update every original question message.");
    Console.WriteLine("PASS: question options/custom restrictions, multi-select, ordered multi-question answers, text Reply, draft restart, prompt-send recovery, stale revisions and OpenCode retry.");

    await AddQuestion("que_reject", Question("Отклонить?"));
    telegram.Callback(await Prompt("que_reject"), "Отклонить запрос"); await Poll();
    Check(native.Replies.Any(request => request.Path == "/question/que_reject/reject"), "Question rejection not forwarded.");
    await AddQuestion("que_stale", Question("Устарел?"));
    var staleMessage = await Prompt("que_stale");
    // Answer from the existing web Inbox endpoint before pressing the Telegram button.
    (await http.PostAsJsonAsync("/api/inbox/questions/que_stale/reply", new { answers = new[] { new[] { "Ответ из веба" } } })).EnsureSuccessStatusCode();
    telegram.Callback(staleMessage, "Первый"); await Poll();
    Check(native.Replies.Count(request => request.Path == "/question/que_stale/reply") == 1, "Telegram resubmitted web-answered question.");
    Check(telegram.Messages[staleMessage].Text.StartsWith("✅ Решено") && telegram.Messages[staleMessage].Text.Contains("Ответ из веба"), "Web answer did not edit the original Telegram message.");
    await AddQuestion("que_changed", Question("Исходный вопрос"));
    var changedMessage = await Prompt("que_changed");
    native.Questions["que_changed"] = new("que_changed", "ses_native", [Question("Изменённый вопрос")], null);
    telegram.Callback(changedMessage, "Первый"); await Poll();
    Check(!native.Replies.Any(request => request.Path == "/question/que_changed/reply"), "Changed request definition accepted old control.");
    await AddQuestion("que_legacy", Question("Старое уведомление"));
    var legacyMessage = await Prompt("que_legacy");
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TelegramInteractions.Where(record => record.MessageId == legacyMessage).ExecuteDeleteAsync();
    var beforeUpgrade = telegram.Messages.Count;
    await Poll();
    Check(telegram.Messages.Count == beforeUpgrade + 1 && await Prompt("que_legacy") != legacyMessage, "Legacy receipt did not acquire a new interactive message.");
    await Poll();
    Check(telegram.Messages.Count == beforeUpgrade + 1, "Legacy notification upgrade repeated.");
    Console.WriteLine("PASS: reject, already web-answered/stale and changed-definition requests cannot be submitted again.");

    var plainMessage = await ProcessPrompt(plainTask.Id);
    telegram.Text("feature/parent", plainMessage); await Poll();
    var plainRun = await Run(plainTask.Id);
    Check(plainRun.Status == ProcessRunStatus.Running && plainRun.PendingUserResponse == "feature/parent" &&
        plainRun.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment && entry.Text == "feature/parent") == 1,
        "Plain process wait not resumed exactly once.");
    Check(telegram.Messages[plainMessage].Text.StartsWith("✅ Решено") && telegram.Messages[plainMessage].Text.Contains("feature/parent"), "Plain process reply was not fixed in the original message.");
    telegram.Text("Другой ответ", plainMessage); await Poll();
    Check((await Run(plainTask.Id)).PendingUserResponse == "feature/parent", "Old process reply changed the response.");

    var fieldMessage = await ProcessPrompt(approvalTask.Id);
    telegram.Text("Денис", fieldMessage); await Poll();
    var notesMessage = await ProcessPrompt(approvalTask.Id);
    telegram.Callback(notesMessage, "Пропустить"); await Poll();
    var checkboxMessage = await ProcessPrompt(approvalTask.Id);
    telegram.Callback(checkboxMessage, "Нет"); await Poll();
    Check(await ProcessPrompt(approvalTask.Id) == checkboxMessage, "Required false checkbox advanced.");
    telegram.Callback(checkboxMessage, "Да"); await Poll();
    var actionMessage = await ProcessPrompt(approvalTask.Id);
    Check(telegram.Messages[actionMessage].Text.Contains("Engineering.md") && telegram.Messages[actionMessage].Text.Contains("http://desktop:5207"), "Approval omitted document binding/link.");
    telegram.Text("Принимаю", actionMessage); await Poll();
    Check((await Run(approvalTask.Id)).Status == ProcessRunStatus.WaitingForUser, "Plain text bypassed approval action.");
    var approveUpdate = telegram.Callback(actionMessage, "Принять результат"); await Poll();
    var approved = await Run(approvalTask.Id);
    Check(approved.Status == ProcessRunStatus.Running && approved.LastUserAction is { IsApproval: true } action && action.Values["name"] == "Денис" &&
        action.Values["read"] == "true" && action.ArtifactIds.SequenceEqual(approvalTask.CurrentProcessRun!.LatestMarkdownArtifactIds()), "Configured approval/form/version data not passed to existing handler.");
    await Rewind(approveUpdate); await Poll();
    Check((await Run(approvalTask.Id)).TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment) == 1, "Approval update replay resumed twice.");
    Check(new[] { fieldMessage, notesMessage, checkboxMessage, actionMessage }.All(id => telegram.Messages[id].Text.StartsWith("✅ Решено")) &&
        telegram.Messages[fieldMessage].Text.Contains("Денис") && telegram.Messages[actionMessage].Text.Contains("Принять результат"), "Form completion did not update all field/action messages with accepted values.");
    Console.WriteLine("PASS: a task screenshot is uploaded before its question, older screenshots stay private, and approval remains an explicit button action.");

    var webProcess = await SeedWait(false);
    var webProcessMessage = await ProcessPrompt(webProcess.TaskId);
    var webEntry = (await http.GetFromJsonAsync<OpenCodeInboxItem[]>("/api/inbox"))!.Single(item => item.ProjectTaskId == webProcess.TaskId);
    (await http.PostAsJsonAsync($"/api/inbox/processes/{webEntry.Id}/reply", new { response = "Ответ прямо из Inbox" })).EnsureSuccessStatusCode();
    await Poll();
    Check(telegram.Messages[webProcessMessage].Text.StartsWith("✅ Решено") && telegram.Messages[webProcessMessage].Text.Contains("Ответ прямо из Inbox"), "Inbox process reply did not edit Telegram question.");

    var taskForm = await SeedWait(true);
    var taskFormMessage = await ProcessPrompt(taskForm.TaskId);
    var taskFormRun = await Run(taskForm.TaskId);
    (await http.PostAsJsonAsync($"/api/projects/{taskForm.ProjectId}/tasks/{taskForm.TaskId}/process-run/continue", new
    {
        expectedRunId = taskFormRun.Id, executionId = taskFormRun.CurrentStageExecutionId, interactionId = taskFormRun.PendingInteractionId,
        actionId = "revise", values = new Dictionary<string, string> { ["name"] = "Ответ из задачи", ["notes"] = "Нужно изменить UI", ["read"] = "true" }, artifactIds = Array.Empty<Guid>(),
    })).EnsureSuccessStatusCode();
    await Poll();
    Check(telegram.Messages[taskFormMessage].Text.StartsWith("✅ Решено") && telegram.Messages[taskFormMessage].Text.Contains("Ответ из задачи") &&
        telegram.Messages[taskFormMessage].Text.Contains("Нужны доработки"), "Task-page action did not replace the bot's draft with actual submitted values/action.");

    var reformulated = await SeedWait(false);
    var reformulatedMessage = await ProcessPrompt(reformulated.TaskId);
    var reformulatedEntry = (await http.GetFromJsonAsync<OpenCodeInboxItem[]>("/api/inbox"))!.Single(item => item.ProjectTaskId == reformulated.TaskId);
    (await http.PostAsync($"/api/inbox/processes/{reformulatedEntry.Id}/reformulate", null)).EnsureSuccessStatusCode();
    await Poll();
    Check(telegram.Messages[reformulatedMessage].Text.StartsWith("↪ Запрошено уточнение"), "Reformulation was mislabeled as a submitted answer.");

    await AddQuestion("que_edit_retry", Question("Редактирование с повтором"));
    var editMessage = await Prompt("que_edit_retry");
    telegram.FailNextEdit = true;
    telegram.Callback(editMessage, "Первый"); await Poll();
    Check(native.Replies.Count(request => request.Path == "/question/que_edit_retry/reply") == 1, "Edit failure affected accepted reply.");
    await Restart(); await Poll();
    var edits = telegram.EditCalls.GetValueOrDefault(editMessage);
    Check(telegram.Messages[editMessage].Text.StartsWith("✅ Решено"), "Persisted final edit did not recover after restart.");
    await Poll();
    Check(telegram.EditCalls.GetValueOrDefault(editMessage) == edits && native.Replies.Count(request => request.Path == "/question/que_edit_retry/reply") == 1,
        "Successful final edit repeated or re-submitted a business reply.");

    await AddQuestion("que_deleted_message", Question("Удалённое сообщение"));
    var deletedMessage = await Prompt("que_deleted_message");
    telegram.DeletedMessages.Add(deletedMessage);
    (await http.PostAsJsonAsync("/api/inbox/questions/que_deleted_message/reply", new { answers = new[] { new[] { "Ответ на удалённый вопрос" } } })).EnsureSuccessStatusCode();
    await Poll();
    Check((await http.GetFromJsonAsync<TelegramSettingsDto>("/api/settings/telegram"))!.LastError is null, "Deleted message blocked the Telegram polling loop.");
    Console.WriteLine("PASS: original-message status/answer edits from bot, Inbox and task page; all multi-question/form prompts, reformulation, durable/idempotent edit retry, deleted-message handling.");

    var repeated = await SeedWait(false);
    var oldWaitMessage = await ProcessPrompt(repeated.TaskId);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var savedProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(repeated.ProjectId, default))!;
        var task = savedProject.Tasks.Single(task => task.Id == repeated.TaskId);
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        task.RestoreProcessRun((await repository.GetForProjectTaskAsync(task.Id, default))!);
        task.SubmitProcessUserResponse("Ответ из веба");
        task.CompleteCurrentProcessStage(new(null, null, "Тот же вопрос", "Wait again", null));
        await repository.SaveAsync(task.Id, task.CurrentProcessRun!, default);
    }
    telegram.Text("Опоздавший ответ", oldWaitMessage); await Poll();
    Check((await Run(repeated.TaskId)).Status == ProcessRunStatus.WaitingForUser && (await Run(repeated.TaskId)).PendingUserResponse is null,
        "Old same-text process prompt resumed a newer interaction.");
    var newWaitMessage = await ProcessPrompt(repeated.TaskId);
    Check(newWaitMessage != oldWaitMessage, "New identical wait did not get a new prompt.");
    telegram.Text("Ответ на новый запрос", newWaitMessage); await Poll();
    Check((await Run(repeated.TaskId)).PendingUserResponse == "Ответ на новый запрос", "New process prompt could not be answered.");

    var stopped = await SeedWait(false);
    var stoppedMessage = await ProcessPrompt(stopped.TaskId);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await repository.GetForProjectTaskAsync(stopped.TaskId, default))!;
        run.RequestStop(); run.RecordStopResult(null);
        await repository.SaveAsync(stopped.TaskId, run, default);
    }
    telegram.Text("Продолжай", stoppedMessage); await Poll();
    Check((await Run(stopped.TaskId)).Status == ProcessRunStatus.Stopped, "Telegram resumed a stopped process.");

    var documentWait = await SeedWait(true, legacyDocument: true);
    await FillForm(documentWait.TaskId);
    var oldDocumentMessage = await ProcessPrompt(documentWait.TaskId);
    var oldApproval = telegram.Messages[oldDocumentMessage].Keyboard!.Rows.SelectMany(row => row).Single(button => button.Text == "Принять результат").Data;
    var oldInteraction = (await Run(documentWait.TaskId)).PendingInteractionId;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await repository.GetForProjectTaskAsync(documentWait.TaskId, default))!;
        run.AdoptDocument(run.LatestMarkdownArtifactIds().Single(), ArtifactDocumentType.EngineeringDecisions);
        await repository.SaveAsync(documentWait.TaskId, run, default);
    }
    Check((await Run(documentWait.TaskId)).PendingInteractionId == oldInteraction, "Fixture failed to keep the same interaction while changing document version.");
    telegram.RawCallback(oldDocumentMessage, oldApproval); await Poll();
    Check((await Run(documentWait.TaskId)).Status == ProcessRunStatus.WaitingForUser && (await Run(documentWait.TaskId)).LastUserAction is null,
        "Old document button approved newly adopted document.");
    Check(await ProcessPrompt(documentWait.TaskId) != oldDocumentMessage, "Changed artifact versions did not produce a fresh interactive message.");
    await FillForm(documentWait.TaskId);
    telegram.Callback(await ProcessPrompt(documentWait.TaskId), "Нужны доработки"); await Poll();
    Check((await Run(documentWait.TaskId)).LastUserAction is { IsApproval: false, ActionId: "revise" }, "Revision intent became approval or failed to resume.");
    Console.WriteLine("PASS: persisted plain process replies, required/optional form fields, required checkbox, explicit approval, exact artifact IDs and replay suppression through real domain handlers.");
    Console.WriteLine("PASS: same-text newer process interactions, stopped runs, exact document-version changes without interaction changes, fresh replacement controls and non-approval revision intent.");

    // Actual background worker: notification and callback are handled without direct calls to Poll.
    native.Questions["que_background"] = new("que_background", "ses_native", [Question("Фоновый вопрос")], null);
    await Sync();
    using (var worker = new TelegramInboxWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<TelegramInboxWorker>.Instance))
    {
        await worker.StartAsync(default);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(15);
            long backgroundMessage = 0;
            while (backgroundMessage == 0 && DateTimeOffset.UtcNow < until)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var records = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TelegramInteractions.ToArrayAsync();
                backgroundMessage = records.FirstOrDefault(record => record.RequestJson.Contains("que_background"))?.MessageId ?? 0;
                if (backgroundMessage == 0) await Task.Delay(100);
            }
            Check(backgroundMessage != 0, "Worker did not deliver interactive notification.");
            telegram.Callback(backgroundMessage, "Второй");
            while (!native.Replies.Any(request => request.Path == "/question/que_background/reply") && DateTimeOffset.UtcNow < until) await Task.Delay(100);
            Check(native.Replies.Any(request => request.Path == "/question/que_background/reply"), "Worker did not forward callback answer.");
        }
        finally { await worker.StopAsync(default); }
    }
    Console.WriteLine("PASS: actual hosted Telegram worker delivers and forwards a button answer with no browser/manual poll.");
}
finally { http.Dispose(); await app.StopAsync(); await app.DisposeAsync(); }

sealed record BotMessage(string Text, TelegramKeyboard? Keyboard);

sealed class TelegramTransport : HttpMessageHandler
{
    private long updateId;
    private long messageId;
    private readonly List<JsonElement> updates = [];
    public ConcurrentDictionary<long, BotMessage> Messages { get; } = [];
    public Dictionary<long, (long Chat, string Caption, string ContentType, byte[] Bytes)> Images { get; } = [];
    public bool FailNextPrompt { get; set; }
    public bool FailNextEdit { get; set; }
    public HashSet<long> DeletedMessages { get; } = [];
    public ConcurrentDictionary<long, int> EditCalls { get; } = [];
    private long Update(object update)
    {
        lock (updates) { updates.Add(JsonSerializer.SerializeToElement(update)); return updateId; }
    }
    public long Text(string text, long? replyTo = null, long chat = 100, long user = 100) => Update(new
    {
        update_id = ++updateId,
        message = new { message_id = updateId + 100000, text, chat = new { id = chat, type = "private" }, from = new { id = user },
            reply_to_message = replyTo is { } id ? new { message_id = id } : null },
    });
    public long Callback(long message, string label, bool startsWith = false, long chat = 100, long user = 100, string chatType = "private")
    {
        var button = Messages[message].Keyboard!.Rows.SelectMany(row => row).Single(button => startsWith ? button.Text.StartsWith(label) : button.Text == label);
        return RawCallback(message, button.Data, chat, user, chatType);
    }
    public long RawCallback(long message, string data, long chat = 100, long user = 100, string chatType = "private") => Update(new
    {
        update_id = ++updateId,
        callback_query = new { id = $"cb{updateId}", data, from = new { id = user }, message = new { message_id = message, chat = new { id = chat, type = chatType } } },
    });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var method = request.RequestUri!.Segments.Last();
        if (method == "sendPhoto" && request.Content is MultipartFormDataContent form)
        {
            var fields = form.ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
            Images[++messageId] = (long.Parse(await fields["chat_id"].ReadAsStringAsync(ct)), await fields["caption"].ReadAsStringAsync(ct),
                fields["photo"].Headers.ContentType!.MediaType!, await fields["photo"].ReadAsByteArrayAsync(ct));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result = new { message_id = messageId } }) };
        }
        using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = document.RootElement;
        if (method == "sendMessage" && body.TryGetProperty("reply_markup", out var nullMarkup) && nullMarkup.ValueKind == JsonValueKind.Null)
            return new(HttpStatusCode.BadRequest)
            { Content = JsonContent.Create(new { ok = false, description = "Bad Request: object expected as reply markup" }) };
        object result;
        switch (method)
        {
            case "getMe": result = new { username = "test_bot", id = 123456 }; break;
            case "getUpdates":
                if (!body.GetProperty("allowed_updates").EnumerateArray().Any(value => value.GetString() == "callback_query")) throw new InvalidOperationException("Callbacks not requested.");
                var offset = body.GetProperty("offset").GetInt64();
                lock (updates) result = updates.Where(update => update.GetProperty("update_id").GetInt64() >= offset).OrderBy(update => update.GetProperty("update_id").GetInt64()).ToArray();
                break;
            case "sendMessage":
                var text = body.GetProperty("text").GetString()!;
                if (text.Length > 4096) throw new InvalidOperationException("Overlong Telegram message.");
                var keyboard = body.TryGetProperty("reply_markup", out var markup) && markup.ValueKind != JsonValueKind.Null
                    ? markup.Deserialize<TelegramKeyboard>() : null;
                if (FailNextPrompt && keyboard is not null)
                {
                    FailNextPrompt = false;
                    return new(HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(new { ok = false }) };
                }
                Messages[++messageId] = new(text, keyboard);
                result = new { message_id = messageId }; break;
            case "editMessageReplyMarkup":
            case "editMessageText":
                var target = body.GetProperty("message_id").GetInt64();
                if (DeletedMessages.Contains(target))
                    return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { ok = false, description = "Bad Request: message to edit not found" }) };
                EditCalls.AddOrUpdate(target, 1, (_, count) => count + 1);
                var changed = body.GetProperty("reply_markup").Deserialize<TelegramKeyboard>();
                if (changed!.Rows.SelectMany(row => row).Any(button => System.Text.Encoding.UTF8.GetByteCount(button.Data) > 64)) throw new InvalidOperationException("Oversized callback data.");
                Messages[target] = Messages[target] with { Keyboard = changed,
                    Text = body.TryGetProperty("text", out var editedText) ? editedText.GetString()! : Messages[target].Text };
                if (method == "editMessageText" && FailNextEdit)
                {
                    FailNextEdit = false;
                    return new(HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(new { ok = false }) };
                }
                result = true; break;
            case "answerCallbackQuery": result = true; break;
            default: throw new InvalidOperationException($"Unexpected Telegram method {method}.");
        }
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result }) };
    }
}

sealed class OpenCodeTransport(string directory) : HttpMessageHandler
{
    public Dictionary<string, OpenCodeQuestionRequest> Questions { get; } = [];
    public Dictionary<string, OpenCodePermissionRequest> Permissions { get; } = [];
    public ConcurrentBag<(string Path, JsonElement Json)> Replies { get; } = [];
    public bool FailNextReply { get; set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        object result;
        if (request.Method == HttpMethod.Post)
        {
            if (FailNextReply) { FailNextReply = false; throw new HttpRequestException("Fixture connection lost"); }
            var id = path.Split('/')[2];
            using var body = JsonDocument.Parse(request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : "{}");
            Replies.Add((path, body.RootElement.Clone()));
            if (path.StartsWith("/permission")) Permissions.Remove(id); else Questions.Remove(id);
            result = true;
        }
        else result = path switch
        {
            "/project" => new[] { new { id = "fixture", worktree = directory, sandboxes = Array.Empty<string>() } },
            "/permission" => Permissions.Values.ToArray(),
            "/question" => Questions.Values.ToArray(),
            "/session/ses_native" => new { id = "ses_native", title = "Native task", directory },
            _ => throw new InvalidOperationException($"Unexpected OpenCode path {path}."),
        };
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }
}
