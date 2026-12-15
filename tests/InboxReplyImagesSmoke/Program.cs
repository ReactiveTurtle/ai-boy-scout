using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Projects;
using TodoGraph.Api.Materials;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Inbox;
using ModuleContracts.Inbox;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine("artifacts", "inbox-reply-images", Guid.NewGuid().ToString("N"))).FullName;
var png = Convert.FromBase64String(await File.ReadAllTextAsync("tests/Fixtures/reply-image.png.base64"));
if (args.Contains("--native")) { await NativeImageChatCheck.RunAsync(root, png); return; }
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
builder.Services.AddInboxModule(Path.Combine(root, "fixture.db"));
builder.Services.AddScoped<IInboxFeedSource, TodoGraphInboxFeedSource>();
builder.Services.AddScoped<IInboxRequestResponder, TodoGraphInboxFeedSource>();
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<ProcessRunStopper>();
builder.Services.AddScoped<OpenCodeInboxCoordinator>();
builder.Services.AddSingleton<IProjectFolderPicker, WindowsProjectFolderPicker>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<OpenCodeInboxState>();
var transport = new InboxTransport(root);
using var upstream = new HttpClient(transport);
var client = new OpenCodeSessionClient(upstream, Options.Create(new OpenCodeServerOptions()));
builder.Services.AddSingleton<IOpenCodeSessionClient>(client);
await using var app = builder.Build();
await app.Services.InitializeInboxModuleAsync(default);
app.MapInboxModule();
app.MapInboxEndpoints(); app.MapProcessInboxEndpoints(); app.MapProcessRunEndpoints(); app.MapProjectEndpoints();
var definition = Definition.Create("Ответы с изображениями", "Проверь ответ пользователя");
definition.SetOpenCodeProfile("fixture/model", "Use task evidence", null);
var formDefinition = Definition.Create("Форма с изображениями", "Проверить замечания");
formDefinition.SetOpenCodeProfile("fixture/model", "Use task evidence", null);
var block = formDefinition.Blocks[0];
block.ConfigureStageBehavior(block.Stages[0].Id, "Явное решение", new ProcessStageWorkflow([new("finish", "Завершить", null, true)],
    [new("notes", "Замечания", StageInputKind.Multiline, true)], [new("approve", "Передать замечания", true)], true));
var project = Project.Create("Изображения в ответах", root);
var native = project.CreateTask("Нативный вопрос", []); native.StartProcess(definition);
native.CurrentProcessRun!.SetOpenCodeChat(native.CurrentProcessRun.CurrentStageExecutionId!.Value, "ses_native", "http://fixture/ses_native");
var plain = project.CreateTask("Текстовый вопрос этапа", []); plain.StartProcess(definition);
var browserFixture = args.Contains("--serve");
var image = ArtifactImage.FromBytes(png);
if (browserFixture)
{
    plain.CompleteCurrentProcessStage(new(null, null, "Прошлый вопрос", "Прошлый набор изображений", null)
        { Artifacts = [new("Прошлый экран.png", "") { Image = image }] });
    plain.SubmitProcessUserResponse("Продолжить");
}
plain.CompleteCurrentProcessStage(new(null, null, "Покажите результат на скриншоте", "Жду скриншот", null)
    { Artifacts = browserFixture ? [new("Текущий экран после изменений.png", "") { Image = image }] : [] });
var form = project.CreateTask("Вопрос с формой", []); form.StartProcess(formDefinition);
form.CompleteCurrentProcessStage(new(null, null, "Передайте замечания", "Жду решение", null) { Decision = new(false, "Нужен ответ", null) });
var taskPlain = browserFixture ? project.CreateTask("Ответ со страницы задачи", []) : null;
if (taskPlain is not null)
{
    taskPlain.StartProcess(definition);
    taskPlain.CompleteCurrentProcessStage(new(null, null, "Прошлый вопрос", "Жду ответ", null)
        { Artifacts = [new("Снимок предыдущего вопроса.png", "") { Image = image }] });
    taskPlain.SubmitProcessUserResponse("Ответ на прошлый вопрос");
    taskPlain.CompleteCurrentProcessStage(new(null, null, "Приложите снимок со страницы задачи", "Жду снимок", null)
        { Artifacts = [new("Снимок к текущему вопросу.png", "") { Image = image }] });
}
var taskForm = browserFixture ? project.CreateTask("Форма на странице задачи", []) : null;
taskForm?.StartProcess(formDefinition);
taskForm?.CompleteCurrentProcessStage(new(null, null, "Передайте замечания со страницы задачи", "Жду решение", null)
    { Decision = new(false, "Нужен ответ", null), Artifacts = [new("Снимок для замечаний.png", "") { Image = image }] });
var visual = browserFixture ? project.CreateTask("Визуальная приёмка", []) : null;
visual?.StartProcess(definition);
if (visual?.CurrentProcessRun is { } visualRun)
    visualRun.SetOpenCodeChat(visualRun.CurrentStageExecutionId!.Value, "ses_visual", "http://fixture/ses_visual");
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    await definitions.AddAsync(definition, default); await definitions.AddAsync(formDefinition, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    foreach (var task in project.Tasks) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    await scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>().RefreshAsync(default, true);
}
app.MapGet("/fixture", () => new { projectId = project.Id, nativeId = native.Id, plainId = plain.Id, formId = form.Id, taskPlainId = taskPlain?.Id, taskFormId = taskForm?.Id });
app.MapGet("/api/processes", () => Array.Empty<object>());
if (args.Contains("--serve"))
{
    var provider = new PhysicalFileProvider(Path.GetFullPath(Environment.GetEnvironmentVariable("TODOGRAPH_SMOKE_UI") ?? "src/TodoGraph.Api/wwwroot"));
    app.UseStaticFiles(new StaticFileOptions { FileProvider = provider });
    app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = provider });
}
await app.StartAsync();
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
if (args.Contains("--serve")) { Console.WriteLine("FIXTURE " + app.Urls.Single()); await app.WaitForShutdownAsync(); return; }
var nativePath = "/api/inbox/questions/que_native/reply-with-images";
transport.FailFilesOnce = true;
var failed = await Upload(nativePath, new { answers = new[] { new[] { "Скриншот приложен" } } });
Check(failed.StatusCode == HttpStatusCode.ServiceUnavailable && transport.Replies == 0, "Agent was unblocked before failed image delivery.");
Check((await Read(native)).Artifacts.Count(item => item.Kind == ProcessArtifactKind.Image) == 1, "Failed delivery lost the durable copy.");
(await Upload(nativePath, new { answers = new[] { new[] { "Скриншот приложен" } } })).EnsureSuccessStatusCode();
Check((await Read(native)).Artifacts.Count(item => item.Kind == ProcessArtifactKind.Image) == 1, "Retry duplicated image artifacts.");
Check(transport.Replies == 1 && transport.Files.Count == 1 && transport.Files[0].SequenceEqual(png), "Native agent did not receive exact bytes once.");
Check((await Upload(nativePath, new { answers = new[] { new[] { "stale" } } })).StatusCode == HttpStatusCode.Conflict, "Settled native request accepted images.");
var waits = (await http.GetFromJsonAsync<OpenCodeInboxItem[]>("/api/inbox"))!;
var plainWait = waits.Single(item => item.ProjectTaskId == plain.Id);
foreach (var task in new[] { plain, form })
{
    var snapshot = (await http.GetFromJsonAsync<ProcessRunDto>($"/api/projects/{project.Id}/tasks/{task.Id}/process-run"))!;
    Check(snapshot.CurrentWaitRequestId == waits.Single(item => item.ProjectTaskId == task.Id).Id,
        "The task screen and Inbox must address the same pending request.");
}
var plainPath = $"/api/inbox/processes/{plainWait.Id}/reply-with-images";
Check((await Upload(plainPath, new { response = " " })).StatusCode == HttpStatusCode.BadRequest, "Blank response accepted.");
Check((await Upload(plainPath, new { response = "bad" }, Encoding.UTF8.GetBytes("<svg/>"))).StatusCode == HttpStatusCode.BadRequest, "Forged image MIME accepted.");
Check((await Read(plain)).Artifacts.Count == 0, "Rejected uploads left artifacts.");
(await Upload(plainPath, new { response = "Нужный экран приложен" })).EnsureSuccessStatusCode();
var resumed = await Read(plain);
Check(resumed.Status == ProcessRunStatus.Running && resumed.PendingUserResponse == "Нужный экран приложен" && resumed.Artifacts.Single().Kind == ProcessArtifactKind.Image,
    "Plain process response/images were not durable.");
Check((await Upload(plainPath, new { response = "stale" })).StatusCode == HttpStatusCode.Conflict, "Stale process wait accepted images.");
var formWait = waits.Single(item => item.ProjectTaskId == form.Id);
var formRun = await Read(form);
var action = new ContinueStageRequest(formRun.Id, formRun.CurrentStageExecutionId!.Value, formRun.PendingInteractionId!.Value,
    "approve", new Dictionary<string, string> { ["notes"] = "Исправить участок на скриншоте" }, []);
(await Upload($"/api/inbox/processes/{formWait.Id}/continue-with-images", action)).EnsureSuccessStatusCode();
Check((await Read(form)).Artifacts.Single().Kind == ProcessArtifactKind.Image, "Workflow action lost images.");
foreach (var task in new[] { native, plain, form })
{
    await using var scope = app.Services.CreateAsyncScope();
    var reader = new TaskMaterialsReader(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>());
    var document = (await reader.ReadAsync(project.Id, task.Id, true, default))!;
    var material = document.Data["artifacts"]!.AsArray().Single(item => item!["kind"]!.GetValue<string>() == "Image")!;
    Check(Convert.FromBase64String(material["content"]!.GetValue<string>()).SequenceEqual(png) && material["sourceSystem"]!.GetValue<string>() == "InboxReply",
        "Full task materials lost the reply image bytes/provenance.");
    var detail = (await reader.ReadArtifactAsync(project.Id, task.Id, Guid.Parse(material["id"]!.GetValue<string>()), default))!;
    Check(Convert.FromBase64String(detail["artifact"]!["content"]!.GetValue<string>()).SequenceEqual(png), "Material artifact detail lost image bytes.");
    var sanitized = MaterialsRedaction.Sanitize(document.Data);
    Check(Convert.FromBase64String(sanitized["artifacts"]!.AsArray().Single(item => item!["kind"]!.GetValue<string>() == "Image")!["content"]!.GetValue<string>()).SequenceEqual(png),
        "Snapshot material sanitization changed the image content.");
}
Console.WriteLine("PASS reply images in full task materials, artifact details and sanitized snapshot input: original bytes and InboxReply provenance preserved.");
// Exercise actual context delivery: new images must arrive before resumed work, only once per execution.
var input = new OpenCodeStageInput(project.Name, root, project.Id, plain.Id, null, null, plain.Description, plain.InitialDescription,
    null, null, null, null, null, null, definition.Id, definition.Name, resumed.CurrentBlockId!.Value, resumed.CurrentStageId!.Value,
    "Stage", 1, null, "fixture/model", null, "Base", "Use evidence", [], resumed.TaskLog, resumed.Artifacts, []);
await client.AddTaskLogContextAsync("ses_plain", root, resumed.CurrentStageExecutionId!.Value, input, default);
var filesAfterContext = transport.Files.Count;
await client.AddTaskLogContextAsync("ses_plain", root, resumed.CurrentStageExecutionId.Value, input, default);
Check(filesAfterContext == 2 && transport.Files.Count == filesAfterContext, "Resumed context lost/duplicated the reply image.");
// A real worker must retain a native reply image appended while it was awaiting the model,
// collect the completed response after reloading, and never repeat the Stage work.
await using (var scope = app.Services.CreateAsyncScope())
{
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
    foreach (var task in new[] { native, plain, form })
        await handler.SubmitStageResultAsync(project.Id, task.Id, new(null, null, null, "Done", null)
            { Decision = task.Id == form.Id ? new(true, "Ответ принят", "finish") : null }, default);
}
Guid workerTaskId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var owner = (await projects.GetByIdAsync(project.Id, default))!;
    var task = owner.CreateTask("Ответ во время работы агента", []);
    task.StartProcess(definition);
    workerTaskId = task.Id;
    transport.WorkerExecution = task.CurrentProcessRun!.CurrentStageExecutionId!.Value;
    task.CurrentProcessRun.SetOpenCodeChat(transport.WorkerExecution.Value, "ses_worker", "http://fixture/ses_worker");
    await projects.SaveChangesAsync(default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun, default);
}
using (var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client,
    app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>()))
{
    await worker.StartAsync(default);
    try
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (transport.WorkerWorkId is null) await Task.Delay(50, deadline.Token);
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OpenCodeInboxCoordinator>().RefreshAsync(deadline.Token, true);
        (await Upload("/api/inbox/questions/que_worker/reply-with-images", new { answers = new[] { new[] { "Скриншот приложен" } } })).EnsureSuccessStatusCode();
        while (true)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var current = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(workerTaskId, deadline.Token);
            if (current?.Status == ProcessRunStatus.WaitingForUser)
            {
                Check(current.Artifacts.Single().Kind == ProcessArtifactKind.Image && current.StageExecutions.Count == 1 &&
                    current.CurrentStageExecutionId == transport.WorkerExecution && transport.WorkerWorkPosts == 1,
                    "Concurrent native image replayed work or lost the artifact/execution.");
                break;
            }
            await Task.Delay(100, deadline.Token);
        }
    }
    finally { await worker.StopAsync(default); }
}
Console.WriteLine("PASS multipart/native/step/form replies, file-before-unblock, retry deduplication, exact bytes, rejected/stale uploads and idempotent resumed image context.");
Console.WriteLine("PASS in-flight worker/native question: reply image survives authoritative reload; completed result collected once, same execution/chat, one work prompt.");
await app.StopAsync();

async Task<ProcessRun> Read(ProjectTask task)
{
    await using var scope = app.Services.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
}
async Task<HttpResponseMessage> Upload(string path, object payload, byte[]? bytes = null)
{
    using var content = new MultipartFormDataContent();
    content.Add(new StringContent(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))), "payload");
    var file = new ByteArrayContent(bytes ?? png); file.Headers.ContentType = new("image/png");
    content.Add(file, "images", "Скриншот с длинным русским именем.png");
    return await http.PostAsync(path, content);
}
static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

sealed class InboxTransport(string directory) : HttpMessageHandler
{
    public bool Pending = true;
    public bool FailFilesOnce;
    public int Replies;
    public Guid? WorkerExecution;
    public string? WorkerWorkId;
    public int WorkerWorkPosts;
    private bool workerReplied;
    public readonly List<byte[]> Files = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<object>> messages = new();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/project" || path == "/permission") return Json(Array.Empty<object>());
        if (path == "/question")
        {
            object Question(string id, string sessionID) => new { id, sessionID, questions = new[] {
                new { header = "Нужен скриншот", question = "Пришлите изображение с вашим ответом", options = new[] { new { label = "Скриншот приложен", description = "Посмотрите приложенный экран" } }, multiple = false, custom = true } } };
            var questions = new List<object>();
            if (Pending) questions.Add(Question("que_native", "ses_native"));
            if (WorkerWorkId is not null && !workerReplied) questions.Add(Question("que_worker", "ses_worker"));
            return Json(questions);
        }
        if (path == "/session/status") return Json(new { });
        if (path == "/question/que_native/reply") { if (Files.Count == 0) throw new Exception("No files before native reply"); Replies++; Pending = false; return Json(new { }); }
        if (path == "/question/que_worker/reply")
        {
            workerReplied = true;
            var result = new { title = (string?)null, description = (string?)null, userPrompt = "Принять приложенную картинку?", conclusion = "Картинка получена", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null, artifacts = Array.Empty<object>() };
            var workerMessages = messages["ses_worker"];
            lock (workerMessages) workerMessages.Add(new { info = new { id = "answer_worker", role = "assistant", parentID = WorkerWorkId, finish = "stop", time = new { completed = 1 } },
                parts = new[] { new { type = "text", text = JsonSerializer.Serialize(result) } } });
            return Json(new { });
        }
        if (request.Method == HttpMethod.Patch) return Json(new { });
        var session = path.Split('/')[2];
        var entries = messages.GetOrAdd(session, _ => []);
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) { lock (entries) return Json(entries.ToArray()); }
        if (request.Method == HttpMethod.Get) return Json(new { id = session, title = "Inbox fixture", directory });
        using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var body = document.RootElement;
        var parts = body.GetProperty("parts").Clone();
        var files = parts.EnumerateArray().Where(part => part.GetProperty("type").GetString() == "file").ToArray();
        if (files.Length > 0 && FailFilesOnce) { FailFilesOnce = false; return new(HttpStatusCode.ServiceUnavailable); }
        foreach (var file in files)
        {
            if (!body.GetProperty("noReply").GetBoolean()) throw new Exception("Files prematurely resumed execution");
            Files.Add(Convert.FromBase64String(file.GetProperty("url").GetString()!.Split(',')[1]));
        }
        lock (entries) entries.Add(new { info = new { id = body.GetProperty("messageID").GetString(), role = "user" }, parts });
        if (session == "ses_worker" && path.EndsWith("/prompt_async")) { WorkerWorkId = body.GetProperty("messageID").GetString(); WorkerWorkPosts++; }
        return Json(new { });
    }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
