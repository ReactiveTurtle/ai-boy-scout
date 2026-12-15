using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Inbox;
using SessionManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--capture-installed" or "--check-installed", var evidence]) { await InstalledSelection.RunAsync(args[0], evidence); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-provider-selection", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
var a = Project.Create("Выбор запуска — изолированный проект", Directory.CreateDirectory(Path.Combine(output, "first")).FullName);
var b = Project.Create("Другой проект", Directory.CreateDirectory(Path.Combine(output, "second")).FullName);
var task = a.CreateTask("Native admission fixture", []); task.SetWorktree(Directory.CreateDirectory(Path.Combine(a.FullPath, "worktree")).FullName, "fixture/task");
foreach (var directory in Directory.GetDirectories("artifacts/launch-selection-packages-c7a46e"))
{
    var target = Path.Combine(packages, Path.GetFileName(directory)); Directory.CreateDirectory(target);
    foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
    {
        var destination = Path.Combine(target, Path.GetRelativePath(directory, file)); Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
    }
}
foreach (var id in new[] { "selection-proof", "selection-alternate", "selection-foreign", "not-a-provider" })
{
    var directory = Path.Combine(packages, id); Directory.CreateDirectory(directory);
    await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new { id,
        name = id == "selection-proof" ? "Проектный запуск" : id == "selection-alternate" ? "Другой способ запуска" : id,
        version = "1.0.0", apiVersion = 1, assembly = id == "not-a-provider" ? null : id + ".dll", dependencies = new[] { "application-launch" }, contributions = Array.Empty<object>() }), token);
    await File.WriteAllTextAsync(Path.Combine(directory, ".todograph-installation.json"), JsonSerializer.Serialize(new { projectId = id == "selection-foreign" ? b.Id : a.Id, projectName = "Owned fixture" }), token);
}
var inbox = new OwnedInbox(); var checks = new List<string>(); string selected = "selection-alternate";
await using (var app = Build())
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token); db.Projects.AddRange(a, b); await db.SaveChangesAsync(token);
    }
    var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
    runtime.SaveProfile(a, new([new("Native fixture", ".", "while ($true) { Start-Sleep -Milliseconds 100 }", [])]));
    var fingerprint = ProfileFingerprint();
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var initial = await Read(); Check(initial.PluginId is null && initial.Revision == 0 && initial.Providers.Count == 2, "Catalog must contain only actual own registrations");
    await Refused("selection-foreign", 0, HttpStatusCode.Conflict); await Refused("not-a-provider", 0, HttpStatusCode.Conflict);
    await Refused("application-launch", 0, HttpStatusCode.Conflict); await Refused("selection-proof", 0, HttpStatusCode.BadRequest, false);
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_reject_binding BEFORE INSERT ON project_application_launch_bindings BEGIN SELECT RAISE(ABORT, 'owned fixture binding write refused'); END", token);
    await Refused("selection-proof", 0, HttpStatusCode.ServiceUnavailable);
    Check((await Read()).Revision == 0, "Rejected INSERT changed binding");
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_reject_binding", token);
    using (var forbidden = new HttpRequestMessage(HttpMethod.Put, Url()) { Content = JsonContent.Create(new SaveApplicationLaunchSelection("selection-proof", 0, true)) })
    { forbidden.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(forbidden, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin binding write admitted"); }
    using (var response = await http.PutAsJsonAsync($"/api/projects/{Guid.NewGuid()}/application-launch-provider", new SaveApplicationLaunchSelection("selection-proof", 0, true), token)) Check(response.StatusCode == HttpStatusCode.NotFound, "Missing project accepted");
    runtime.Start(a, task, task.WorktreePath);
    Check(runtime.Get(a, task, task.WorktreePath).CanStop, "Owned native fixture not running");
    await Refused("selection-proof", 0, HttpStatusCode.Conflict);
    Check((await Read()).ChangeDisabledReason is not null, "Native admission invisible in selector");
    runtime.Stop(a, task, task.WorktreePath);
    while (runtime.Get(a, task, task.WorktreePath).CanStop) await Task.Delay(25, token);
    // Deterministic durable Unknown from a prior host; no process is represented by this row.
    var attempt = new ApplicationLaunchAttemptRecord { Id = Guid.NewGuid(), ProjectId = a.Id, TaskId = task.Id, RuntimeId = Guid.NewGuid(),
        PluginId = "selection-proof", BindingRevision = 1, ProfileVersion = "fixture", WorktreePath = task.WorktreePath!, IntentJson = "{}", State = "Unknown", Revision = 1,
        CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
    await using (var scope = app.Services.CreateAsyncScope()) { var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.ApplicationLaunchAttempts.Add(attempt); await db.SaveChangesAsync(token); }
    Check((await Read()).ChangeDisabledReason is not null, "Abandoned admission invisible before task status restore"); await Refused("selection-proof", 0, HttpStatusCode.Conflict);
    await using (var scope = app.Services.CreateAsyncScope()) { var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.ApplicationLaunchAttempts.Where(row => row.Id == attempt.Id).ExecuteDeleteAsync(token); }
    // Delete only the owned synthetic row, never an operation in the consumer API.
    await Disabled("selection-proof", false); await Refused("selection-proof", 0, HttpStatusCode.Conflict);
    await Disabled("selection-proof", true);
    await Disabled("application-launch", false); await Refused("selection-proof", 0, HttpStatusCode.Conflict);
    Check((await Read()).Providers.All(item => !item.Enabled), "Disabled dependency advertised an enabled provider");
    await Disabled("application-launch", true);
    var saved = await Save("selection-proof", 0); Check(saved.Revision == 1 && saved.PluginId == "selection-proof", "Wrong binding receipt");
    await Refused("selection-alternate", 0, HttpStatusCode.Conflict);
    await Save("selection-alternate", 1);
    Check(ProfileFingerprint() == fingerprint && !Directory.GetFiles(output, "provider-called.marker", SearchOption.AllDirectories).Any(), "Selection changed profiles or invoked callback");
    Check((await Read()).Revision == 2, "CAS changed on rejected write");
    checks.Add("actual published-DLL catalog excludes foreign/engine/UI-only; explicit confirmation/origin/project/CAS; native and durable Unknown admission; no callbacks/profile changes");
    if (args.Contains("--browser"))
    {
        var browser = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/LaunchProviderSelectionSmoke/browser.mjs", app.Urls.Single(), a.Id.ToString(), output }) browser.ArgumentList.Add(arg);
        using var process = Process.Start(browser)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome selector proof failed");
        checks.Add("visible Chrome actual GET/PUT without appeals; lost receipt/reload/CAS/disabled, delayed local loading, wide/narrow");
    }
    Check(!Directory.GetFiles(output, "provider-called.marker", SearchOption.AllDirectories).Any(), "UI invoked provider callback");
    Check(ProfileFingerprint() == fingerprint, "UI modified saved launch scripts/profile");
    selected = app.Services.GetRequiredService<ApplicationLaunchBindings>().Read(a.Id).PluginId!;
    await app.StopAsync(token);

    async Task<ApplicationLaunchSelection> Read() => (await http.GetFromJsonAsync<ApplicationLaunchSelection>(Url(), token))!;
    async Task<ApplicationLaunchSelection> Save(string id, long revision) { using var response = await http.PutAsJsonAsync(Url(), new SaveApplicationLaunchSelection(id, revision, true), token); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<ApplicationLaunchSelection>(token))!; }
    async Task Refused(string id, long revision, HttpStatusCode expected, bool confirmed = true) { using var response = await http.PutAsJsonAsync(Url(), new SaveApplicationLaunchSelection(id, revision, confirmed), token); Check(response.StatusCode == expected, $"{id}: HTTP{response.StatusCode}, expected{expected}; {await response.Content.ReadAsStringAsync(token)}"); }
    async Task Disabled(string id, bool enabled) { using var response = await http.PostAsJsonAsync($"/api/plugins/projects/{a.Id}/{id}/enabled", new { enabled }, token); response.EnsureSuccessStatusCode(); }
}
// Reconstruction with selected package absent: binding must survive, never advertised as an enabled provider.
Directory.Move(Path.Combine(packages, selected), Path.Combine(output, "offline-selected"));
await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var state = (await http.GetFromJsonAsync<ApplicationLaunchSelection>(Url(), token))!;
    Check(state.PluginId == selected && state.Providers.All(provider => provider.PluginId != selected), "Missing selected package lost binding or fabricated registration");
    using var response = await http.PutAsJsonAsync(Url(), new SaveApplicationLaunchSelection(selected, state.Revision, true), token); Check(response.StatusCode == HttpStatusCode.Conflict, "Missing provider accepted");
    await app.StopAsync(token);
}
checks.Add("reconstructed host preserves missing selected ID and rejects saving it; no automatic unbind/legacy/install/enable");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, serviceManagementStarted = false, productionPackagesInstalled = false, realAInboxUsed = false }), token);
Console.WriteLine("PASS launch provider selection: " + output);

string Url() => $"/api/projects/{a.Id}/application-launch-provider";
string ProfileFingerprint() => string.Join("\n", Directory.GetFiles(Path.Combine(a.FullPath, ".todograph"), "*", SearchOption.AllDirectories).Order().Select(path => Path.GetRelativePath(a.FullPath, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
WebApplication Build()
{
    var db = Path.Combine(output, "fixture.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.Services.AddSessionManagement(db).AddGitWorkspaces().AddGitWorkspaceRegistry(db).AddInboxModule(db).AddTodoGraphModule(builder.Configuration, db);
    builder.Services.RemoveAll<IInboxTextRequests>(); builder.Services.AddSingleton<IInboxTextRequests>(inbox);
    builder.Services.RemoveAll<IInboxTextRequestReplies>(); builder.Services.AddSingleton<IInboxTextRequestReplies>(inbox); builder.Services.RemoveAll<IHostedService>();
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical)); var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
    builder.Services.RemoveAll<IHostedService>();
    var app = builder.Build(); app.MapProjectEndpoints(); app.MapApplicationEndpoints(); app.MapStageAutomationEndpoints(); catalog.Map(app);
    app.MapGet("/api/processes", () => Array.Empty<object>());
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    app.MapGet("/api/opencode/status", () => new { state = "Connected" }); app.MapGet("/api/opencode/models", () => Array.Empty<object>());
    app.MapPost("/fixture/inbox/{action}", (string action) => { inbox.Control(action); return Results.Ok(new { count = inbox.Count }); });
    app.MapGet("/fixture/inbox", () => new { count = inbox.Count });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class OwnedInbox : IInboxTextRequests, IInboxTextRequestReplies
{
    private readonly Dictionary<string, (PublishTextRequest Draft, InboxTextRequest Receipt)> records = [];
    private bool fail;
    public int Count { get { lock (records) return records.Count; } }
    public void Control(string action) { lock (records) { fail = action == "fail"; if (action == "reply") foreach (var key in records.Keys.ToArray()) { var row = records[key]; if (row.Receipt.Status == "pending") records[key] = (row.Draft, row.Receipt with { Status = "answered", Reply = new("Не включать автоматически. Проверить подключение отдельно.", "owned fixture") }); } } }
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest draft, CancellationToken token)
    {
        lock (records)
        {
            if (fail) throw new IOException("Owned AInbox connection failure");
            if (records.TryGetValue(draft.ExternalId, out var row)) { if (row.Draft != draft) throw new IOException("Immutable addressed payload changed"); return Task.FromResult(row.Receipt); }
            var receipt = new InboxTextRequest(records.Count + 1, draft.ExternalId, "pending", null); records.Add(draft.ExternalId, (draft, receipt)); return Task.FromResult(receipt);
        }
    }
    public Task<InboxTextRequestDetails> GetAsync(long id, CancellationToken token)
    { lock (records) { if (fail) throw new IOException("Owned addressed read unavailable"); var row = records.Values.Single(row => row.Receipt.Id == id); return Task.FromResult(new InboxTextRequestDetails(id, row.Draft.ExternalId, row.Draft.Title, row.Draft.Message, row.Receipt.Status, row.Receipt.Reply)); } }
    public async Task<InboxTextRequestDetails> ReplyAsync(long id, string text, CancellationToken token)
    {
        lock (records)
        {
            if (fail) throw new IOException("Owned reply unavailable"); var row = records.Single(row => row.Value.Receipt.Id == id);
            if (row.Value.Receipt.Reply is { } prior && (prior.Text != text || prior.Channel != "consumerApi")) throw new InvalidOperationException("Owned conflicting reply");
            records[row.Key] = (row.Value.Draft, row.Value.Receipt with { Status = "answered", Reply = new(text, "consumerApi") });
        }
        return await GetAsync(id, token);
    }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) { lock (records) { if (fail) throw new IOException("Owned list unavailable"); return Task.FromResult<IReadOnlyList<InboxTextRequest>>(records.Values.Where(row => row.Receipt.Status == status).Select(row => row.Receipt).ToArray()); } }
    public Task CancelAsync(long id, CancellationToken token) { lock (records) { var row = records.Single(row => row.Value.Receipt.Id == id); records[row.Key] = (row.Value.Draft, row.Value.Receipt with { Status = "cancelled" }); } return Task.CompletedTask; }
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { lock (records) { if (fail) throw new IOException("Owned resolve unavailable"); var row = records.Single(row => row.Value.Receipt.Id == id); records[row.Key] = (row.Value.Draft, row.Value.Receipt with { Status = outcome }); } return Task.CompletedTask; }
}
