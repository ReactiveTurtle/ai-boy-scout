using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--native", var sourceSession]) { await NativeFlow.Run(sourceSession); return; }
if (args is ["--pending", var pendingPackage]) { await PendingFactsChecks.Run(pendingPackage); return; }
if (args is ["--workturn", var workturnPackage]) { await WorkTurnFactsChecks.Run(workturnPackage); return; }
if (args is ["--contract-inspection", var inspectionPackage]) { await ContractInspectionChecks.Run(inspectionPackage); return; }
if (args is ["--contract-inspection-old-consumer", var oldInspectionPackage]) { await ContractInspectionChecks.Run(oldInspectionPackage, legacyConsumer: true); return; }
if (args is ["--compatibility-227"]) { await Compatibility227Checks.Run(); return; }
if (args is ["--compatibility-267"]) { await Compatibility267Checks.Run(); return; }
if (args is ["--continuation-227", var continuation227Package]) { await ConditionalContinuationChecks.Run(continuation227Package, observed227: true); return; }
if (args is ["--continuation-267", var continuation267Package]) { await ConditionalContinuationChecks.Run(continuation267Package, observed267: true); return; }
if (args is ["--continuation", var continuationPackage]) { await ConditionalContinuationChecks.Run(continuationPackage); return; }
if (args is ["--queued-input", var queuedInputPackage]) { await QueuedInputChecks.Run(queuedInputPackage); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts/external-chat", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var directory = Path.Combine(output, "repository"); Directory.CreateDirectory(directory);
var worktree = Path.Combine(output, "repository-feature"); Directory.CreateDirectory(worktree); var uiDirectory = directory;
var host = new ContextFixture(directory, worktree); var native = new ExternalFixture(directory); var inbox = new InboxFixture(); var dialog = new DialogFixture();
native.Seed("ses_existing"); native.Seed("ses_foreign", Path.GetDirectoryName(directory)); native.Seed("ses_managed", managed: true); native.Seed("ses_ui");
native.Seed("ses_main"); native.Seed("ses_tree", worktree);
native.Messages["ses_ui"].Add(JsonNode.Parse("""
    {"id":"msg_appearance_tools","type":"assistant","time":{"created":3},"content":[
      {"type":"tool","name":"read","state":{"status":"completed","input":{"filePath":"src/длинное-название-каталога/сохранённое-сообщение.md"}}},
      {"type":"tool","tool":"legacy-tool","state":{"status":"pending"}},
      {"type":"tool","name":"execute","state":{"status":"completed","metadata":{"error":true},"content":[{"type":"text","text":"Контролируемая ошибка инструмента: доступ к файлу не подтверждён."}]}},
      {"type":"tool","name":"future-tool","state":{"status":"future-state"}}
    ]}
    """));
native.Messages["ses_ui"].Add(JsonNode.Parse("""
    {"id":"msg_appearance_markdown","type":"assistant","time":{"created":4},"content":[{"type":"text","text":"## Проверка оформления\n\nПолный **текст** остаётся доступным, без цветной карточки.\n\n- Markdown и списки сохранены.\n- Входное сообщение не приписывается человеку.\n\n```js\nconst message = '<script>not executable</script>';\n```\n\n| Поле | Результат |\n| --- | --- |\n| История | Сохранена |"}]}
    """));
var packages = Path.GetFullPath(args.FirstOrDefault(value => !value.StartsWith("--")) ?? "artifacts/external-chat-package");
var dbPath = Path.Combine(output, "sessions.db");
WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "plugin-data");
    builder.Services.AddSessionManagement(dbPath); builder.Services.AddSingleton<IExternalSessionBackend>(native);
    builder.Services.AddSingleton<IUserChatContext>(host); builder.Services.AddSingleton<IPluginProjectContext>(host); builder.Services.AddSingleton<IPluginProjectSettings>(host);
    builder.Services.AddSingleton<IInboxChoiceRequests>(inbox); builder.Services.AddSingleton<IInboxNativePermissions>(inbox); builder.Services.AddSingleton<IDevelopmentDialog>(dialog);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build(); plugins.Map(app);
    app.MapGet("/", () => Results.Content("""
        <!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка подключения существующего чата</title>
        <style>@font-face{font-family:'Material Symbols Rounded';src:url('/fixture-font.woff2') format('woff2')}html{font-size:100%}body{margin:0;background:#f3f8f5;font-family:Arial,sans-serif;color:#173b2b}main{box-sizing:border-box;height:100dvh;padding:1rem;display:flex;flex-direction:column;gap:.7rem}h1{font-size:1.5rem;margin:0}tg-development-chat{flex:1;min-height:0}</style>
        <main><h1>TodoGraph · Чат worktree</h1><tg-development-chat></tg-development-chat></main>
        <script type="module">
          import '/api/plugins/development-chat/assets/ui/main.js';
          const fixture=await(await fetch('/fixture')).json();document.querySelector('tg-development-chat').context={projectId:fixture.projectId,directory:fixture.directory};
        </script></html>
        """, "text/html"));
    app.MapGet("/fixture", () => new { projectId = host.ProjectId, directory = uiDirectory, nativeDirectory = directory, output, native.Sends, coordinatorSends = dialog.Sends });
    app.MapGet("/fixture-font.woff2", () => Results.File(Path.GetFullPath("src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2"), "font/woff2"));
    app.MapPost("/fixture/fail-next", () => { native.DoNotAdmitNext = true; return Results.Ok(); });
    app.MapPost("/fixture/inbox/{available:bool}", (bool available) => { inbox.Available = available; return Results.Ok(); });
    app.MapPost("/fixture/permission", () => { inbox.Permission = new(987, "per_fixture", "ses_ui", "read", ["marker.txt"], "Проверить содержимое тестового файла", "pending", null, false); return Results.Ok(); });
    app.MapGet("/fixture/permission", () => inbox.Permission);
    app.MapPost("/fixture/external-message", () =>
    {
        native.Messages["ses_ui"].Add(new JsonObject { ["id"] = "msg_other_client", ["type"] = "user", ["text"] = "Сообщение из другого клиента OpenCode" });
        return Results.Ok();
    });
    return app;
}
string Route(string path) => $"/api/plugins/development-chat/projects/{host.ProjectId}/external/" + path;
var app = Build(); Guid linkId; Guid sentId;
try
{
    await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
    using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    async Task<ExternalChatLink> Attach(string id) => await Post<ExternalChatLink>(http, Route("links"), new { directory, sessionId = id });
    async Task<ExternalChatSend> Send(Guid link, Guid request, string text) => await Post<ExternalChatSend>(http, Route($"links/{link}/sends"), new { requestId = request, text });
    var preview = await Read<ExternalChatPreview>(http, Route("preview") + new QueryString().Add("directory", directory).Add("sessionId", "ses_existing"));
    Check(preview?.SessionId == "ses_existing" && native.Sends == 0, "Preview changed native execution");
    var original = native.Sessions["ses_existing"].ToJsonString();
    string Lookup(string dir, string sid) => Route("existing-link") + new QueryString().Add("directory", dir).Add("sessionId", sid);
    var missingLink = await Read<ExternalChatLinkLookup>(http, Lookup(directory, "ses_existing"));
    Check(missingLink.Contract == "external-chat-existing-link-v1" && missingLink.LinkId is null && native.Sends == 0, "Read-only lookup created a missing link or sent a prompt");
    var link = await Attach("ses_existing"); linkId = link.LinkId;
    var foundLink = await Read<ExternalChatLinkLookup>(http, Lookup(directory, "ses_existing"));
    Check(foundLink.LinkId == linkId && foundLink.SessionId == "ses_existing" && native.Sends == 0, "Exact existing link lookup failed");
    Check((await Read<ExternalChatLinkLookup>(http, Lookup(worktree, "ses_existing"))).LinkId is null, "Lookup substituted a sibling directory");
    Check((await http.GetAsync(Lookup(Path.GetDirectoryName(directory)!, "ses_existing"), token)).StatusCode == HttpStatusCode.Conflict, "Lookup bypassed worktree access");
    Check((await http.GetAsync(Lookup(directory, "../invalid"), token)).StatusCode == HttpStatusCode.BadRequest, "Lookup accepted invalid session identity");
    host.Enabled = false;
    Check((await http.GetAsync(Lookup(directory, "ses_existing"), token)).StatusCode == HttpStatusCode.Forbidden, "Disabled consumer exposed an existing link"); host.Enabled = true;
    Check((await Attach("ses_existing")).LinkId == linkId && native.Sessions["ses_existing"].ToJsonString() == original, "Attach duplicates link or changes native permissions/provenance/model");
    var mainOriginal = native.Sessions["ses_main"].ToJsonString();
    var mainAtTree = await Post<ExternalChatLink>(http, Route("links"), new { directory = worktree, sessionId = "ses_main" });
    Check(mainAtTree.Session.Directory == worktree && mainAtTree.Session.NativeDirectory == directory && native.Sessions["ses_main"].ToJsonString() == mainOriginal, "Main session did not attach to sibling worktree unchanged, or projection conflated the two directories");
    var treeAtMain = await Attach("ses_tree");
    Check(treeAtMain.Session.Directory == directory && treeAtMain.Session.NativeDirectory == worktree, "Worktree session did not attach in main");
    host.UnavailableDirectory = directory;
    Check((await http.GetAsync(Route($"links/{mainAtTree.LinkId}"), token)).StatusCode == HttpStatusCode.Conflict, "Unavailable native root accepted from an available UI worktree");
    host.UnavailableDirectory = null;
    var selectionPath = Route("connection") + new QueryString().Add("directory", directory);
    Check((await Read<JsonObject>(http, selectionPath))["linkId"] is null, "Missing preference was not explicit");
    var selected = await Post<JsonObject>(http, Route("connection"), new { directory, linkId, expectedRevision = "none" });
    Check(selected["linkId"]?.GetValue<Guid>() == linkId, "Selection not saved by plugin");
    var duplicateSelection = await Post<JsonObject>(http, Route("connection"), new { directory, linkId, expectedRevision = "none" });
    Check(JsonNode.DeepEquals(selected, duplicateSelection), "Lost response duplicated selection");
    var preferenceFile = Directory.GetFiles(Path.Combine(output, "plugin-data", "development-chat", "connections", host.ProjectId.ToString("N")), "*.json").Single();
    var preferenceBytes = await File.ReadAllBytesAsync(preferenceFile, token);
    try
    {
        await File.WriteAllTextAsync(preferenceFile, "{broken", token);
        using var corrupted = await http.GetAsync(selectionPath, token);
        var failed = (await corrupted.Content.ReadFromJsonAsync<JsonObject>(token))?["error"]?.GetValue<string>() ?? "";
        Check(corrupted.StatusCode == HttpStatusCode.Conflict && failed.Contains("повреждена") && !failed.Contains("OpenCode или AInbox"), "Corrupted preference became empty setup or misleading native outage");
        Check(await File.ReadAllTextAsync(preferenceFile, token) == "{broken", "Reading corrupted preference overwrote it");
    }
    finally { await File.WriteAllBytesAsync(preferenceFile, preferenceBytes, token); }
    var uiLink = await Attach("ses_ui");
    Check((await http.PostAsJsonAsync(Route("connection"), new { directory, linkId = uiLink.LinkId, expectedRevision = "none" }, token)).StatusCode == HttpStatusCode.Conflict, "Stale tab replaced selection");
    Check((await http.PostAsJsonAsync(Route("connection"), new { directory = Path.GetDirectoryName(directory), linkId, expectedRevision = "none" }, token)).StatusCode == HttpStatusCode.Conflict, "Link selected for wrong directory");
    Check((await http.PostAsJsonAsync(Route("links"), new { directory, sessionId = "ses_foreign" }, token)).StatusCode == HttpStatusCode.Conflict, "Foreign directory attached");
    Check((await http.PostAsJsonAsync(Route("links"), new { directory, sessionId = "ses_managed" }, token)).StatusCode == HttpStatusCode.Conflict, "Managed chat became user composer");
    Check((await http.PostAsJsonAsync(Route("links"), new { directory, sessionId = "ses_missing" }, token)).StatusCode == HttpStatusCode.NotFound, "Missing chat created fallback");
    Check((await http.PostAsJsonAsync(Route("links"), new { directory, sessionId = "../invalid" }, token)).StatusCode == HttpStatusCode.BadRequest, "Malformed ID accepted");
    var page = await http.GetFromJsonAsync<ExternalChatMessages>(Route($"links/{linkId}/messages"), token);
    Check(page?.Messages.Count == 2 && page.Messages[0]?["id"]?.GetValue<string>() == "msg_seed_assistant", "Existing native history not returned newest first");
    sentId = Guid.NewGuid(); var sent = await Send(linkId, sentId, "Продолжить прежний разговор");
    Check(sent.State == "Sent" && native.Sends == 1 && dialog.Sends == 0 && host.PromptChecks == 1, "Did not queue directly under host idle admission");
    var repeated = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(linkId, sentId, sent.Text)));
    Check(repeated.All(row => row.State == "Sent") && native.Sends == 1, "Concurrent repeated RequestId sent twice");
    Check((await http.PostAsJsonAsync(Route($"links/{linkId}/sends"), new { requestId = sentId, text = "different" }, token)).StatusCode == HttpStatusCode.Conflict, "Same RequestId changed text");
    host.Enabled = false;
    Check((await http.GetAsync(Route($"links/{linkId}/messages"), token)).StatusCode == HttpStatusCode.Forbidden, "Disabled plugin read external history");
    Check((await http.GetAsync(selectionPath, token)).StatusCode == HttpStatusCode.Forbidden, "Disabled plugin exposed saved selection"); host.Enabled = true;
    Check((await http.GetAsync($"/api/plugins/development-chat/projects/{Guid.NewGuid()}/external/links/{linkId}", token)).StatusCode == HttpStatusCode.NotFound, "Cross-project binding accessed");
    native.AfterRead = () => host.Enabled = false;
    try { await app.Services.GetRequiredService<IExternalChatSessions>().PreviewAsync("development-chat", host.ProjectId, directory, "ses_existing", token); throw new Exception("Admission not rechecked"); }
    catch (InvalidOperationException) { } finally { host.Enabled = true; }
    native.LoseNextResponse = true; var lostId = Guid.NewGuid(); var lost = await Send(linkId, lostId, "Доставка с потерянной квитанцией");
    Check(lost.State == "Waiting" && lost.DecisionId is not null, "Lost response did not preserve addressed waiting");
    var before = native.Sends;
    var observed = await Post<ExternalChatSend>(http, Route($"links/{linkId}/sends/{lostId}/check"), new { });
    Check(observed?.State == "Sent" && native.Sends == before, "Checking loss resent admitted message");
    Check(inbox.Choices[lost.DecisionId!.Value].Status == "cancelled", "Confirmed delivery left an obsolete pending AInbox decision");
    host.Idle = false; var busyId = Guid.NewGuid(); var waiting = await Send(linkId, busyId, "После завершения процесса");
    Check(waiting.State == "Waiting" && waiting.DecisionId is not null && native.Sends == before, "Busy worktree reached prompt or lacks decision"); host.Idle = true;
    var stale = await http.PostAsJsonAsync(Route($"links/{linkId}/sends/{busyId}/decision"), new { decisionId = waiting.DecisionId + 1, option = "retry" }, token);
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale decision applied");
    var retried = await Post<ExternalChatSend>(http, Route($"links/{linkId}/sends/{busyId}/decision"), new { decisionId = waiting.DecisionId, option = "retry" });
    Check(retried.State == "Sent" && native.Sends == before + 1, "Explicit addressed retry did not recheck/resume");
    native.DoNotAdmitNext = true; inbox.Available = false; var pendingId = Guid.NewGuid(); var pending = await Send(linkId, pendingId, "Сохранить при недоступном AInbox");
    Check(pending.State == "Waiting" && pending.DecisionId is null && pending.DecisionUndelivered, "Undelivered AInbox represented as delivered"); inbox.Available = true;
    pending = await Post<ExternalChatSend>(http, Route($"links/{linkId}/sends/{pendingId}/check"), new { });
    Check(pending.DecisionId is not null && !pending.DecisionUndelivered, "AInbox could not recover same request");
    native.Unavailable = true;
    var cancelled = await Post<ExternalChatSend>(http, Route($"links/{linkId}/sends/{pendingId}/decision"), new { decisionId = pending.DecisionId, option = "cancel" });
    Check(cancelled.State == "Cancelled", "Cannot cancel retries while OpenCode is unavailable"); native.Unavailable = false;
    native.DoNotAdmitNext = true; var deferId = Guid.NewGuid(); var deferred = await Send(linkId, deferId, "Отложить исходную отправку");
    await inbox.ReplyAsync(deferred.DecisionId!.Value, "defer", token);
    deferred = await Post<ExternalChatSend>(http, Route($"links/{linkId}/sends/{deferId}/check"), new { });
    Check(deferred.State == "Deferred", "Reply from external AInbox channel not reflected");
    // Both contexts participate in admission; the UI directory is not a claim
    // that tools in this existing native conversation only execute there.
    var crossCount = native.Sends;
    host.BusyDirectory = directory;
    var crossRequest = Guid.NewGuid(); var crossWaiting = await Send(mainAtTree.LinkId, crossRequest, "Продолжить main-сессию из worktree");
    Check(crossWaiting.State == "Waiting" && crossWaiting.DecisionId is not null && native.Sends == crossCount, "Busy native main was ignored");
    host.BusyDirectory = worktree;
    crossWaiting = await Post<ExternalChatSend>(http, Route($"links/{mainAtTree.LinkId}/sends/{crossRequest}/decision"), new { decisionId = crossWaiting.DecisionId, option = "retry" });
    Check(crossWaiting.State == "Waiting" && crossWaiting.DecisionId is not null && native.Sends == crossCount, "Busy UI worktree was ignored");
    host.BusyDirectory = null; host.PromptDirectories.Clear();
    var crossSent = await Post<ExternalChatSend>(http, Route($"links/{mainAtTree.LinkId}/sends/{crossRequest}/decision"), new { decisionId = crossWaiting.DecisionId, option = "retry" });
    Check(crossSent.State == "Sent" && native.Sends == crossCount + 1 && host.PromptDirectories.SequenceEqual(new[] { worktree, directory }), "Cross-worktree send did not recheck both contexts or resume the same request");
    native.AfterRead = () => host.UnavailableDirectory = directory;
    Check((await http.GetAsync(Route($"links/{mainAtTree.LinkId}"), token)).StatusCode == HttpStatusCode.Conflict, "Native worktree access changed during preview but was accepted");
    host.UnavailableDirectory = null;
    host.AfterIdle = () => native.Sessions["ses_main"]["location"]!["directory"] = worktree;
    var movedRequest = Guid.NewGuid(); var moved = await Send(mainAtTree.LinkId, movedRequest, "Не отправлять после смены native-каталога");
    Check(moved.State == "Waiting" && native.Sends == crossCount + 1 && moved.Error!.Contains("Каталог сессии изменился"), "Directory change during admission reached native send");
    await Post<ExternalChatSend>(http, Route($"links/{mainAtTree.LinkId}/sends/{movedRequest}/decision"), new { decisionId = moved.DecisionId, option = "cancel" });
    native.Sessions["ses_main"]["location"]!["directory"] = Path.GetDirectoryName(directory);
    Check((await http.GetAsync(Route($"links/{mainAtTree.LinkId}/messages"), token)).StatusCode == HttpStatusCode.Conflict, "Moving a native session to a foreign project retained history access");
    native.Sessions["ses_main"]["location"]!["directory"] = directory;
    inbox.Permission = new(988, "per_cross", "ses_main", "read", ["marker.txt"], "Read fixture", "pending", null, false);
    host.BusyDirectory = directory;
    Check((await http.PostAsJsonAsync(Route($"links/{mainAtTree.LinkId}/permissions/988"), new { decision = "once" }, token)).StatusCode == HttpStatusCode.Conflict && inbox.Permission.State == "pending", "Permission ignored a busy native context");
    host.BusyDirectory = null;
    Check((await Post<InboxNativePermission>(http, Route($"links/{mainAtTree.LinkId}/permissions/988"), new { decision = "once" })).Decision == "once", "Addressed permission did not work after both contexts became idle");
    Check(native.Sessions["ses_main"].ToJsonString() == mainOriginal, "Cross-worktree flow moved or changed native permissions/model/provenance");
    inbox.Permission = null;
    using (var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly }.ToString()))
    {
        await sql.OpenAsync(token); using var command = sql.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM chats";
        Check(Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 0, "Attach claimed managed registry ownership");
    }
    var count = native.Sends; await app.StopAsync(token); await app.DisposeAsync(); app = Build();
    await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
    var service = app.Services.GetRequiredService<IExternalChatSessions>();
    Check((await service.ReadAsync("development-chat", host.ProjectId, linkId, token)).Session.SessionId == "ses_existing", "Restart lost link");
    Check((await service.CheckAsync("development-chat", host.ProjectId, linkId, sentId, token))?.State == "Sent" && native.Sends == count, "Restart duplicated delivery");
    var restoredCross = await service.ReadAsync("development-chat", host.ProjectId, mainAtTree.LinkId, token);
    Check(restoredCross.Session.Directory == worktree && restoredCross.Session.NativeDirectory == directory, "Restart conflated native and presentation contexts");
    using (var restarted = new HttpClient { BaseAddress = new(app.Urls.Single()) })
        Check(JsonNode.DeepEquals(await Read<JsonObject>(restarted, selectionPath), selected), "Restart lost plugin selection");
    await File.WriteAllTextAsync(Path.Combine(output, "backend-result.json"), JsonSerializer.Serialize(new { passed = true, actualIsolatedPlugin = true, restart = true, sameProjectWorktrees = true, bothContextsAdmitted = true, native.Sends, coordinatorSends = dialog.Sends, metadataAndPermissionsUnchanged = native.Sessions["ses_existing"].ToJsonString() == original && native.Sessions["ses_main"].ToJsonString() == mainOriginal }), token);
    if (args.Contains("--browser"))
    {
        // A separate project preference starts unconfigured; the real link/native
        // history stay intact. Backend restart evidence above uses the original project.
        uiDirectory = worktree; host = new ContextFixture(directory, worktree);
        await app.StopAsync(token); await app.DisposeAsync(); app = Build();
        await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ExternalChatSessionsSmoke/browser.mjs", app.Urls.Single(), host.ProjectId.ToString(), uiDirectory, output }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome check failed: " + output);
    }
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualIsolatedPlugin = true, restart = true, sameProjectWorktrees = true, bothContextsAdmitted = true, native.Sends, coordinatorSends = dialog.Sends, metadataAndPermissionsUnchanged = native.Sessions["ses_existing"].ToJsonString() == original && native.Sessions["ses_main"].ToJsonString() == mainOriginal }), token);
    Console.WriteLine("PASS external chat: actual isolated HTTP/SQLite/restart, existing history, direct prompt, idempotency, scope/admission, AInbox retry/defer/cancel/undelivered. " + output);
}
finally { await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task<T> Post<T>(HttpClient http, string path, object input)
{
    using var response = await http.PostAsJsonAsync(path, input); var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"{path}: {response.StatusCode} {body}");
    return JsonSerializer.Deserialize<T>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
static async Task<T> Read<T>(HttpClient http, string path)
{
    using var response = await http.GetAsync(path); var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"{path}: {response.StatusCode} {body}");
    return JsonSerializer.Deserialize<T>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
