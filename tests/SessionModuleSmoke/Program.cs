using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;
using Inbox;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
if (args.Contains("--deployed-read", StringComparer.Ordinal))
{
    await DeployedCheck.RunAsync();
    return;
}
var root = Path.GetFullPath(Path.Combine("artifacts", "session-module", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = timeout.Token;
var database = Path.Combine(root, "test.db");
var fake = new FakeBackend(root);
var live = args.Contains("--live", StringComparer.Ordinal);
WebApplication MakeApp()
{
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database);
    builder.Services.AddSessionManagement(database);
    builder.Services.AddInboxModule(database);
    if (!live) builder.Services.AddSingleton<ISessionBackend>(fake);
    var application = builder.Build();
    application.MapChatSessionEndpoints();
    return application;
}
var app = MakeApp();
string? ownedLiveSession = null;
async Task Initialize(WebApplication application)
{
    await using var scope = application.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await application.Services.InitializeSessionManagementAsync(token);
    await application.Services.InitializeInboxModuleAsync(token);
    await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "main model drift");
    await application.StartAsync(token);
}
async Task<int> Count(string table)
{
    // The identifiers below are test constants, never request values.
    Check(table is "chats" or "session_module_migrations" or "__EFMigrationsHistory", "bad test table");
    using var connection = new SqliteConnection("Data Source=" + database);
    await connection.OpenAsync(token);
    using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM " + table;
    return Convert.ToInt32(await command.ExecuteScalarAsync(token));
}
async Task<string> NativeId(Guid id)
{
    using var connection = new SqliteConnection("Data Source=" + database);
    await connection.OpenAsync(token);
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT OpenCodeSessionId FROM chats WHERE ChatId = $id";
    command.Parameters.AddWithValue("$id", id.ToString().ToUpperInvariant());
    return (string)(await command.ExecuteScalarAsync(token) ?? throw new Exception("Missing chat registration"));
}
try
{
    if (!live) await NativePaginationCheck.RunAsync(root, token);
    await Initialize(app);
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var mainMigrations = await Count("__EFMigrationsHistory");
    // Four original migrations, external link/send journal and coordinator binding.
    Check(mainMigrations > 0 && await Count("session_module_migrations") == 6, "module migrations share/overwrite main history");
    var response = await http.PostAsJsonAsync("/api/chats", new CreateChatRequest("Модуль сессий: изолированная проверка", root, null), token);
    Check(response.StatusCode == HttpStatusCode.Created, "session create failed: " + await response.Content.ReadAsStringAsync(token));
    var chat = (await response.Content.ReadFromJsonAsync<ChatInfo>(token))!;
    var nativeId = await NativeId(chat.ChatId);
    if (live) ownedLiveSession = nativeId;
    if (!live) Check(fake.LastPayload!["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph",
        "native session creation is missing AInbox TodoGraph provenance");
    Check(chat.ChatId != Guid.Empty && nativeId.StartsWith("ses_", StringComparison.Ordinal) && await Count("chats") == 1, "native ID not registered before success");
    Check(!(await response.Content.ReadAsStringAsync(token)).Contains(nativeId, StringComparison.Ordinal), "public API exposed native ID instead of ChatId");
    var read = (await http.GetFromJsonAsync<ChatInfo>($"/api/chats/{chat.ChatId}", token))!;
    Check(read == chat, "read did not resolve the persisted internal ID");
    var messages = (await http.GetFromJsonAsync<ChatMessages>($"/api/chats/{chat.ChatId}/messages?limit=10", token))!;
    Check(messages.ChatId == chat.ChatId, "messages lost internal chat identity");
    Check(await Count("__EFMigrationsHistory") == mainMigrations, "session module changed legacy migration history");
    try
    {
        using var unknown = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(Guid.NewGuid(), token);
        throw new Exception("unknown ChatId reached native transport");
    }
    catch (KeyNotFoundException) { }
    if (live)
    {
        using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
        var source = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(nativeId), token))!;
        Check(source["data"]?["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph",
            "actual native creation lost TodoGraph provenance");
        using var bound = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(chat.ChatId, token);
        Check(bound.ChatId == chat.ChatId && bound.NativeSessionId == nativeId, "registered transport lost ChatId mapping");
        Check(messages.Messages.Count == 0, "empty native chat already has model messages");
        await File.WriteAllTextAsync(Path.Combine(root, "native-result.json"), JsonSerializer.Serialize(new { chat, nativeId, modelRequests = 0 }), token);
        Console.WriteLine("PASS: real authenticated OpenCode v2 chat creation/read/messages via module HTTP API; GUID/native-ID mapping durable in isolated SQLite, no model prompt or user data mutation.");
        Console.WriteLine("Evidence: " + root);
        return;
    }
    Check(fake.LastPayload!["permissions"]![0]!["effect"]!.GetValue<string>() == "deny", "public create granted tools implicitly");
    var childResponse = await http.PostAsJsonAsync("/api/chats", new CreateChatRequest("Дочерний чат", root, chat.ChatId), token);
    Check(childResponse.StatusCode == HttpStatusCode.Created && fake.LastPayload!["parentID"]!.GetValue<string>() == nativeId, "parent internal ID was not resolved");
    var creates = fake.Creates;
    Check((await http.PostAsJsonAsync("/api/chats", new CreateChatRequest("Неизвестный parent", root, Guid.NewGuid()), token)).StatusCode == HttpStatusCode.NotFound && fake.Creates == creates, "unknown parent reached native create");
    Check((await http.PostAsJsonAsync("/api/chats", new CreateChatRequest(" ", root, null), token)).StatusCode == HttpStatusCode.BadRequest, "blank title accepted");
    Check((await http.PostAsJsonAsync("/api/chats", new CreateChatRequest("Bad path", "relative", null), token)).StatusCode == HttpStatusCode.BadRequest, "relative directory accepted");
    var reads = fake.Reads;
    Check((await http.GetAsync($"/api/chats/{Guid.NewGuid()}", token)).StatusCode == HttpStatusCode.NotFound && fake.Reads == reads, "unknown ChatId reached native read");
    Check((await http.GetAsync("/api/chats/ses_unregistered", token)).StatusCode == HttpStatusCode.NotFound && fake.Reads == reads, "native ID accepted as internal ID");
    Check((await http.GetAsync($"/api/chats/{chat.ChatId}/messages?limit=0", token)).StatusCode == HttpStatusCode.BadRequest, "unbounded/invalid message limit accepted");
    Check((await http.DeleteAsync($"/api/chats/{chat.ChatId}", token)).StatusCode == HttpStatusCode.MethodNotAllowed, "unrequested chat deletion endpoint exposed");
    Console.WriteLine("PASS: HTTP create/read/messages use ChatId; only confirmed native creation is registered; parents resolved; unknown/native IDs rejected without backend reads; deny-all default; no deletion endpoint.");

    // Old application clients keep their exact wire contract but cannot bypass registration in the host.
    using (var legacy = new HttpClient(new RegisteredSessionProtocolHandler(app.Services.GetRequiredService<IRegisteredSessionFactory>(), Path.Combine(root, "unused-registration.json")))
        { BaseAddress = new Uri("http://wire.fixture/") })
    {
        var before = await Count("chats");
        using var result = await legacy.PostAsJsonAsync("session?directory=" + Uri.EscapeDataString(root), new
        {
            title = "Legacy task/feedback client", parentID = nativeId, model = new { providerID = "fixture", modelID = "model" },
            permission = new[] { new { permission = "*", pattern = "*", action = "deny" } },
        }, token);
        Check(result.IsSuccessStatusCode, "legacy bridge failed");
        var body = (await result.Content.ReadFromJsonAsync<JsonObject>(token))!;
        Check(body["id"]!.GetValue<string>().StartsWith("ses_", StringComparison.Ordinal) && body["directory"]!.GetValue<string>() == root && await Count("chats") == before + 1,
            "legacy response changed or registration was bypassed");
        Check(fake.LastPayload!["parentID"]!.GetValue<string>() == nativeId && fake.LastPayload!["model"]!["id"]!.GetValue<string>() == "model" &&
            fake.LastPayload!["permissions"]![0]!["effect"]!.GetValue<string>() == "deny", "legacy model/permissions/parent projection changed");
        Check(fake.LastPayload!["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph",
            "legacy task/feedback creation bypassed AInbox TodoGraph provenance");
    }
    var stableCount = await Count("chats");
    fake.Fail = true;
    Check((await http.PostAsJsonAsync("/api/chats", new CreateChatRequest("Backend unavailable", root, null), token)).StatusCode == HttpStatusCode.ServiceUnavailable && await Count("chats") == stableCount,
        "failed native creation registered a chat");
    fake.Fail = false;
    fake.FixedId = "ses_repeated_native_result";
    var sessions = app.Services.GetRequiredService<IChatSessions>();
    var concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => sessions.CreateAsync(new("Concurrent native result", root, null), token)));
    Check(concurrent.Select(item => item.ChatId).Distinct().Count() == 1 && await Count("chats") == stableCount + 1, "concurrent duplicate native ID created different internal IDs");
    fake.FixedId = null;
    using (var cancelled = new CancellationTokenSource())
    {
        fake.AfterCreate = cancelled.Cancel;
        var retained = await sessions.CreateAsync(new("Cancelled after native response", root, null), cancelled.Token);
        fake.AfterCreate = null;
        Check(cancelled.IsCancellationRequested && await NativeId(retained.ChatId) is not null, "caller cancellation lost a known native ID");
    }
    Console.WriteLine("PASS: legacy transport creates through module with unchanged wire fields; backend failure saves nothing; concurrent duplicate IDs share one ChatId; known creation persists despite caller cancellation.");

    var persisted = await Count("chats");
    await app.StopAsync(token); await app.DisposeAsync();
    app = MakeApp(); await Initialize(app);
    using var restarted = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    Check((await restarted.GetFromJsonAsync<ChatInfo>($"/api/chats/{chat.ChatId}", token)) == chat && await Count("chats") == persisted && await Count("session_module_migrations") == 6,
        "restart changed registry IDs or repeated schema creation");
    fake.Sessions.TryRemove(nativeId, out _);
    Check((await restarted.GetAsync($"/api/chats/{chat.ChatId}", token)).StatusCode == HttpStatusCode.NotFound && await Count("chats") == persisted, "missing remote chat silently removed ownership fact");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var process = await scope.ServiceProvider.GetRequiredService<ProcessCatalogHandler>().CreateAsync("Legacy module still works", "Проверить результат.", token);
        Check(process.Id != Guid.Empty && await Count("__EFMigrationsHistory") == mainMigrations, "session module broke the existing process catalog");
    }
    Console.WriteLine("PASS: module and legacy EF histories coexist in one SQLite DB; restart preserves registry; missing native chat does not erase ownership; existing process catalog still works.");
    Console.WriteLine("Evidence: " + root);
}
finally
{
    if (ownedLiveSession is not null)
    {
        using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(CancellationToken.None);
        using var removed = await native.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(ownedLiveSession), CancellationToken.None);
        removed.EnsureSuccessStatusCode();
    }
    await app.StopAsync(CancellationToken.None); await app.DisposeAsync();
}

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class FakeBackend(string directory) : ISessionBackend
{
    public readonly ConcurrentDictionary<string, JsonObject> Sessions = new();
    public int Creates, Reads;
    public bool Fail;
    public string? FixedId;
    public Action? AfterCreate;
    public JsonObject? LastPayload;
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref Creates);
        if (Fail) throw new HttpRequestException("Fixture unavailable", null, HttpStatusCode.ServiceUnavailable);
        LastPayload = payload.DeepClone().AsObject();
        var id = FixedId ?? "ses_fixture_" + Guid.NewGuid().ToString("N");
        var session = new JsonObject { ["id"] = id, ["title"] = payload["title"]?.DeepClone(),
            ["location"] = payload["location"]?.DeepClone() ?? new JsonObject { ["directory"] = directory }, ["parentID"] = payload["parentID"]?.DeepClone() };
        Sessions[id] = session;
        AfterCreate?.Invoke();
        return Task.FromResult(session.DeepClone().AsObject());
    }
    public Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token)
    {
        Interlocked.Increment(ref Reads);
        return Task.FromResult(Sessions.TryGetValue(nativeSessionId, out var session) ? session.DeepClone().AsObject() : null);
    }
    public Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token) =>
        Task.FromResult<JsonObject?>(Sessions.ContainsKey(nativeSessionId) ? new JsonObject { ["data"] = new JsonArray(), ["cursor"] = new JsonObject() } : null);
}
