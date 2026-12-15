using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "inbox-integration", Guid.NewGuid().ToString("N")));
var location = Directory.CreateDirectory(Path.Combine(root, "independent-location")).FullName;
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Error); builder.WebHost.UseUrls("http://127.0.0.1:0");
var database = Path.Combine(root, "test.db");
builder.Services.AddSessionManagement(database).AddInboxModule(database);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database);
builder.Services.Configure<OpenCodeServerOptions>(_ => { });
builder.Services.AddHttpClient<IOpenCodeSessionClient, OpenCodeSessionClient>().ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<ISessionTransport>().CreateProtocolHandler());
builder.Services.AddScoped<OpenCodeInboxCoordinator>(); builder.Services.AddSingleton<OpenCodeInboxState>();
builder.Services.AddHostedService<OpenCodeInboxWorker>();
builder.Services.AddScoped<IInboxFeedSource, TodoGraphInboxFeedSource>();
builder.Services.AddScoped<IInboxRequestResponder, TodoGraphInboxFeedSource>();
await using var app = builder.Build(); app.MapInboxModule(); app.MapInboxEndpoints();
app.MapGet("/api/projects", () => Array.Empty<object>());
app.UseStaticFiles(new StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot")) });
app.MapFallback(() => Results.File(Path.GetFullPath("src/TodoGraph.Api/wwwroot/index.html"), "text/html"));
await app.Services.InitializeInboxModuleAsync(token); await app.Services.InitializeSessionManagementAsync(token);
await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync(token);
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Timeout.InfiniteTimeSpan };
if (args.FirstOrDefault() == "--mcp-discovery")
{
    if (args.Length != 2) throw new ArgumentException("Pass only the known source session ID; its Location/model are read from native state.");
    await PlaywrightDiscoveryCheck.RunAsync(root, app.Services, args[1], token);
    await app.StopAsync(CancellationToken.None);
    return;
}
using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
string? sessionId = null; Task<HttpResponseMessage>? asking = null;
try
{
    // Intentionally create outside TodoGraph's registry/task links: ANY native session must be discoverable.
    using var created = await native.Client.PostAsJsonAsync("api/session", new { title = "Inbox isolated permission rejection (no model)",
        location = new { directory = location }, permissions = new[] {
            new { action = "*", resource = "*", effect = "deny" },
            new { action = "read", resource = "*", effect = "allow" },
            new { action = "external_directory", resource = "*", effect = "ask" } } }, token);
    created.EnsureSuccessStatusCode();
    var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>(token);
    sessionId = createdBody.GetProperty("data").GetProperty("id").GetString()!;
    var title = "Проверка Inbox: длинное русское уведомление без задачи и процесса, отправленное отдельной сессией";
    using var notificationResponse = await http.PostAsJsonAsync("/api/inbox/notifications", new PublishInboxNotification("integration-test", "native-check", title,
        "Сессия запрашивает только тестовый путь. Это уведомление не является разрешением.\n<script>Текст, не исполняемый HTML.</script>", sessionId), token);
    notificationResponse.EnsureSuccessStatusCode();
    var notification = (await notificationResponse.Content.ReadFromJsonAsync<InboxNotification>(token))!;
    var request = new RequestInboxAccess(sessionId, "external_directory", [Path.Combine(root, "fixture-external", "*")], "Read harmless fixture instructions; do not grant automatically");
    asking = http.PostAsJsonAsync("/api/inbox/access-requests", request, token);
    InboxFeedItem? pending = null;
    for (var attempt = 0; attempt < 60 && pending is null; attempt++)
    {
        var feed = await http.GetFromJsonAsync<Feed>("/api/inbox/entries", token);
        pending = feed!.Items.SingleOrDefault(item => item.Kind == "Permission" && item.SessionId == sessionId);
        if (pending is null) await Task.Delay(200, token);
    }
    Check(pending is not null && pending.ProjectTaskId is null && pending.ProjectId is null,
        "real native permission request from an unregistered session/subdirectory reaches module Inbox without invented task attribution");
    Check(pending!.Permission!.Value.GetProperty("permission").GetString() == request.Action &&
        pending.Permission.Value.GetProperty("patterns")[0].GetString() == request.Resources[0], "actual action/resource scope survives API, native service and Inbox feed");
    if (args.Length > 0)
    {
        using var browser = Process.Start(new ProcessStartInfo("node") { UseShellExecute = false,
            ArgumentList = { "tests/InboxIntegrationSmoke/browser.cjs", args[0], http.BaseAddress!.ToString(), root, notification.Id.ToString(), title, sessionId } })!;
        await browser.WaitForExitAsync(token);
        Check(browser.ExitCode == 0, "visible Chrome: notification read/persistence, safe text, responsive typography and exact test-session rejection");
    }
    else
    {
        using var reject = await http.PostAsJsonAsync("/api/inbox/entries/" + Uri.EscapeDataString(pending.Id) + "/permission", new { reply = "reject" }, token);
        reject.EnsureSuccessStatusCode();
    }
    using var accessResponse = await asking;
    accessResponse.EnsureSuccessStatusCode();
    var outcome = await accessResponse.Content.ReadFromJsonAsync<InboxAccessResult>(token);
    Check(accessResponse.StatusCode == System.Net.HttpStatusCode.Accepted && outcome!.Effect == "ask", "original API caller receives 202/pending, not a fabricated grant");
    var finalFeed = await http.GetFromJsonAsync<Feed>("/api/inbox/entries", token);
    Check(!finalFeed!.Items.Any(item => item.Kind == "Permission" && item.SessionId == sessionId), "resolved test request leaves Inbox");
    using var hardDenied = await http.PostAsJsonAsync("/api/inbox/access-requests", request with { Action = "edit" }, token);
    hardDenied.EnsureSuccessStatusCode();
    Check((await hardDenied.Content.ReadFromJsonAsync<InboxAccessResult>(token))!.Effect == "deny", "native hard deny is not bypassed by the request API");
    using var unknown = await http.PostAsJsonAsync("/api/inbox/access-requests", request with { SessionId = "ses_missing_inbox_fixture" }, token);
    Check(unknown.StatusCode == System.Net.HttpStatusCode.NotFound, "unknown native session is rejected");
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", browser = args.Length > 0,
        scope = "Real native permission create/list/reject, isolated HTTP/SQLite/UI; own session only; zero model prompts and zero grants" }), token);
    Console.WriteLine("Evidence: " + root);
}
finally
{
    deadline.Cancel();
    // Only the known test session is removed. User sessions/permissions are never answered or changed.
    if (sessionId is not null) await NativeFixtureCleanup.RunAsync(native.Client, sessionId);
    if (asking is not null) { try { using var ignored = await asking; } catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { } }
    await app.StopAsync(CancellationToken.None);
}

static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
sealed record Feed(InboxFeedItem[] Items, string[] SourceErrors);
