using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Plugins.Host;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Length is < 1 or > 2 || args.Length == 2 && args[1] is not ("--reload=cold" or "--reload=missing" or "--reload=binding" or "--reload=invalid" or "--reload=queue" or "--reload=session")) throw new ArgumentException("Supply the prepared wishes package and optional --reload=cold|missing|binding|invalid|queue|session probe.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
var source = Directory.GetCurrentDirectory();
var output = Path.GetFullPath("artifacts/wishes-plugin/" + Guid.NewGuid().ToString("N"));
var repository = Path.Combine(output, "repository"); var scripts = Path.Combine(repository, "scripts"); Directory.CreateDirectory(scripts);
foreach (var name in new[] { "workspace-lock.ps1", "wish-lock-lifecycle.ps1", "wishes.ps1", "wish-pool.ps1", "wish-pool-task.ps1", "wish-pool-status.ps1" }) File.Copy(Path.Combine(source, "scripts", name), Path.Combine(scripts, name));
await File.WriteAllTextAsync(Path.Combine(repository, ".gitignore"), "/.agent-work/\n", token);
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Owned wishes fixture"); await Git("config", "user.email", "fixture@example.invalid");
await Git("add", "."); await Git("commit", "-m", "owned fixture only");
var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
const string longTitle = "Сохранить длительную фоновую проверку и показать понятную причину ожидания ответа пользователя без потери исходной рабочей копии";
var fixtureCount = args.Length == 2 ? 1 : 5;
for (var index = 1; index <= fixtureCount; index++)
{
    await Cli("add", "-Title", index == 1 ? longTitle : "Own fixture " + index, "-Description", "No native agent is created");
    await Cli("claim", "-Id", index.ToString(), "-Agent", "pool-1", "-Session", "ses_fixture" + index);
    if (args.Length == 1) await Cli("wait", "-Id", index.ToString(), "-Session", "ses_fixture" + index);
    addresses.Add("ses_fixture" + index, repository + "-wish-" + index.ToString("D6"));
}
var queue = Path.Combine(repository, ".agent-work", "wishes");
string HashQueue() => string.Join("\n", Directory.GetFiles(queue, "*.json").Order().Select(file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));
var before = HashQueue(); var project = Guid.NewGuid(); var native = new NativeSessions(project, addresses);
var packages = Path.Combine(output, "plugins"); var package = Path.Combine(packages, "wishes"); Directory.CreateDirectory(package);
foreach (var file in Directory.GetFiles(Path.GetFullPath(args[0]), "*", SearchOption.AllDirectories))
{ var target = Path.Combine(package, Path.GetRelativePath(Path.GetFullPath(args[0]), file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
await File.WriteAllTextAsync(Path.Combine(package, ".todograph-installation.json"), JsonSerializer.Serialize(new { projectId = project, projectName = "Owned fixture" }), token);
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
builder.Services.AddSingleton<IPluginProjectContext>(new Context(project, repository)); builder.Services.AddSingleton<IPluginProjectSettings>(new Settings());
builder.Services.AddSingleton<IExternalChatSessions>(native);
var catalog = PluginCatalog.Discover(builder.Services, packages, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
await using var app = builder.Build(); catalog.Map(app);
app.MapGet("/", () => Microsoft.AspNetCore.Http.Results.Content("<!doctype html><html lang='ru'><head><meta charset='utf-8'><style>@font-face{font-family:'Material Symbols Rounded';src:url('/fonts/material-symbols-rounded-10ecc147.woff2')}html{font-size:100%}body{margin:2rem;font-family:Arial,sans-serif;background:#f8fbf9;color:#20382b}</style></head><body></body></html>", "text/html"));
app.MapGet("/fonts/material-symbols-rounded-10ecc147.woff2", () => Microsoft.AspNetCore.Http.Results.File(Path.Combine(source, "src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2"), "font/woff2"));
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(60) };
var endpoint = $"/api/plugins/wishes/projects/{project}/queue";
if (args.Length == 2)
{
    await ReloadProbe.RunAsync(app, http, endpoint, package, args[1][9..], output, token);
    await app.StopAsync(token);
    return;
}
var view = JsonNode.Parse(await http.GetStringAsync(endpoint, token))!.AsObject();
Check(view["contract"]!.GetValue<string>() == "wish-queue-status-v1" && view["tasks"]!.AsArray().Count == 5, "Actual owner CLI page was not returned");
Check(view["tasks"]!.AsArray().Single(row => row!["id"]!.GetValue<int>() == 1)!["title"]!.GetValue<string>() == longTitle, "Owner CLI damaged the original Cyrillic title");
Check(native.Calls == 0 && HashQueue() == before, "Queue GET read a native session or mutated durable tasks");
var first = JsonNode.Parse(await http.GetStringAsync(endpoint + "/1/session", token))!;
Check(first["state"]!.GetValue<string>() == "Running" && native.Calls == 1, "Public SessionManagement bridge was not used");
Check(native.LastConsumer == "wishes", "Caller-bound consumer identity changed");
using (var invalid = await http.GetAsync(endpoint + "/0/session", token)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid task zero exposed a different task's session");
using (var foreign = await http.GetAsync($"/api/plugins/wishes/projects/{Guid.NewGuid()}/queue", token)) Check(!foreign.IsSuccessStatusCode, "Foreign project could access the queue");
using (var disable = await http.PostAsJsonAsync($"/api/plugins/projects/{project}/wishes/enabled", new { enabled = false }, token)) Check(disable.IsSuccessStatusCode, "Project disable failed");
using (var disabled = await http.GetAsync(endpoint, token)) Check(!disabled.IsSuccessStatusCode, "Disabled plugin could read the queue");
using (var enable = await http.PostAsJsonAsync($"/api/plugins/projects/{project}/wishes/enabled", new { enabled = true }, token)) Check(enable.IsSuccessStatusCode, "Project enable failed");
native.Fail = "ses_fixture5";
using (var missing = await http.GetAsync(endpoint + "/5/session", token)) Check(missing.StatusCode == HttpStatusCode.NotFound, "Missing native session became idle/empty success");
Check((await http.GetAsync(endpoint, token)).IsSuccessStatusCode, "One unavailable session blocked the queue"); native.Fail = null;
native.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously); native.Maximum = 0;
var held = Enumerable.Range(1, 5).Select(id => http.GetAsync(endpoint + "/" + id + "/session", token)).ToArray();
while (native.Active < 4) await Task.Delay(25, token);
Check(native.Maximum == 4 && !held[4].IsCompleted, "Native budget was not shared across simultaneous requests");
using (var independent = await http.GetAsync(endpoint, token)) Check(independent.IsSuccessStatusCode, "Held sessions blocked ready queue data");
native.Hold.TrySetResult();
foreach (var response in await Task.WhenAll(held)) { using (response) Check(response.IsSuccessStatusCode, "Held native preview did not recover"); }
Check(native.Maximum == 4 && native.Active == 0 && HashQueue() == before, "Native limit/cleanup or durable history invariant failed");
if (Environment.GetEnvironmentVariable("WISHES_BROWSER") == "1")
{
    var psi = new ProcessStartInfo("node.exe") { UseShellExecute = false, WorkingDirectory = source };
    foreach (var argument in new[] { "tests/WishesPluginSmoke/browser.mjs", app.Urls.Single(), project.ToString(), Path.Combine(output, "chrome") }) psi.ArgumentList.Add(argument);
    using var browser = Process.Start(psi)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Browser verification failed");
}
await app.StopAsync(token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivatePluginHttpAndOwnerCli = true,
    actualHostSessionBridgeWithControlledRootService = true, ownershipAndDisabled = true, maximumNativeReads = native.Maximum,
    missingSessionDoesNotBlockQueue = true, queueUnchanged = true, nativeSessionsCreated = 0, productionTouched = false }), token);
Console.WriteLine("PASS wishes private plugin/actual CLI/caller-bound sessions/4+16 budget: " + output);

async Task Git(params string[] arguments) => await Run("git.exe", arguments);
async Task Cli(params string[] arguments) => await Run("pwsh.exe", new[] { "-NoLogo", "-NoProfile", "-File", Path.Combine(scripts, "wishes.ps1") }.Concat(arguments).ToArray());
async Task Run(string executable, string[] arguments)
{
    var psi = new ProcessStartInfo(executable) { WorkingDirectory = repository, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
    foreach (var argument in arguments) psi.ArgumentList.Add(argument);
    using var process = Process.Start(psi)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); _ = await stdout; Check(process.ExitCode == 0, executable + ": " + await stderr);
}
static void Check(bool value, string error) { if (!value) throw new Exception(error); }
sealed class Context(Guid project, string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => Task.FromResult(id == project ? root : throw new UnauthorizedAccessException());
    public Task DemandIdleAsync(Guid id, string path, CancellationToken token) => throw new InvalidOperationException("No write is allowed in this fixture");
}
sealed class Settings : IPluginProjectSettings
{
    private readonly HashSet<string> disabled = [];
    public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled);
    public Task SetEnabledAsync(Guid project, string id, bool enabled, CancellationToken token) { if (enabled) disabled.Remove(id); else disabled.Add(id); return Task.CompletedTask; }
}
sealed class NativeSessions(Guid project, Dictionary<string, string> addresses) : IExternalChatSessions
{
    public int Calls, Active, Maximum; public string? LastConsumer, Fail; public TaskCompletionSource? Hold;
    public async Task<ExternalChatPreview> PreviewAsync(string consumer, Guid id, string directory, string session, CancellationToken token)
    {
        if (consumer != "wishes" || id != project || !addresses.TryGetValue(session, out var expected) || expected != directory) throw new UnauthorizedAccessException();
        LastConsumer = consumer; Interlocked.Increment(ref Calls); var active = Interlocked.Increment(ref Active);
        int current; do { current = Maximum; } while (active > current && Interlocked.CompareExchange(ref Maximum, active, current) != current);
        try { if (session == Fail) throw new KeyNotFoundException("Own missing-session fixture"); if (Hold is { } held) await held.Task.WaitAsync(token); return new(session, "Owned session", directory, "fixture/model", "Running"); }
        finally { Interlocked.Decrement(ref Active); }
    }
    public Task<ExternalChatLink> AttachAsync(string c, Guid p, string d, string s, CancellationToken t) => throw new Exception("Unexpected attach");
    public Task<ExternalChatLink> ReadAsync(string c, Guid p, Guid l, CancellationToken t) => throw new Exception("Unexpected link read");
    public Task<ExternalChatMessages> MessagesAsync(string c, Guid p, Guid l, string? u, CancellationToken t) => throw new Exception("Unexpected messages");
    public Task<ExternalChatSend> SendAsync(string c, Guid p, Guid l, Guid r, string x, CancellationToken t) => throw new Exception("Unexpected send");
    public Task<ExternalChatSend?> CheckAsync(string c, Guid p, Guid l, Guid r, CancellationToken t) => throw new Exception("Unexpected command");
    public Task<ExternalChatSend> DecideAsync(string c, Guid p, Guid l, Guid r, long i, string o, CancellationToken t) => throw new Exception("Unexpected decision");
    public Task<IReadOnlyList<InboxNativePermission>> PermissionsAsync(string c, Guid p, Guid l, CancellationToken t) => throw new Exception("Unexpected permissions");
    public Task<InboxNativePermission> ReplyPermissionAsync(string c, Guid p, Guid l, long i, string o, CancellationToken t) => throw new Exception("Unexpected permission reply");
}
