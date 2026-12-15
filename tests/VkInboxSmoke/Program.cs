using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Vk;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using Definition = TodoGraph.Domain.Processes.Process;

const string token = "vk1.a.test-community-token-not-real";
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "vk-inbox", Guid.NewGuid().ToString("N")))).FullName;
var vk = new VkTransport();
var native = new NativeTransport(root);
var state = new OpenCodeInboxState();
var definition = Definition.Create("Questions", "Ask");
definition.SetOpenCodeProfile("test/model", "Base", null);
var workflow = new ProcessStageWorkflow([new("finish", "Finish", null, true)],
    [new("name", "Ваше имя", StageInputKind.Text, true), new("notes", "Замечания", StageInputKind.Multiline, false), new("read", "Прочитал", StageInputKind.Checkbox, true)],
    [new("approve", "Принять результат", true), new("revise", "Нужны доработки", false)], true);
var approval = Definition.Create("Approval", "Review");
approval.SetOpenCodeProfile("test/model", "Base", null);
approval.Blocks[0].ConfigureStageBehavior(approval.Blocks[0].Stages[0].Id, "Approve", workflow);
var project = Project.Create("VK", root);
var task = project.CreateTask("Native task", []);
task.StartProcess(definition);
task.CurrentProcessRun!.SetOpenCodeChat(task.CurrentProcessRun.CurrentStageExecutionId!.Value, "ses_native", "http://localhost/session/ses_native");
var plain = project.CreateTask("Plain wait", []);
plain.StartProcess(definition);
plain.CompleteCurrentProcessStage(new(null, null, "Какую ветку выбрать?", "Need input", null));
var form = project.CreateTask("Approval wait", []);
form.StartProcess(approval);
form.CompleteCurrentProcessStage(new(null, null, "Принимаете документ?", "Need approval", null)
{ Decision = new(false, "Wait", null), Artifacts = [new("Engineering.md", "# Exact version") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] });

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
    builder.Services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")), options => options.SetApplicationName("TodoGraph")));
    builder.Services.AddSingleton(new VkBotClient(new HttpClient(vk, false)));
    builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(new HttpClient(native, false), Options.Create(new OpenCodeServerOptions())));
    builder.Services.AddSingleton(state);
    builder.Services.AddSingleton<VkGate>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    builder.Services.AddScoped<ProcessRunStopper>();
    builder.Services.AddScoped<VkSettingsService>();
    builder.Services.AddScoped<VkTokenProtector>();
    builder.Services.AddScoped<VkInboxNotifier>();
    builder.Services.AddScoped<VkInboxReplies>();
    builder.Services.AddScoped<VkResolutionSync>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    var app = builder.Build();
    app.MapVkSettingsEndpoints();
    app.MapInboxEndpoints();
    app.MapProcessInboxEndpoints();
    app.MapProcessRunEndpoints();
    if (args.Contains("--serve"))
    {
        app.MapGet("/api/settings/gitlab", () => new { userId = 123 });
        app.MapGet("/api/settings/telegram", () => new { configured = true, botUsername = "existing_bot", connected = true, chatName = "@existing" });
        app.MapGet("/fixture/bind", async (VkSettingsService service, VkInboxNotifier notifier) =>
        {
            var settings = await service.GetAsync(default);
            vk.Text(settings.BindingCommand!);
            await notifier.PollAsync(default);
            return new { ok = true };
        });
        app.MapPost("/fixture/vk-error/{code:int}", (int code) => { vk.FailureCode = code; return new { ok = true }; });
        app.MapPost("/fixture/vk-error-method/{method}", (string method) => { vk.FailureMethod = method == "all" ? null : method; return new { ok = true }; });
        app.UseStaticFiles(new Microsoft.AspNetCore.Builder.StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot")) });
        app.MapFallback(() => Microsoft.AspNetCore.Http.Results.File(Path.GetFullPath("src/TodoGraph.Api/wwwroot/index.html"), "text/html"));
    }
    return app;
}
var app = Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.GetService<IMigrator>().MigrateAsync("20261110164158_AddProcessRefreshContinuation");
    db.TelegramSettings.Add(new() { Id = 1, ProtectedBotToken = "existing-protected-token", BotUsername = "existing", ChatId = 42 });
    await db.SaveChangesAsync();
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "EF model drift.");
    Check((await db.TelegramSettings.SingleAsync()).ChatId == 42, "VK migration changed Telegram.");
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(approval, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    foreach (var item in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(item.Id, item.CurrentProcessRun!, default);
}
await app.StartAsync();
var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
async Task Poll() { await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<VkInboxNotifier>().PollAsync(default); }
async Task Sync() { await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>().RefreshAsync(default, true); }
async Task<VkSettingsDto> Status() => (await http.GetFromJsonAsync<VkSettingsDto>("/api/settings/vk"))!;
async Task Modify(Action<VkSettingsRecord> change)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    change(await db.VkSettings.SingleAsync()); await db.SaveChangesAsync();
}
async Task<long> Prompt(string id)
{
    await using var scope = app.Services.CreateAsyncScope();
    var records = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().VkInteractions.Where(record => !record.Completed).ToArrayAsync();
    return records.Single(record => JsonDocument.Parse(record.RequestJson).RootElement.GetProperty("item").GetProperty("id").GetString() == id).MessageId;
}
async Task<long> ProcessPrompt(Guid id)
{
    await using var scope = app.Services.CreateAsyncScope();
    var records = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().VkInteractions.Where(record => !record.Completed).ToArrayAsync();
    return records.Single(record => JsonDocument.Parse(record.RequestJson).RootElement.GetProperty("item").GetProperty("projectTaskId").GetGuid() == id).MessageId;
}
async Task<ProcessRun> Run(Guid id)
{
    await using var scope = app.Services.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, default))!;
}
async Task Restart()
{
    http.Dispose(); await app.StopAsync(); await app.DisposeAsync();
    app = Build(); await app.StartAsync(); http = new() { BaseAddress = new Uri(app.Urls.Single()) };
}
static OpenCodeQuestion Question(string text, bool multiple = false, bool custom = true) => new(text, "Question", [new("Первый", "First"), new("Второй", "Second")], multiple, custom);
async Task AddQuestion(string id, params OpenCodeQuestion[] questions) { native.Questions[id] = new(id, "ses_native", questions, null); await Sync(); await Poll(); }
async Task<Guid> SeedWait(bool withWorkflow, bool legacyDocument = false)
{
    var owner = Project.Create("Additional VK process", root);
    var waiting = owner.CreateTask("Additional wait", []);
    waiting.StartProcess(withWorkflow ? approval : definition);
    waiting.CompleteCurrentProcessStage(new(null, null, "Тот же вопрос", "Wait", null)
    { Decision = withWorkflow ? new(false, "Wait", null) : null, Artifacts = legacyDocument ? [new("Legacy.md", "# Version")] : [] });
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(owner, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(waiting.Id, waiting.CurrentProcessRun!, default);
    await Poll();
    return waiting.Id;
}
async Task FillForm(Guid taskId)
{
    vk.Text("Денис", await ProcessPrompt(taskId)); await Poll();
    vk.Button(await ProcessPrompt(taskId), "Пропустить"); await Poll();
    vk.Button(await ProcessPrompt(taskId), "Да"); await Poll();
}

if (args.Contains("--serve"))
{
    Console.WriteLine($"BROWSER_URL={app.Urls.Single()}");
    await app.WaitForShutdownAsync();
    await app.DisposeAsync();
    return;
}

try
{
    await Poll(); Check(vk.Calls == 0 && !(await Status()).Configured, "Unconfigured channel made network calls.");
    Check((await http.PutAsJsonAsync("/api/settings/vk", new { groupId = -1, token })).StatusCode == HttpStatusCode.BadRequest, "Invalid community accepted.");
    Check((await http.PutAsJsonAsync("/api/settings/vk", new { groupId = 123, token, appUrl = "javascript:alert(1)" })).StatusCode == HttpStatusCode.BadRequest, "Unsafe URL accepted.");
    Check((await http.PostAsJsonAsync("/api/settings/vk/test", new { })).StatusCode == HttpStatusCode.BadRequest, "Unbound test accepted.");
    var connected = await http.PutAsJsonAsync("/api/settings/vk", new { groupId = 123, token, appUrl = "http://desktop:5207" });
    connected.EnsureSuccessStatusCode();
    Check(!(await connected.Content.ReadAsStringAsync()).Contains(token), "Token leaked via API.");
    await using (var scope = app.Services.CreateAsyncScope())
        Check(!(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().VkSettings.SingleAsync()).ProtectedToken.Contains(token), "Token not encrypted.");
    var command = (await Status()).BindingCommand!;
    vk.Text("/start wrong"); vk.Text(command, peer: 2_000_000_001); vk.Text(command, user: 200); vk.Text(command, group: 999);
    await Poll(); Check(!(await Status()).Connected, "Foreign/group/mismatched binding accepted.");
    await Modify(saved => saved.BindingExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1));
    vk.Text(command); await Poll(); Check(!(await Status()).Connected && (await Status()).BindingCommand is null, "Expired binding accepted.");
    await Modify(saved => saved.BindingExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10));
    vk.Text(command); await Poll(); Check((await Status()).Connected && (await Status()).BindingCommand is null, "Private binding failed.");
    vk.Text(command, peer: 200, user: 200); await Poll(); Check((await Status()).ChatName == "vk.com/id100", "Consumed code rebound channel.");
    var count = vk.Messages.Count; await Poll(); Check(vk.Messages.Count == count, "Duplicate notifications.");
    (await http.PostAsJsonAsync("/api/settings/vk/test", new { })).EnsureSuccessStatusCode();
    vk.FailAuth = true;
    Check((await http.PutAsJsonAsync("/api/settings/vk", new { groupId = 123, token })).StatusCode == HttpStatusCode.BadGateway && (await Status()).Connected, "Failed replacement destroyed connection.");
    vk.FailAuth = false;
    foreach (var method in new[] { "groups.getById", "groups.getLongPollServer" })
    foreach (var code in new[] { 7, 15, 100, 9876 })
    {
        vk.FailureMethod = method;
        vk.FailureCode = code;
        var rejected = await http.PutAsJsonAsync("/api/settings/vk", new { groupId = 123, token });
        Check(rejected.StatusCode == HttpStatusCode.BadGateway, "VK rejection was not mapped to 502.");
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        var detail = problem.GetProperty("detail").GetString()!;
        Check(detail.Contains($"Метод: {method}; код VK: {code}; HTTP: 200") && !detail.Contains(token) && !detail.Contains("request_params"), "Rejection diagnostic lost method/code or exposed raw secrets.");
        Check((await Status()).Connected, "Diagnostic failure destroyed previous connection.");
    }
    vk.FailureMethod = null;
    vk.FailureCode = 0;
    Console.WriteLine("PASS: both VK connection phases expose only method/code/HTTP diagnostics, including unknown errors; raw token-bearing errors stay private and prior connection survives.");
    Console.WriteLine("PASS: migration preserves Telegram, protected token, validation, private one-time binding, test, duplicate suppression, replacement safety.");

    foreach (var (action, label) in new[] { ("once", "Разрешить один раз"), ("always", "Разрешать всегда"), ("reject", "Отклонить") })
    {
        var id = "per_" + action;
        native.Permissions[id] = new(id, "ses_native", "bash", ["git status"], JsonSerializer.SerializeToElement(new { }), [], new("m", "c"));
        await Sync(); await Poll(); var message = await Prompt(id);
        var update = vk.Button(message, label); await Poll();
        Check(native.Replies.Count(reply => reply.Path == $"/permission/{id}/reply" && reply.Json.GetProperty("reply").GetString() == action) == 1, "Permission not routed.");
        await Modify(saved => saved.LongPollTs = (update - 1).ToString()); await Poll();
        Check(native.Replies.Count(reply => reply.Path == $"/permission/{id}/reply") == 1 && vk.Messages[message].Rows.Length == 0, "Permission replay or retained buttons.");
    }
    await AddQuestion("single", Question("Как продолжить?", custom: false));
    var single = await Prompt("single");
    vk.Text("Свой", single); vk.Button(single, "Первый", user: 200); vk.Button(single, "Первый", peer: 200); vk.Text("Первый");
    vk.RawButton("[]"); vk.RawButton("{\"command\":42}"); vk.RawButton("broken-json"); await Poll();
    Check(!native.Replies.Any(reply => reply.Path == "/question/single/reply"), "Foreign/unthreaded/custom=false answer accepted.");
    vk.Button(single, "Первый"); await Poll(); Check(vk.Messages[single].Text.StartsWith("✅ Решено") && vk.Messages[single].Text.Contains("Ответ:\nПервый"), "Final answer not edited in place.");

    await AddQuestion("many", Question("Выберите несколько", true), Question("Свой текст"));
    var first = await Prompt("many"); var old = vk.Messages[first].Rows[0][0].Payload;
    var selection = vk.Button(first, "Первый"); await Poll();
    await Modify(saved => saved.LongPollTs = (selection - 1).ToString()); await Poll();
    vk.RawButton(old); await Poll(); Check(vk.Messages[first].Rows[0][0].Label.StartsWith("✓"), "Replay/stale revision toggled selection.");
    await Restart(); await Poll(); vk.Button(first, "Второй"); await Poll(); vk.Text("Свой", first); await Poll();
    vk.FailNextPrompt = true; vk.Button(first, "Готово", prefix: true); await Poll();
    Check((await Status()).LastError is not null && !native.Replies.Any(reply => reply.Path == "/question/many/reply"), "Failed prompt advanced business reply.");
    await Poll(); var second = await Prompt("many"); Check(second != first && vk.Messages[first].Text.StartsWith("📝 Ответ сохранён"), "Draft prompt not recovered.");
    vk.Text("Старый", first); await Poll(); Check(!native.Replies.Any(reply => reply.Path == "/question/many/reply"), "Old prompt answered new question.");
    native.FailNextReply = true; vk.Text("Ответ", second); await Poll();
    Check(!native.Replies.Any(reply => reply.Path == "/question/many/reply"), "Failed OpenCode reply accepted.");
    vk.Text("/start server", second); await Poll();
    var answers = native.Replies.Single(reply => reply.Path == "/question/many/reply").Json.GetProperty("answers");
    Check(answers[0].EnumerateArray().Select(answer => answer.GetString()).SequenceEqual(["Первый", "Второй", "Свой"]) && answers[1][0].GetString() == "/start server", "Ordered/custom answers lost.");
    Check(vk.Messages[first].Text.StartsWith("✅ Решено") && vk.Messages[second].Text.StartsWith("✅ Решено"), "Not all prompts finalized.");

    await AddQuestion("pages", new OpenCodeQuestion("Много вариантов", "Pages", Enumerable.Range(0, 12).Select(i => new OpenCodeQuestionOption($"Вариант {i}", $"Описание {i}")).ToArray(), true, false));
    var paged = await Prompt("pages");
    for (var i = 0; i < 3; i++) { vk.Button(paged, "Варианты →"); await Poll(); }
    Check(vk.Messages[paged].Text.Contains("Описание 11"), "Paging omitted descriptions.");
    vk.Button(paged, "Вариант 11"); await Poll(); vk.Button(paged, "Готово", prefix: true); await Poll();
    Check(native.Replies.Single(reply => reply.Path == "/question/pages/reply").Json.GetProperty("answers")[0][0].GetString() == "Вариант 11", "Paged option misrouted.");
    await AddQuestion("reject", Question("Отклонить?")); vk.Button(await Prompt("reject"), "Отклонить запрос"); await Poll();
    Check(native.Replies.Any(reply => reply.Path == "/question/reject/reject"), "Reject not forwarded.");
    await AddQuestion("web", Question("Ответ из другого канала")); var web = await Prompt("web");
    (await http.PostAsJsonAsync("/api/inbox/questions/web/reply", new { answers = new[] { new[] { "Из Inbox" } } })).EnsureSuccessStatusCode();
    vk.Button(web, "Первый"); await Poll();
    Check(native.Replies.Count(reply => reply.Path == "/question/web/reply") == 1 && vk.Messages[web].Text.Contains("Из Inbox"), "Cross-channel answer repeated/lost.");
    await AddQuestion("changed", Question("До")); var changed = await Prompt("changed");
    native.Questions["changed"] = new("changed", "ses_native", [Question("После")], null);
    vk.Button(changed, "Первый"); await Poll(); Check(!native.Replies.Any(reply => reply.Path == "/question/changed/reply"), "Changed question accepted old control.");
    Console.WriteLine("PASS: permission/single/multi/multi-question/custom/paging/reject, sender and revision guards, restart, prompt recovery, OpenCode retry, cross-channel resolution.");

    var plainMessage = await ProcessPrompt(plain.Id); vk.Text("feature/parent", plainMessage); await Poll();
    Check((await Run(plain.Id)).PendingUserResponse == "feature/parent" && vk.Messages[plainMessage].Text.StartsWith("✅ Решено"), "Plain process reply not routed/resolved.");
    var nameMessage = await ProcessPrompt(form.Id); vk.Text("Денис", nameMessage); await Poll();
    vk.Button(await ProcessPrompt(form.Id), "Пропустить"); await Poll();
    var checkMessage = await ProcessPrompt(form.Id); vk.Button(checkMessage, "Нет"); await Poll();
    Check(await ProcessPrompt(form.Id) == checkMessage, "Required false checkbox advanced.");
    vk.Button(checkMessage, "Да"); await Poll(); var actionMessage = await ProcessPrompt(form.Id);
    Check(vk.Messages[actionMessage].Text.Contains("Engineering.md"), "Approval omitted document versions.");
    vk.Text("Принимаю", actionMessage); await Poll(); Check((await Run(form.Id)).Status == ProcessRunStatus.WaitingForUser, "Text bypassed explicit approval.");
    var approvedUpdate = vk.Button(actionMessage, "Принять результат"); await Poll();
    var approved = await Run(form.Id);
    Check(approved.LastUserAction is { IsApproval: true } approvalAction && approvalAction.Values["name"] == "Денис" && approvalAction.Values["read"] == "true" &&
        approvalAction.ArtifactIds.SequenceEqual(form.CurrentProcessRun!.LatestMarkdownArtifactIds()), "Workflow values/action/versions lost.");
    await Modify(saved => saved.LongPollTs = (approvedUpdate - 1).ToString()); await Poll();
    Check((await Run(form.Id)).TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment) == 1, "Approval replay submitted twice.");

    var stopped = await SeedWait(false); var stoppedPrompt = await ProcessPrompt(stopped);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await repository.GetForProjectTaskAsync(stopped, default))!;
        run.RequestStop(); run.RecordStopResult(null); await repository.SaveAsync(stopped, run, default);
    }
    vk.Text("Продолжай", stoppedPrompt); await Poll(); Check((await Run(stopped)).Status == ProcessRunStatus.Stopped, "VK resumed a stopped run.");
    var versions = await SeedWait(true, true); await FillForm(versions);
    var versionPrompt = await ProcessPrompt(versions);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await repository.GetForProjectTaskAsync(versions, default))!;
        run.AdoptDocument(run.LatestMarkdownArtifactIds().Single(), ArtifactDocumentType.EngineeringDecisions);
        await repository.SaveAsync(versions, run, default);
    }
    vk.Button(versionPrompt, "Принять результат"); await Poll();
    Check((await Run(versions)).Status == ProcessRunStatus.WaitingForUser && (await Run(versions)).LastUserAction is null &&
        await ProcessPrompt(versions) != versionPrompt, "Old document control approved a different version.");
    await FillForm(versions); vk.Button(await ProcessPrompt(versions), "Нужны доработки"); await Poll();
    Check((await Run(versions)).LastUserAction is { IsApproval: false, ActionId: "revise" }, "Revision intent became approval.");

    vk.FailNextSendAfterAccept = true;
    await AddQuestion("lost-send", Question("VK принял сообщение, но ответ потерялся"));
    var sentBeforeRetry = vk.Messages.Count; await Poll();
    Check(vk.Messages.Count == sentBeforeRetry && await Prompt("lost-send") != 0, "VK random_id did not recover accepted send without duplication.");

    await AddQuestion("edit", Question("Повтор редактирования")); var edit = await Prompt("edit");
    vk.FailNextEdit = true; vk.Button(edit, "Первый"); await Poll(); await Restart(); await Poll();
    Check(vk.Messages[edit].Text.StartsWith("✅ Решено") && native.Replies.Count(reply => reply.Path == "/question/edit/reply") == 1, "Final edit restart repeated business reply.");
    await AddQuestion("old", Question("Старый вопрос", multiple: true)); var oldPrompt = await Prompt("old");
    vk.Uneditable.Add(oldPrompt); var staleButton = vk.Messages[oldPrompt].Rows[0][0].Payload;
    vk.Button(oldPrompt, "Первый"); await Poll();
    var replacement = await Prompt("old");
    Check(replacement != oldPrompt && vk.Messages[replacement].Rows[0][0].Label.StartsWith("✓"), "Expired edit did not preserve selection in replacement.");
    vk.RawButton(staleButton); await Poll();
    Check(vk.Messages[replacement].Rows[0][0].Label.StartsWith("✓"), "Superseded controls altered replacement draft.");
    vk.Uneditable.Add(replacement);
    vk.Button(replacement, "Готово", prefix: true); await Poll();
    Check(native.Replies.Count(reply => reply.Path == "/question/old/reply") == 1 && vk.Messages.Values.Any(message => message.Text.StartsWith("✅ Решено") && message.Text.Contains("Старый вопрос")), "Expired final edit did not send summary.");
    var summaries = vk.Messages.Count; await Restart(); await Poll();
    Check(vk.Messages.Count == summaries && native.Replies.Count(reply => reply.Path == "/question/old/reply") == 1, "Replacement summary duplicated across restart.");
    vk.FailLongPoll = 2; await Poll(); await Poll(); Check((await Status()).LastError is null, "Long Poll key renewal failed.");
    vk.FailLongPoll = 1; await Poll(); await Poll(); Check((await Status()).LastError is null, "Long Poll ts recovery failed.");
    vk.FailLongPoll = 3; await Poll(); Check((await Status()).LastError?.Contains("устарела") == true, "Lost Long Poll history hidden."); await Poll();
    Console.WriteLine("PASS: plain/process forms, required checkbox, explicit approval, stale document and stopped-run guards, revision intent, accepted-send deduplication, durable edit retry, expired-edit question/summary replacement, Long Poll recovery.");

    native.Questions["background"] = new("background", "ses_native", [Question("Фоновый вопрос")], null); await Sync();
    using (var worker = new VkInboxWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<VkInboxWorker>.Instance))
    {
        await worker.StartAsync(default);
        try
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(20); long background = 0;
            while (background == 0 && DateTimeOffset.UtcNow < until)
            {
                await using var scope = app.Services.CreateAsyncScope();
                background = (await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().VkInteractions.ToArrayAsync()).FirstOrDefault(record => record.RequestJson.Contains("\"id\":\"background\""))?.MessageId ?? 0;
                if (background == 0) await Task.Delay(100);
            }
            Check(background != 0, "Worker didn't deliver prompt."); vk.Button(background, "Второй");
            while (!native.Replies.Any(reply => reply.Path == "/question/background/reply") && DateTimeOffset.UtcNow < until) await Task.Delay(100);
            Check(native.Replies.Any(reply => reply.Path == "/question/background/reply"), "Worker didn't forward button.");
        }
        finally { await worker.StopAsync(default); }
    }
    (await http.DeleteAsync("/api/settings/vk")).EnsureSuccessStatusCode(); var calls = vk.Calls; await Poll();
    Check(vk.Calls == calls && !(await Status()).Configured, "Disconnect didn't stop network.");
    Console.WriteLine("PASS: actual background worker delivers/answers without browser; disconnect stops VK only.");
}
finally { http.Dispose(); await app.StopAsync(); await app.DisposeAsync(); }
