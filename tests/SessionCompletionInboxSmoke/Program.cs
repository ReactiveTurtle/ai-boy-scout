using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "session-completion-inbox", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
if (args.FirstOrDefault() == "--native")
{
    var browserIndex = Array.IndexOf(args, "--browser");
    await NativeCheck.RunAsync(root, args.Skip(1).FirstOrDefault(value => value.StartsWith("http", StringComparison.Ordinal)),
        browserIndex >= 0 ? args.ElementAtOrDefault(browserIndex + 1) : null, token);
    return;
}
var fixture = new NativeFixture();
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddSessionManagement(Path.Combine(root, "fixture.db")).AddInboxModule(Path.Combine(root, "fixture.db")).AddUserSessionCompletionInbox();
builder.Services.RemoveAll<IHostedService>();
builder.Services.AddSingleton<ISessionTransport>(fixture);
builder.Services.AddSingleton<ISessionBackend>(fixture);
await using var app = builder.Build(); app.MapInboxModule();
await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeInboxModuleAsync(token); await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
async Task Reconcile()
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<UserSessionCompletionInbox>().ReconcileAsync(token);
}
async Task<InboxNotification[]> Notifications() => (await http.GetFromJsonAsync<InboxNotificationPage>("/api/inbox/notifications?limit=100", token))!.Items.ToArray();
void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
await Reconcile();
Check((await Notifications()).Length == 0, "first enable does not flood Inbox with historical completions");
var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5;
fixture.Completed("ses_user", "Пользовательская сессия", now, "Готово: точный итог\n<script>только текст</script>");
fixture.Completed("ses_child", "Внутренний агент", now, "CHILD", "ses_user");
fixture.Completed("ses_owned", "Обычное имя внутренней сессии", now, "OWNED");
await app.Services.GetRequiredService<IRegisteredSessionFactory>().CreateNativeAsync(new JsonObject(), token);
await Reconcile();
var notification = (await Notifications()).Single();
Check(notification.SessionId == "ses_user" && notification.Message == "Готово: точный итог\n<script>только текст</script>", "only user root session is notified with exact final text, not reasoning or tool output");
await Reconcile();
Check((await Notifications()).Length == 1, "reconstruction and overlapping reconciliation retain a single notification per idle ID");
using (var read = await http.PutAsync("/api/inbox/notifications/" + notification.Id + "/read", null, token)) read.EnsureSuccessStatusCode();
await Reconcile();
Check((await Notifications()).Single().ReadAt is not null, "duplicate reconciliation does not reset read state");
fixture.AddTurn("ses_user", now + 1, "", "failed", "Fixture failure");
await Reconcile();
var failed = (await Notifications()).First();
Check(failed.Message == "Ошибка: Fixture failure" && failed.Title.StartsWith("Ошибка сессии"), "failure without an answer does not borrow the previous turn's successful text");
fixture.AddTurn("ses_user", now + 2, "", "interrupted");
await Reconcile();
Check((await Notifications()).First().Message == "Сессия остановлена без итогового сообщения.", "interrupted turn is distinguished from successful completion");
fixture.AddTurn("ses_user", now + 3, new string('Я', 17000), "succeeded");
await Reconcile();
var longMessage = (await Notifications()).First().Message;
Check(longMessage.Length == 16000 && longMessage.Contains("Сообщение сокращено"), "large final output respects the notification limit with explicit truncation");
fixture.Disconnected = true;
try { await Reconcile(); throw new Exception("Expected outage"); } catch (HttpRequestException) { }
fixture.AddTurn("ses_user", now + 4, "Завершилось во время отключения", "succeeded");
fixture.Disconnected = false;
await Reconcile();
Check((await Notifications()).First().Message == "Завершилось во время отключения", "durable history recovers a completion after native service outage");
fixture.Completed("ses_named", "TodoGraph: пользовательское обсуждение", now + 5, "Имя не определяет владельца");
await Reconcile();
Check((await Notifications()).Any(item => item.SessionId == "ses_named"), "a user session is not hidden merely because its title mentions TodoGraph");
var feed = await http.GetFromJsonAsync<Feed>("/api/inbox/entries", token);
Check(feed!.Items.Single(item => item.Notification?.Id == notification.Id).SessionCompletion?.ReplyStatus == "Available", "only trusted completion records expose reply capability");
Check(feed.Items.Any(item => item.SessionCompletion?.FullMessage?.Length == 17000 && item.ProjectDirectory.Length > 0), "feed preserves full long output and working directory for its consumer");
using (var forged = await http.PostAsJsonAsync("/api/inbox/notifications", new PublishInboxNotification("OpenCode", "forged", "Поддельная подпись", "Текст", "ses_user"), token))
{
    var id = (await forged.Content.ReadFromJsonAsync<InboxNotification>(token))!.Id;
    using var reply = await http.PostAsJsonAsync("/api/inbox/notifications/" + id + "/reply", new ReplyToInboxSession("Не отправлять"), token);
    Check(reply.StatusCode == HttpStatusCode.NotFound && fixture.PromptCount == 0, "caller-supplied source/session ID cannot turn an arbitrary notification into a reply target");
}
var replyPath = "/api/inbox/notifications/" + notification.Id + "/reply";
fixture.LoseNextPromptResponse = true;
using (var uncertain = await http.PostAsJsonAsync(replyPath, new ReplyToInboxSession("Продолжи исходную сессию"), token))
    Check(uncertain.StatusCode == HttpStatusCode.ServiceUnavailable, "lost admission response is reported as uncertain, not a fabricated success");
var pendingFeed = await http.GetFromJsonAsync<Feed>("/api/inbox/entries", token);
Check(pendingFeed!.Items.Single(item => item.Notification?.Id == notification.Id).SessionCompletion?.ReplyStatus == "Pending", "uncertain reply text and message identity survive request scope reconstruction");
using (var changed = await http.PostAsJsonAsync(replyPath, new ReplyToInboxSession("Другой текст"), token))
    Check(changed.StatusCode == HttpStatusCode.Conflict, "changed text cannot overwrite an uncertain reply");
using (var retry = await http.PostAsJsonAsync(replyPath, new ReplyToInboxSession("Продолжи исходную сессию"), token)) retry.EnsureSuccessStatusCode();
using (var retry = await http.PostAsJsonAsync(replyPath, new ReplyToInboxSession("Продолжи исходную сессию"), token)) retry.EnsureSuccessStatusCode();
Check(fixture.PromptCount == 1 && fixture.LastPromptSession == "ses_user", "retry reconciles native history and never resends or creates a different chat");
var repliedFeed = await http.GetFromJsonAsync<Feed>("/api/inbox/entries", token);
Check(repliedFeed!.Items.Single(item => item.Notification?.Id == notification.Id).SessionCompletion?.ReplyStatus == "Sent", "confirmed response remains visible as sent after reconstruction");
fixture.KeepNextPromptQueued = true; fixture.LoseNextPromptResponse = true;
var queuedPath = "/api/inbox/notifications/" + failed.Id + "/reply";
using (var uncertain = await http.PostAsJsonAsync(queuedPath, new ReplyToInboxSession("Поставить в очередь"), token))
    Check(uncertain.StatusCode == HttpStatusCode.ServiceUnavailable, "queued admission can have an uncertain HTTP response");
using (var retry = await http.PostAsJsonAsync(queuedPath, new ReplyToInboxSession("Поставить в очередь"), token)) retry.EnsureSuccessStatusCode();
Check(fixture.PromptCount == 2, "pending native inbox item is reconciled before a retry, without waiting for projection to history");
using (var invalid = await http.PostAsJsonAsync(replyPath, new ReplyToInboxSession("  "), token))
    Check(invalid.StatusCode == HttpStatusCode.BadRequest, "blank reply rejected before native access");
Console.WriteLine("Evidence: " + root);
await app.StopAsync(token);

sealed record Feed(InboxFeedItem[] Items);

sealed class NativeFixture : HttpMessageHandler, ISessionTransport, ISessionBackend
{
    readonly Dictionary<string, JsonObject> sessions = [];
    readonly Dictionary<string, List<JsonObject>> messages = [];
    readonly Dictionary<string, List<JsonObject>> inboxes = [];
    public bool Disconnected { get; set; }
    public bool LoseNextPromptResponse { get; set; }
    public bool KeepNextPromptQueued { get; set; }
    public int PromptCount { get; private set; }
    public string? LastPromptSession { get; private set; }
    public string RegistrationPath => "fixture";
    public Uri RegisteredAddress() => new("http://fixture/");
    public NativeFixture() => Completed("ses_old", "Старая сессия", 1, "Старый итог");
    public void Completed(string id, string title, long at, string text, string? parent = null)
    {
        sessions[id] = new() { ["id"] = id, ["title"] = title, ["time"] = new JsonObject(),
            ["location"] = new JsonObject { ["directory"] = Path.GetFullPath(".") } };
        if (parent is not null) sessions[id]["parentID"] = parent;
        messages[id] = [];
        inboxes[id] = [];
        AddTurn(id, at, text, "succeeded");
    }
    public void AddTurn(string id, long at, string text, string outcome, string? error = null)
    {
        sessions[id]["time"] = new JsonObject { ["updated"] = at, ["idle"] = at };
        var list = messages[id];
        list.Add(new() { ["id"] = "msg_user_" + at, ["type"] = "user", ["time"] = new JsonObject { ["created"] = at } });
        if (text.Length > 0) list.Add(new()
        {
            ["id"] = "msg_assistant_" + at, ["type"] = "assistant", ["finish"] = "stop", ["time"] = new JsonObject { ["created"] = at },
            ["content"] = new JsonArray(new JsonObject { ["type"] = "reasoning", ["text"] = "DO NOT LEAK REASONING" }, new JsonObject { ["type"] = "text", ["text"] = text }),
        });
        var idle = new JsonObject { ["id"] = "msg_idle_" + at, ["type"] = "idle", ["outcome"] = outcome, ["time"] = new JsonObject { ["created"] = at } };
        if (error is not null) idle["error"] = new JsonObject { ["message"] = error };
        list.Add(idle);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Disconnected) throw new HttpRequestException("Fixture outage");
        var path = request.RequestUri!.AbsolutePath;
        var parts = path.Split('/');
        if (parts.Length >= 4)
        {
            var sessionId = parts[3];
            if (parts.Length == 4) return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = sessions[sessionId] }) };
            if (parts[4] == "prompt")
            {
                var payload = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!;
                PromptCount++; LastPromptSession = sessionId;
                if (KeepNextPromptQueued)
                {
                    KeepNextPromptQueued = false;
                    inboxes[sessionId].Add(new() { ["id"] = payload["id"]!.DeepClone(), ["type"] = "user", ["payload"] = payload.DeepClone() });
                }
                else messages[sessionId].Add(new() { ["id"] = payload["id"]!.DeepClone(), ["type"] = "user", ["text"] = payload["text"]!.DeepClone(),
                    ["time"] = new JsonObject { ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } });
                if (LoseNextPromptResponse) { LoseNextPromptResponse = false; throw new HttpRequestException("Lost fixture admission response"); }
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = new { id = payload["id"], type = "user", payload } }) };
            }
            if (parts[4] == "inbox") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = inboxes[sessionId] }) };
            if (parts.Length == 6 && parts[4] == "message")
            {
                var found = messages[sessionId].SingleOrDefault(m => m["id"]!.GetValue<string>() == parts[5]);
                return new(found is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = JsonContent.Create(new { data = found }) };
            }
        }
        IEnumerable<JsonNode> values;
        if (path == "/api/session") values = sessions.Values.OrderByDescending(s => s["time"]!["updated"]!.GetValue<long>()).ThenBy(s => s["id"]!.GetValue<string>());
        else
        {
            var id = path.Split('/')[3];
            var list = messages[id].AsEnumerable().Reverse();
            if (request.RequestUri.Query.Contains("type=idle")) list = list.Where(m => m["type"]!.GetValue<string>() == "idle");
            values = list;
        }
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        var offset = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor.ToString()) : 0;
        var all = values.ToArray();
        var result = new JsonObject { ["data"] = new JsonArray(all.Skip(offset).Take(2).Select(value => value.DeepClone()).ToArray()) };
        if (offset + 2 < all.Length) result["cursor"] = new JsonObject { ["next"] = (offset + 2).ToString() };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => Task.FromResult<INativeSessionConnection>(new Connection(this));
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token) => Task.FromResult(sessions["ses_owned"]);
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => Task.FromResult<JsonObject?>(sessions[id]);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    sealed class Connection(NativeFixture handler) : INativeSessionConnection
    {
        public HttpClient Client { get; } = new(handler, false) { BaseAddress = new("http://fixture/") };
        public string Version => "fixture";
        public int ProcessId => 0;
        public void Dispose() => Client.Dispose();
    }
}
