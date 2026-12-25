using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Projects;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--admission"]) { await AdmissionChecks.Run(); return; }
if (args is ["--inspect-own", var inspectDirectory]) { await NativeInspection.Run(inspectDirectory); return; }
if (args is ["--cleanup-own", var cleanupDirectory]) { await NativeInspection.Run(cleanupDirectory, true); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "user-session-create", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); var package = Path.Combine(packages, "session-manager"); Directory.CreateDirectory(package);
foreach (var file in Directory.EnumerateFiles("artifacts/session-manager-package/session-manager", "*", SearchOption.AllDirectories))
{
    var destination = Path.Combine(package, Path.GetRelativePath("artifacts/session-manager-package/session-manager", file)); Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
}
var host = new HostFixture(output); var native = new NativeFixture(); var inbox = new InboxFixture(); var live = args.Contains("--live");
var liveBackend = new LostNativeResponseBackend();
WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddSessionManagement(Path.Combine(output, "test.db"));
    builder.Services.AddGitWorkspaces();
    builder.Services.AddSingleton<IProjectRepository>(host); builder.Services.AddSingleton<IPluginProjectAvailability>(host); builder.Services.AddSingleton<IPluginProjectContext>(host);
    builder.Services.AddSingleton<IPluginProjectSettings>(host); builder.Services.AddSingleton<IGitWorkspaceRegistry>(host); builder.Services.AddSingleton<IGitWorktreeSummaryReader>(host);
    builder.Services.AddScoped<IUserChatContext, UserChatContext>(); builder.Services.AddSingleton<IInboxChoiceRequests>(inbox);
    if (!live) { builder.Services.AddSingleton<ISessionBackend>(native); builder.Services.AddSingleton<IChatModelCatalog>(native); }
    else builder.Services.AddSingleton<ISessionBackend>(liveBackend);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build(); plugins.Map(app);
    app.MapGet("/api/projects", () => Array.Empty<object>());
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>() });
    app.MapGet("/fixture/counts", () => new { native.NewSessions, native.Creates });
    app.MapPost("/fixture/next-create-loss", () => { native.LoseNextResponse = true; return Results.Ok(); });
    if (args.Contains("--browser"))
    {
        var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
        app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.Combine(ui, "index.html"), "text/html"));
    }
    return app;
}
string Route(string path) => $"/api/plugins/session-manager/projects/{host.Project.Id}/{path}";
CreateUserChatRequest Request(string title = "Новая пользовательская сессия") => new(Guid.NewGuid(), host.Project.Id, title, output, "fixture/chat", "high");
var app = Build(); await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
async Task<UserChatCreation> Create(CreateUserChatRequest request)
{
    using var response = await http.PostAsJsonAsync(Route("creations"), request, token); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<UserChatCreation>(token))!;
}
try
{
    var service = app.Services.GetRequiredService<IUserChatSessions>();
    var modelList = await service.ModelsAsync("session-manager", host.Project.Id, output, token);
    if (live)
    {
        var selected = modelList.FirstOrDefault() ?? throw new Exception("No actual native chat model available");
        var request = Request("SessionManager owned empty user-create native check") with { Model = selected.Id, Variant = null };
        var created = await Create(request);
        Check(created.State == "Waiting" && created.DecisionId is not null && liveBackend.Results.Count == 1, "Live lost-response fixture did not retain its original request");
        created = await service.DecideAsync("session-manager", host.Project.Id, request.RequestId, created.DecisionId!.Value, "retry", token);
        if (created.State != "Completed")
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(output, "test.db"), Mode = SqliteOpenMode.ReadOnly }.ToString());
            await db.OpenAsync(token); using var command = db.CreateCommand(); command.CommandText = "SELECT NativeId FROM user_chat_creations WHERE RequestId=$request";
            command.Parameters.AddWithValue("$request", request.RequestId.ToString().ToUpperInvariant());
            var pinned = (string)(await command.ExecuteScalarAsync(token) ?? throw new Exception("No pinned test ID"));
            var actual = await app.Services.GetRequiredService<ISessionBackend>().ReadAsync(pinned, token);
            await File.WriteAllTextAsync(Path.Combine(output, "native-diagnostic.json"), JsonSerializer.Serialize(new { request, pinned, actual }), token);
            Console.WriteLine("Owned native diagnostic: " + JsonSerializer.Serialize(actual));
        }
        Check(created.State == "Completed" && created.Chat is not null, "Actual native user-create did not complete: " + JsonSerializer.Serialize(created));
        Check(liveBackend.Results.Count == 2 && liveBackend.Results[0] == liveBackend.Results[1], "Actual native retry did not return the same session unchanged");
        var repeated = await Create(request); Check(repeated.Chat == created.Chat, "Actual native repeated request changed ChatId");
        var messages = await app.Services.GetRequiredService<IChatSessions>().ReadMessagesAsync(created.Chat!.ChatId, 10, null, token);
        Check(messages?.Messages.Count == 0, "Creation ran a model or produced messages");
        using var connection = await app.Services.GetRequiredService<ISessionTransport>().ConnectChatAsync(created.Chat.ChatId, token);
        using var deleted = await connection.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(connection.NativeSessionId), token); deleted.EnsureSuccessStatusCode();
        await File.WriteAllTextAsync(Path.Combine(output, "live-result.json"), JsonSerializer.Serialize(new { passed = true, stableChatId = true, prompts = 0, created.Model }), token);
        Console.WriteLine("PASS actual OpenCode user-create with explicit model/native project defaults and mandatory provenance; same request returns same ChatId; empty transcript, no model prompt. " + output); return;
    }
    var request1 = Request(); var created1 = await Create(request1);
    Check(created1.State == "Completed" && created1.Chat is not null && native.NewSessions == 1, "Create did not register one chat");
    Check(!native.LastPayload!.ContainsKey("permissions") && native.LastPayload["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Creation expanded/replaced permissions or lost provenance");
    var concurrent = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Create(request1)));
    Check(concurrent.All(item => item.Chat == created1.Chat) && native.NewSessions == 1, "Duplicate request created another session");
    Check((await http.PostAsJsonAsync(Route("creations"), request1 with { Title = "changed" }, token)).StatusCode == HttpStatusCode.Conflict && native.NewSessions == 1, "Same ID accepted different payload");
    var before = native.NewSessions;
    var foreign = await Create(Request() with { Directory = Path.GetDirectoryName(output)! });
    Check(foreign.State == "Waiting" && foreign.DecisionId is not null && native.NewSessions == before, "Foreign directory reached native create or lacks addressed decision");
    await service.DecideAsync("session-manager", host.Project.Id, foreign.RequestId, foreign.DecisionId!.Value, "cancel", token);
    native.AfterModelRead = () => host.Enabled = false;
    var changed = await Create(Request()); Check(changed.State == "Waiting" && native.NewSessions == before, "Changing admission was not rechecked"); host.Enabled = true;
    var deferred = await service.DecideAsync("session-manager", host.Project.Id, changed.RequestId, changed.DecisionId!.Value, "defer", token); Check(deferred.State == "Deferred", "Defer not terminal");
    native.AfterModelRead = () => host.Missing = true;
    var missing = await Create(Request()); Check(missing.State == "Waiting" && missing.DecisionId is not null && native.NewSessions == before, "Missing project after model read became an unaddressed Pending loop"); host.Missing = false;
    await service.DecideAsync("session-manager", host.Project.Id, missing.RequestId, missing.DecisionId!.Value, "cancel", token);
    native.LoseNextResponse = true; var unknownRequest = Request("Ответ потерян после создания"); var unknown = await Create(unknownRequest);
    Check(unknown.State == "Waiting" && unknown.DecisionId is not null && native.NewSessions == before + 1, "Uncertain outcome not preserved as addressed waiting");
    var recovered = await service.DecideAsync("session-manager", host.Project.Id, unknown.RequestId, unknown.DecisionId!.Value, "retry", token);
    Check(recovered.State == "Completed" && native.NewSessions == before + 1, "Retry of unknown create duplicated native session");
    native.CorruptNextResponse = true; var corrupt = await Create(Request("Чужие метки native-ответа"));
    Check(corrupt.State == "Waiting" && corrupt.Chat is null, "Foreign native response was adopted");
    var staleDecision = await http.PostAsJsonAsync(Route($"creations/{corrupt.RequestId}/decision"), new { decisionId = corrupt.DecisionId!.Value + 10000, option = "retry" }, token);
    Check(staleDecision.StatusCode == HttpStatusCode.Conflict && (await service.ReadAsync("session-manager", host.Project.Id, corrupt.RequestId, token))?.State == "Waiting", "Stale decision altered operation");
    await service.DecideAsync("session-manager", host.Project.Id, corrupt.RequestId, corrupt.DecisionId.Value, "cancel", token);
    inbox.Available = false; native.LoseNextResponse = true; var undelivered = await Create(Request());
    Check(undelivered.State == "Waiting" && undelivered.DecisionUndelivered && undelivered.DecisionId is null, "Unsent request represented as delivered waiting");
    inbox.Available = true; var delivered = await service.CheckAsync("session-manager", host.Project.Id, undelivered.RequestId, token);
    Check(delivered.DecisionId is not null && !delivered.DecisionUndelivered, "Undelivered request cannot recover");
    await service.DecideAsync("session-manager", host.Project.Id, delivered.RequestId, delivered.DecisionId!.Value, "cancel", token);
    host.Enabled = false; before = native.NewSessions;
    var disabledRequest = Request(); Check((await http.PostAsJsonAsync(Route("creations"), disabledRequest, token)).StatusCode == HttpStatusCode.Forbidden && native.NewSessions == before, "Disabled project reached create handler"); host.Enabled = true;
    var chats = app.Services.GetRequiredService<IChatSessions>();
    var seeded = await chats.CreateAsync(new("Служебная сессия — только просмотр", output, null), token);
    var completedId = created1.Chat!.ChatId;
    native.LoseNextResponse = true; var resolveRequest = Request("Восстановление потерянного resolve после restart"); var resolveWaiting = await Create(resolveRequest);
    inbox.LoseNextResolveResponse = true;
    var resolveLost = await service.DecideAsync("session-manager", host.Project.Id, resolveWaiting.RequestId, resolveWaiting.DecisionId!.Value, "retry", token);
    Check(resolveLost.State == "Waiting" && resolveLost.DecisionUndelivered, "Lost resolve did not retain recoverable waiting");
    var pendingRequest = Request("Незавершённый native-create при остановке host"); native.BlockNextResponse = true;
    var interruptedCreate = service.CreateAsync("session-manager", pendingRequest, token);
    await native.ResponseBlocked.Task.WaitAsync(token);
    var nativeBeforeRestart = native.NewSessions;
    await app.StopAsync(token);
    try { await interruptedCreate; throw new Exception("Stopped host did not interrupt pending native response"); }
    catch (OperationCanceledException) { }
    await app.DisposeAsync(); app = Build(); await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
    service = app.Services.GetRequiredService<IUserChatSessions>();
    Check((await service.ReadAsync("session-manager", host.Project.Id, request1.RequestId, token))?.Chat?.ChatId == completedId, "Restart lost durable user creation");
    var repeatedAfterRestart = await service.CreateAsync("session-manager", request1, token); Check(repeatedAfterRestart.Chat?.ChatId == completedId, "Restart repeated create instead of resolving durable request");
    inbox.Available = true;
    var resolvedAfterRestart = await service.CheckAsync("session-manager", host.Project.Id, resolveRequest.RequestId, token);
    Check(resolvedAfterRestart.State == "Completed" && native.NewSessions == nativeBeforeRestart, "Applied AInbox receipt lost after restart or duplicate native session created");
    var pendingAfterRestart = await service.CheckAsync("session-manager", host.Project.Id, pendingRequest.RequestId, token);
    Check(pendingAfterRestart.State == "Completed" && native.NewSessions == nativeBeforeRestart, "Pending native-create failed to resume under pinned ID after restart");
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), projectId = host.Project.Id, directory = output, seeded = seeded.ChatId }), token);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/UserSessionCreationSmoke/browser.mjs", app.Urls.Single(), host.Project.Id.ToString(), output, seeded.ChatId.ToString() }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "User-create Chrome failed. " + output);
    }
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, noPrompts = true, nativeIdempotency = true, restart = true, contextRecheck = true, ainboxWaitingAndRecovery = true }), token);
    Console.WriteLine("PASS HTTP/SQLite user-create: native defaults, provenance, idempotency/concurrent/restart, admission/recheck, AInbox addressed waiting/retry/defer/cancel/undelivered. " + output);
}
finally { await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
