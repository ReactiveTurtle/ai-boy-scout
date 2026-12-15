using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Telegram;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;

const string token = "123456:abcdefghijklmnopqrstuvwxyz0123456789";
var root = Path.GetFullPath(Path.Combine("artifacts", "itr119-telegram", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var transport = new TelegramTransport();
var state = new OpenCodeInboxState();
var projectId = Guid.NewGuid();
var taskId = Guid.NewGuid();
var question = new OpenCodeInboxItem("que_1", "Question", "ses_1", "Session", "C:\\demo", null,
    new OpenCodeQuestionRequest("que_1", "ses_1", [new("Как продолжить?", "Выбор", [], false)], null))
{ ProjectId = projectId, ProjectTaskId = taskId, TaskTitle = "Проверить уведомления", TaskNumber = "TASK-1" };
var permission = new OpenCodeInboxItem("per_1", "Permission", "ses_1", "Session", "C:\\demo",
    new OpenCodePermissionRequest("per_1", "ses_1", "bash", ["git status"], JsonSerializer.SerializeToElement(new { }), [], new("m1", "c1")), null)
{ ProjectId = projectId, ProjectTaskId = taskId, TaskTitle = "Проверить уведомления", TaskNumber = "TASK-1" };
state.ReconcileFromEventStream([question, permission]);

WebApplication BuildHost(bool runWorker = false)
{
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
    builder.Services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys")), options => options.SetApplicationName("TodoGraph")));
    builder.Services.AddSingleton<TelegramGate>();
    builder.Services.AddSingleton(state);
    builder.Services.AddSingleton(new TelegramBotClient(new HttpClient(transport, disposeHandler: false)));
    builder.Services.AddScoped<TelegramSettingsService>();
    builder.Services.AddScoped<TelegramTokenProtector>();
    builder.Services.AddScoped<TelegramInboxNotifier>();
    builder.Services.AddScoped<TelegramInboxReplies>();
    builder.Services.AddScoped<TelegramResolutionSync>();
    builder.Services.AddSingleton<ProcessRunCancellation>();
    if (runWorker) builder.Services.AddHostedService<TelegramInboxWorker>();
    builder.Services.AddScoped<OpenCodeInboxCoordinator>();
    builder.Services.AddScoped<IProjectRepository, EfProjectRepository>();
    builder.Services.AddScoped<IProcessRunRepository, EfProcessRunRepository>();
    builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>();
    builder.Services.Configure<OpenCodeServerOptions>(_ => { });
    var app = builder.Build();
    app.MapTelegramSettingsEndpoints();
    if (args.Contains("--serve"))
    {
        app.MapGet("/api/settings/gitlab", () => new { userId = 123 });
        app.MapGet("/api/inbox", () => Array.Empty<object>());
        app.MapGet("/fixture/start", async (TelegramSettingsService service) =>
        {
            var current = await service.GetAsync(CancellationToken.None);
            transport.Start(10000, $"/start {Code(current)}", 100);
            return new { ok = true };
        });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot")) });
        app.MapFallback(() => Results.File(Path.GetFullPath("src/TodoGraph.Api/wwwroot/index.html"), "text/html"));
    }
    return app;
}

async Task Poll(WebApplication host)
{
    await using var scope = host.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TelegramInboxNotifier>().PollAsync(CancellationToken.None);
}
async Task Modify(WebApplication host, Action<TodoGraph.Infrastructure.Persistence.Entities.TelegramSettingsRecord> change)
{
    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    change(await db.TelegramSettings.SingleAsync());
    await db.SaveChangesAsync();
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task<TelegramSettingsDto> Status(HttpClient client) => (await client.GetFromJsonAsync<TelegramSettingsDto>("/api/settings/telegram"))!;
static string Code(TelegramSettingsDto settings) => new Uri(settings.BindingUrl!).Query.Split('=')[1];

var app = BuildHost();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    // Exercise a real upgrade from the immediately preceding migration.
    await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261109132554_AddTaskLastUpdatedAt");
    await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "EF snapshot differs from current model.");
}
await app.StartAsync();
var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
await Poll(app);
Check(transport.Calls == 0 && !(await Status(http)).Configured, "Unconfigured bot must not make calls.");
var invalid = await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = "bad", appUrl = (string?)null });
Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Bad token syntax must be rejected.");
var invalidUrl = await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = token, appUrl = "javascript:alert(1)" });
Check(invalidUrl.StatusCode == HttpStatusCode.BadRequest, "Non-HTTP app URL accepted.");
var expandedUrl = await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = token, appUrl = "http://desktop/" + new string('Я', 200) });
Check(expandedUrl.StatusCode == HttpStatusCode.BadRequest, "URL encoding can exceed message length budget.");
var beforeBind = await http.PostAsJsonAsync("/api/settings/telegram/test", new { });
Check(beforeBind.StatusCode == HttpStatusCode.BadRequest, "Test must require bound chat.");
var connected = await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = token, appUrl = "http://desktop:5207/" });
connected.EnsureSuccessStatusCode();
var raw = await connected.Content.ReadAsStringAsync();
Check(!raw.Contains(token) && raw.Contains("bindingUrl"), "Token leaked through settings API.");
var settings = await Status(http);
Check(settings.Configured && !settings.Connected && settings.BindingUrl!.StartsWith("https://t.me/todograph_test_bot?start="), "Missing binding link.");
await using (var scope = app.Services.CreateAsyncScope())
{
    var saved = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TelegramSettings.SingleAsync();
    Check(saved.ProtectedBotToken is not null && !saved.ProtectedBotToken.Contains(token), "Token is not protected at rest.");
}
var code = Code(settings);
transport.Start(1, "/start", 100);
transport.Start(2, "/start wrong", 100);
transport.Start(3, $"/start {code}", -100, "group");
await Poll(app);
Check(!(await Status(http)).Connected && transport.Sent.Count == 0, "Invalid/group starts bound recipient.");
await Modify(app, saved => saved.BindingExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1));
transport.Start(4, $"/start {code}", 100);
await Poll(app);
Check(!(await Status(http)).Connected && (await Status(http)).BindingUrl is null, "Expired link was accepted.");
await Modify(app, saved => saved.BindingExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10));
transport.Start(5, $"/start {code}", 100);
await Poll(app);
settings = await Status(http);
Check(settings.Connected && settings.BindingUrl is null && settings.ChatName == "@tester", "Valid private start did not bind or consume code.");
Check(transport.Sent.Count == 3, "Binding acknowledgement + two Inbox notifications expected.");
Check(transport.Sent.Any(message => message.Text.Contains("Как продолжить?") && message.Text.Contains($"http://desktop:5207/projects/{projectId}/tasks/{taskId}")), "Question notification or task link missing.");
Check(transport.Sent.Any(message => message.Text.Contains("git status") && message.Text.Contains("bash")), "Permission notification missing.");
await Poll(app);
Check(transport.Sent.Count == 3, "Repeated pending snapshot sent duplicates.");
transport.Start(6, $"/start {code}", 200);
await Poll(app);
Check(transport.Sent.Count == 3, "Consumed code was reused.");
(await http.PostAsJsonAsync("/api/settings/telegram/test", new { })).EnsureSuccessStatusCode();
Check(transport.Sent.Last().ChatId == 100 && transport.Sent.Count == 4 && transport.TestImages == 1,
    "Test did not send one neutral image to the bound recipient.");

// Full host restart: persisted protection keys, offset, recipient and delivery receipts survive.
http.Dispose();
await app.StopAsync();
await app.DisposeAsync();
app = BuildHost();
await app.StartAsync();
http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
await Poll(app);
Check(transport.Sent.Count == 4 && (await Status(http)).Connected, "Restart caused duplicates or lost connection.");
state.ReconcileFromEventStream([question, permission, question with { Id = "que_retry" }]);
transport.FailSend = true;
await Poll(app);
Check(transport.Sent.Count == 4 && (await Status(http)).LastError is not null, "Failed delivery acknowledged or error hidden.");
transport.FailSend = false;
await Poll(app);
Check(transport.Sent.Count == 5 && (await Status(http)).LastError is null, "Failed delivery was not retried/cleared.");
await Poll(app);
Check(transport.Sent.Count == 5, "Retried message duplicated.");
transport.FailAuth = true;
var rejectedToken = await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = token, appUrl = (string?)null });
Check(rejectedToken.StatusCode == HttpStatusCode.BadGateway && !(await rejectedToken.Content.ReadAsStringAsync()).Contains(token), "Rejected token leaked or was not surfaced.");
Check((await Status(http)).Connected, "Failed replacement destroyed original connection.");
transport.FailAuth = false;
var longMessage = TelegramInboxNotifier.FormatMessage(question with { TaskTitle = new string('Я', 5000) }, new string('x', 500));
Check(longMessage.Length <= 4096, "Telegram message exceeds limit.");
(await http.DeleteAsync("/api/settings/telegram")).EnsureSuccessStatusCode();
var calls = transport.Calls;
await Poll(app);
Check(transport.Calls == calls && !(await Status(http)).Configured, "Disconnect did not stop polling.");
Console.WriteLine("PASS: migrated SQLite, protected token/no API leak, invalid/expired/group/replayed start rejection, private binding, questions + permissions, links/length, duplicate suppression, host restart, retries, sanitized errors, test and disconnect.");

// Verify the actual hosted worker, without UI traffic or manual Poll calls.
http.Dispose();
await app.StopAsync();
await app.DisposeAsync();
state.ReconcileFromEventStream([question with { Id = "que_background" }]);
app = BuildHost(runWorker: true);
await app.StartAsync();
http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
(await http.PutAsJsonAsync("/api/settings/telegram", new { botToken = token, appUrl = (string?)null })).EnsureSuccessStatusCode();
var sentBeforeWorker = transport.Sent.Count;
transport.Start(1001, $"/start {Code(await Status(http))}", 100);
var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
while (transport.Sent.Count < sentBeforeWorker + 2 && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
Check(transport.Sent.Count == sentBeforeWorker + 2 && transport.Sent.Last().Text.Contains("Как продолжить?"),
    "Hosted worker did not bind and notify without browser/manual polling.");
(await http.DeleteAsync("/api/settings/telegram")).EnsureSuccessStatusCode();
Console.WriteLine("PASS: actual hosted worker binds /start and sends a new Inbox notification with no browser or manual poll.");

if (args.Contains("--serve"))
{
    // Isolated browser fixture, using the real endpoints and compiled Angular page.
    Console.WriteLine($"BROWSER_URL={app.Urls.Single()}");
    await app.WaitForShutdownAsync();
}
http.Dispose();
await app.StopAsync();
await app.DisposeAsync();

sealed class TelegramTransport : HttpMessageHandler
{
    public int Calls { get; private set; }
    public int TestImages { get; private set; }
    public bool FailAuth { get; set; }
    public bool FailSend { get; set; }
    public List<(long ChatId, string Text)> Sent { get; } = [];
    private readonly List<object> updates = [];
    public void Start(long id, string text, long chatId, string type = "private")
    {
        lock (updates) updates.Add(new
        {
            update_id = id,
            message = new { text, chat = new { id = chatId, type, username = "tester" } },
        });
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        var method = request.RequestUri!.Segments.Last();
        if (method == "sendPhoto" && request.Content is MultipartFormDataContent form)
        {
            var parts = form.ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
            var photo = parts["photo"];
            var bytes = await photo.ReadAsByteArrayAsync(ct);
            if (photo.Headers.ContentType?.MediaType != "image/png" || !(bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)) != 240 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)) != 120)
                throw new InvalidOperationException("Expected only the fixed neutral PNG in the bot check.");
            var caption = await parts["caption"].ReadAsStringAsync(ct);
            Sent.Add((long.Parse(await parts["chat_id"].ReadAsStringAsync(ct)), caption));
            TestImages++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result = new { message_id = Sent.Count } }) };
        }
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        if (method == "sendMessage" && json.RootElement.TryGetProperty("reply_markup", out var nullMarkup) && nullMarkup.ValueKind == JsonValueKind.Null)
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            { Content = JsonContent.Create(new { ok = false, description = "Bad Request: object expected as reply markup" }) };
        if (FailAuth || method == "sendMessage" && FailSend)
            return new HttpResponseMessage(FailAuth ? HttpStatusCode.Unauthorized : HttpStatusCode.ServiceUnavailable)
            { Content = JsonContent.Create(new { ok = false, description = request.RequestUri.ToString() }) };
        object result;
        if (method == "getMe") result = new { id = 123456, is_bot = true, username = "todograph_test_bot" };
        else if (method == "getUpdates")
        {
            var offset = json.RootElement.GetProperty("offset").GetInt64();
            lock (updates) result = updates.Select(update => JsonSerializer.SerializeToElement(update))
                .Where(update => update.GetProperty("update_id").GetInt64() >= offset).OrderBy(update => update.GetProperty("update_id").GetInt64()).ToArray();
        }
        else if (method == "sendMessage")
        {
            CheckPlain(json.RootElement);
            Sent.Add((json.RootElement.GetProperty("chat_id").GetInt64(), json.RootElement.GetProperty("text").GetString()!));
            result = new { message_id = Sent.Count };
        }
        else throw new InvalidOperationException($"Unexpected method {method}");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result }) };
    }
    private static void CheckPlain(JsonElement json)
    {
        if (json.TryGetProperty("parse_mode", out _) || json.GetProperty("text").GetString()!.Length > 4096)
            throw new InvalidOperationException("Unexpected parse mode / overlong message.");
    }
}
