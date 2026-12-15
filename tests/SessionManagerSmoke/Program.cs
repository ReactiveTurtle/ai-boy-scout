using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.FileProviders;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using ModuleContracts.Plugins;
using SessionManagement;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "session-manager", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins");
var package = Path.Combine(packages, "session-manager"); Directory.CreateDirectory(package);
foreach (var file in Directory.EnumerateFiles("artifacts/session-manager-package/session-manager", "*", SearchOption.AllDirectories))
{
    var destination = Path.Combine(package, Path.GetRelativePath("artifacts/session-manager-package/session-manager", file));
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
}
var backend = new FixtureBackend(output); var live = args.Contains("--live"); var database = Path.Combine(output, "test.db");
var created = new List<ChatInfo>(); string? liveNativeId = null;
WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddSessionManagement(database);
    builder.Services.AddSingleton<IPluginProjectSettings, NoProjects>();
    builder.Services.AddSingleton<IPluginAiProfiles, NoProjects>();
    if (!live) builder.Services.AddSingleton<ISessionBackend>(backend);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build(); plugins.Map(app);
    app.MapGet("/api/projects", () => Array.Empty<object>());
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>() });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.Combine(ui, "index.html"), "text/html"));
    return app;
}
const string path = "/api/plugins/session-manager/chats";
await using (var app = Build())
{
    await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
    using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var empty = (await http.GetFromJsonAsync<RegisteredChatPage>(path, token))!;
    Check(empty.Items.Count == 0 && empty.NextOffset is null, "Empty registry scanned native sessions");
    var sessions = app.Services.GetRequiredService<IChatSessions>();
    if (live)
    {
        try
        {
            created.Add(await sessions.CreateAsync(new("Session manager: owned empty native fixture", output, null), token));
            using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(created[0].ChatId, token);
            liveNativeId = connection.NativeSessionId;
            var page = (await http.GetFromJsonAsync<RegisteredChatPage>(path, token))!;
            Check(page.Items.Count == 1 && page.Items[0].ChatId == created[0].ChatId && page.Items[0].Error is null && page.Items[0].Directory == output, "Actual native catalog read failed");
            var messages = (await http.GetFromJsonAsync<ChatMessages>(path + "/" + created[0].ChatId + "/messages", token))!;
            Check(messages.Messages.Count == 0, "Empty native fixture unexpectedly has messages");
            await File.WriteAllTextAsync(Path.Combine(output, "live-result.json"), JsonSerializer.Serialize(new { passed = true, page, prompts = 0 }), token);
            Console.WriteLine("PASS actual authenticated OpenCode: own newly registered empty session, catalog and history; no model prompt. " + output);
        }
        finally
        {
            if (liveNativeId is not null)
            {
                using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(CancellationToken.None);
                using var deleted = await native.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(liveNativeId), CancellationToken.None); deleted.EnsureSuccessStatusCode();
            }
        }
        return;
    }
    for (var i = 0; i < 23; i++) created.Add(await sessions.CreateAsync(new("Сессия " + i + " · длинное русское название с результатами проверки и уточнением контекста", output, null), token));
    backend.Unregistered(); // Must never appear in the catalog or be read by the catalog.
    var all = new List<RegisteredChatSummary>(); int? offset = 0;
    while (offset is not null)
    {
        var page = (await http.GetFromJsonAsync<RegisteredChatPage>(path + "?limit=7&offset=" + offset, token))!;
        all.AddRange(page.Items); offset = page.NextOffset;
    }
    Check(all.Count == 23 && all.Select(item => item.ChatId).Distinct().Count() == 23 && backend.ForeignReads == 0, "Pagination/registered boundary broken");
    foreach (var expected in new[] { "Running", "Completed", "Interrupted", "Failed", "Missing", "Unavailable", "Unknown" })
        Check(all.Any(item => item.State == expected), "Missing state: " + expected);
    Check(backend.MaxConcurrent <= 4, "Native catalog fan-out unbounded");
    var before = backend.Reads;
    foreach (var query in new[] { "limit=0", "limit=51", "offset=-1", "offset=1000001" })
        Check((await http.GetAsync(path + "?" + query, token)).StatusCode == HttpStatusCode.BadRequest, "Invalid paging accepted");
    Check(backend.Reads == before, "Invalid paging reached backend");
    Check((await http.GetAsync(path + "/" + Guid.NewGuid() + "/messages", token)).StatusCode == HttpStatusCode.NotFound, "Unknown internal ID accepted");
    Check((await http.PostAsJsonAsync(path, new { title = "not allowed" }, token)).StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, "Viewer endpoint accepted unscoped create");
    using (var request = new HttpRequestMessage(HttpMethod.Get, path))
    {
        request.Headers.Add("Origin", "https://foreign.invalid");
        Check((await http.SendAsync(request, token)).StatusCode == HttpStatusCode.Forbidden, "Foreign Origin accepted");
    }
    var good = all.First(item => item.State == "Running");
    var messages1 = (await http.GetFromJsonAsync<ChatMessages>(path + "/" + good.ChatId + "/messages?limit=2", token))!;
    var messages2 = (await http.GetFromJsonAsync<ChatMessages>(path + "/" + good.ChatId + "/messages?limit=2&cursor=" + messages1.NextCursor, token))!;
    Check(messages1.Messages.Count == 2 && messages2.Messages.Count == 1 && messages2.NextCursor is null, "History pagination broken");
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), selected = good.ChatId }), token);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/SessionManagerSmoke/browser.mjs", app.Urls.Single(), good.ChatId.ToString(), output }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome failed: " + output);
    }
    Check(backend.Creates == 23 && backend.ForeignReads == 0, "Viewer mutated sessions or read unregistered session");
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    var installedManifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(package, "plugin.json"), token))!.AsObject();
    var expectedVersion = installedManifest["version"]!.GetValue<string>();
    for (var round = 1; round <= 6; round++)
    {
        // Exercise the private body type as well as success/error/history before measuring collection.
        var decision = await http.PostAsJsonAsync("/api/plugins/session-manager/projects/11111111-1111-1111-1111-111111111111/creations/22222222-2222-2222-2222-222222222222/decision",
            new { decisionId = 1, option = "postpone" }, token);
        Check(decision.StatusCode == HttpStatusCode.NotFound, "Private body binding failed before the controlled missing-project guard");
        var nextVersion = "0.2." + (round + 2);
        var state = await runtime.ReloadAsync("session-manager", expectedVersion, _ =>
        {
            installedManifest["version"] = nextVersion; File.WriteAllText(Path.Combine(package, "plugin.json"), installedManifest.ToJsonString()); return Task.CompletedTask;
        }, TimeSpan.FromSeconds(12), token);
        Check(state.RetiredGenerations == round && (await http.GetFromJsonAsync<RegisteredChatPage>(path + "?limit=50", token))!.Items.Count == 23,
            "Actual isolated session-manager failed collection/reload or lost registry"); expectedVersion = nextVersion;
    }
    await app.StopAsync(token);
}
await using (var restarted = Build())
{
    await restarted.Services.InitializeSessionManagementAsync(token); await restarted.StartAsync(token);
    using var http = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
    Check((await http.GetFromJsonAsync<RegisteredChatPage>(path + "?limit=50", token))!.Items.Select(item => item.ChatId).Order().SequenceEqual(created.Select(item => item.ChatId).Order()), "Registry lost after restart");
    await restarted.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(package, "disabled"), "Owned isolated fixture", token);
await using (var disabled = Build())
{
    await disabled.StartAsync(token); using var http = new HttpClient { BaseAddress = new(disabled.Urls.Single()) };
    Check((await http.GetAsync(path, token)).StatusCode == HttpStatusCode.NotFound, "Disabled plugin endpoint remained active");
    await disabled.StopAsync(token);
}
Console.WriteLine("PASS actual plugin DLL/HTTP/SQLite: registry-only paging, bounded concurrency, missing/unavailable, messages, Origin, restart, disable; no prompts/mutations. " + output);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }

sealed class NoProjects : IPluginProjectSettings, IPluginAiProfiles
{
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => throw new KeyNotFoundException();
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new KeyNotFoundException();
    public Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token) => throw new KeyNotFoundException();
    public Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken token) => throw new KeyNotFoundException();
}

sealed class FixtureBackend(string root) : ISessionBackend
{
    private readonly Dictionary<string, JsonObject> sessions = new();
    public int Creates, Reads, ForeignReads, MaxConcurrent; private int concurrent;
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        var number = Creates++; var id = "ses_fixture_" + number;
        var time = new JsonObject { ["created"] = 1795500000000L, ["updated"] = 1795500100000L, ["busy"] = number % 6 == 0 ? 200 : 100, ["idle"] = 150 };
        var session = new JsonObject { ["id"] = id, ["title"] = payload["title"]!.DeepClone(), ["location"] = new JsonObject { ["directory"] = root }, ["time"] = number % 6 == 5 ? null : time,
            ["outcome"] = (number % 6) switch { 1 => "succeeded", 2 => "failed", 3 => "interrupted", _ => null }, ["model"] = new JsonObject { ["providerID"] = "fixture", ["id"] = "explicit-model" } };
        sessions.Add(id, session); return Task.FromResult(session.DeepClone().AsObject());
    }
    public void Unregistered() => sessions.Add("ses_not_owned", new JsonObject { ["title"] = "Must never be read" });
    public async Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token)
    {
        Interlocked.Increment(ref Reads); var count = Interlocked.Increment(ref concurrent); MaxConcurrent = Math.Max(MaxConcurrent, count);
        try
        {
            if (nativeSessionId == "ses_not_owned") Interlocked.Increment(ref ForeignReads);
            await Task.Delay(10, token);
            if (nativeSessionId == "ses_fixture_4") throw new HttpRequestException("Private failure must not leak");
            return nativeSessionId == "ses_fixture_10" ? null : JsonNode.Parse(sessions[nativeSessionId].ToJsonString())!.AsObject();
        }
        finally { Interlocked.Decrement(ref concurrent); }
    }
    public Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token)
    {
        if (!sessions.ContainsKey(nativeSessionId)) return Task.FromResult<JsonObject?>(null);
        var all = new JsonArray(
            new JsonObject { ["id"] = "msg_user", ["type"] = "user", ["text"] = "Проверь состояние. <img src=x onerror=alert(1)>", ["time"] = new JsonObject { ["created"] = 1795500000000L } },
            new JsonObject { ["id"] = "msg_assistant", ["type"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "## Результат проверки\n\nСессия зарегистрирована. **История сохранена.**\n\n- Первый пункт\n- Второй пункт" }, new JsonObject { ["type"] = "tool", ["tool"] = "read", ["state"] = new JsonObject { ["status"] = "completed", ["output"] = "Технические данные" } }), ["time"] = new JsonObject { ["created"] = 1795500050000L } },
            new JsonObject { ["id"] = "msg_synthetic", ["type"] = "synthetic", ["text"] = "Автоматическое событие — не сообщение человека.", ["time"] = new JsonObject { ["created"] = 1795500100000L } });
        var start = cursor is null ? 0 : int.Parse(cursor); var data = new JsonArray(all.Skip(start).Take(limit).Select(item => item!.DeepClone()).ToArray());
        return Task.FromResult<JsonObject?>(new JsonObject { ["data"] = data, ["cursor"] = new JsonObject { ["next"] = start + limit < all.Count ? (start + limit).ToString() : null } });
    }
}
