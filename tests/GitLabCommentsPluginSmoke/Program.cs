using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;
using GitWorkspaces;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--identity-search") ? 20 : 8)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "gitlab-comments", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var fixtureState = new GitLabFixture(); var projectId = Guid.NewGuid(); var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
var knownMrFixture = new KnownMrFixture();
await WorktreeFixture.PrepareAsync(root, token);
var fixtureBuilder = WebApplication.CreateBuilder(); fixtureBuilder.WebHost.UseUrls("http://127.0.0.1:0"); fixtureBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
await using var gitlab = fixtureBuilder.Build();
gitlab.MapPost("/{**path}", async context => { await (await fixtureState.PostReply(context)).ExecuteAsync(context); });
gitlab.MapDelete("/{**path}", async context => { await (await fixtureState.DeleteNote(context)).ExecuteAsync(context); });
gitlab.MapPut("/{**path}", async context => { await (await fixtureState.ResolveDiscussion(context)).ExecuteAsync(context); });
gitlab.MapGet("/{**path}", async (HttpContext context) =>
{
    if (args.Contains("--known-mr")) return await knownMrFixture.Handle(context);
    if (context.Request.Path.Value!.EndsWith("/merge_requests", StringComparison.Ordinal))
    {
        if (fixtureState.BeforeBranchSearch is { } beforeBranch) await beforeBranch(context.Request.Query["source_branch"].ToString());
        if (fixtureState.BeforeSearch is { } beforeSearch) await beforeSearch();
    }
    if (context.Request.Path.Value!.EndsWith("/discussions", StringComparison.Ordinal) && fixtureState.BeforeDiscussions is { } before) await before();
    return fixtureState.Handle(context);
});
await gitlab.StartAsync(token); var server = gitlab.Urls.Single(); fixtureState.Server = server;
knownMrFixture.Server = server;
var mrUrl = server + "/group/subgroup/project/-/merge_requests/7";
var packages = Path.Combine(output, "plugins");
var packageIndex = Array.IndexOf(args, "--package");
if (packageIndex >= 0 && packageIndex + 1 == args.Length) throw new ArgumentException("--package requires the explicitly prepared package directory");
var packageSource = packageIndex >= 0 ? Path.GetFullPath(args[packageIndex + 1]) : Path.GetFullPath("artifacts/plugins-development/gitlab-comments");
foreach (var id in new[] { "gitlab-connection", "gitlab-mr-search", "gitlab-comments" })
{
    var source = id == "gitlab-comments" ? packageSource : Path.Combine(Path.GetDirectoryName(packageSource)!, id);
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
        var destination = Path.Combine(packages, id, Path.GetRelativePath(source, file));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
    }
}
if (args.Contains("--known-mr"))
{
    await KnownMrChecks.Run(output, packages, root, projectId, server, knownMrFixture, token);
    return;
}
if (args.Contains("--worktrees"))
{
    await WorktreeFlowChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--search") || args.Contains("--addressed-tags") || args.Contains("--identity-search"))
{
    await MrSearchFlowChecks.RunAsync(output, packages, root, projectId, server, fixtureState, args, token);
    return;
}
if (args.Contains("--code-context"))
{
    await CodeContextFlowChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--actions"))
{
    await DiscussionActionChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--independent"))
{
    await IndependentDiscussionChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--replies"))
{
    await ReplyFlowChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--deletions"))
{
    await DeleteFlowChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--sharing-lock-child") || args.Contains("--sharing-lock-abandon"))
{
    var mode = args.Contains("--sharing-lock-abandon") ? "--sharing-lock-abandon" : "--sharing-lock-child";
    FileSharingChecks.ChildLock(packages, args[Array.IndexOf(args, mode) + 1], mode == "--sharing-lock-abandon");
    return;
}
if (args.Contains("--sharing-probe"))
{
    await SharingPrimitiveProbe.RunAsync(output, token);
    return;
}
if (args.Contains("--file-sharing"))
{
    await FileSharingChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--connections"))
{
    await ConnectionFlowChecks.RunAsync(output, packages, root, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--implementations"))
{
    await ImplementationFlowChecks.RunAsync(output, packages, root, server, mrUrl, fixtureState, args, token);
    return;
}
if (args.Contains("--reviews") || args.Contains("--reviews-tail") || args.Contains("--native-real") || args.Contains("--research"))
{
    await ReviewFlowChecks.RunAsync(output, packages, root, projectId, server, mrUrl, fixtureState, args, token);
    return;
}
using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
var dataTarget = Path.Combine(output, "relocated-data"); Directory.CreateDirectory(dataTarget);
var dataAlias = Path.Combine(output, "data-junction");
await Junction(dataAlias, dataTarget, token);
var pluginData = Path.Combine(dataAlias, "plugins", "gitlab-comments");
var projectSettings = new ProjectSettings(projectId);
var (app, catalog) = Host(false);
await using (app)
using (catalog)
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var api = $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions";
    var plugins = await Get("/api/plugins"); Check(plugins.GetProperty("plugins").GetArrayLength() == 1 && plugins.GetProperty("errors").GetArrayLength() == 0, "Published plugin DLL did not load dynamically");
    var connection = await Get("/api/plugins/gitlab-connection/connection");
    Check(connection.GetProperty("readOnly").GetBoolean() && !connection.GetRawText().Contains(GitLabFixture.Secret), "Connection status exposed token or did not declare read-only");
    await Reject(HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(http, projectId, root, "https://foreign.example/group/project/-/merge_requests/7", token), HttpStatusCode.BadRequest);
    await Reject(HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(http, projectId, root, mrUrl + "?private_token=not-allowed", token), HttpStatusCode.BadRequest);
    Check(fixtureState.Requests.Count == 0, "Invalid origin/query caused an outbound GitLab request");
    var subscribed = await Send(HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(http, projectId, root, mrUrl + "#note_1", token)); var id = subscribed.GetProperty("id").GetGuid(); var itemApi = api + "/" + id;
    var canonicalData = Path.Combine(dataTarget, "plugins", "gitlab-comments");
    Check(Directory.GetFiles(canonicalData, "*.json").Length == 1, "Trusted data junction did not resolve to canonical storage");
    Check(subscribed.GetProperty("snapshot").GetProperty("discussions").GetArrayLength() == 101, "Paginated discussions were truncated");
    LegacyFingerprintChecks.Check(subscribed);
    Check(fixtureState.Requests.Count == 4 && fixtureState.Requests.All(item => item.Method == "GET" && item.Authenticated), "Reader made non-GET or unauthenticated fixture requests");
    Check(!subscribed.GetRawText().Contains("SYSTEM-ONLY"), "System-only discussion leaked into actionable comments");
    var repeated = await Send(HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(http, projectId, root, mrUrl, token));
    Check(repeated.GetProperty("id").GetGuid() == id && (await Get(api)).GetArrayLength() == 1 && fixtureState.Requests.Count == 4, "Canonical repeated subscription duplicated state or network reads");
    var version = Discussion(subscribed).GetProperty("version").GetString()!;
    var marked = await Send(HttpMethod.Put, itemApi + "/mark", new { discussionId = "d-1", expectedVersion = version, state = "Done" });
    var markedAt = marked.GetProperty("marks").GetProperty("d-1").GetProperty("at").GetString();
    var replay = await Send(HttpMethod.Put, itemApi + "/mark", new { discussionId = "d-1", expectedVersion = version, state = "Done" });
    Check(replay.GetProperty("marks").GetProperty("d-1").GetProperty("at").GetString() == markedAt, "Idempotent mark changed its receipt time");
    Check(!Discussion(marked).GetProperty("resolved").GetBoolean(), "Local Done resolved a GitLab discussion");
    await Reject(HttpMethod.Put, itemApi + "/mark", new { discussionId = "d-1", expectedVersion = version, state = "Resolved" }, HttpStatusCode.BadRequest);
    var noChange = await Send(HttpMethod.Post, itemApi + "/sync"); Check(noChange.GetProperty("historyCount").GetInt32() == 1, "Unchanged sync duplicated immutable editions");
    fixtureState.Revision = 2;
    var changed = await Send(HttpMethod.Post, itemApi + "/sync");
    Check(changed.GetProperty("historyCount").GetInt32() == 2 && Discussion(changed).GetProperty("notes").GetArrayLength() == 2 &&
        changed.GetProperty("marks").GetProperty("d-1").GetProperty("version").GetString() == version && Discussion(changed).GetProperty("version").GetString() != version,
        "A new reply reset/lost the old mark or failed to expose its new edition");
    await Reject(HttpMethod.Put, itemApi + "/mark", new { discussionId = "d-1", expectedVersion = version, state = "Selected" }, HttpStatusCode.Conflict);
    var history = await Get(itemApi + "/history/1");
    Check(history.GetProperty("discussions")[0].GetProperty("notes").GetArrayLength() == 1, "History was overwritten by a new reply");
    foreach (var mode in new[] { "Unauthorized", "Throttle", "Redirect", "Duplicate", "Malformed", "WrongMr", "MovedHead" })
    {
        fixtureState.Mode = mode; fixtureState.MrReads = 0;
        var failure = await Send(HttpMethod.Post, itemApi + "/sync");
        Check(failure.GetProperty("error").ValueKind == JsonValueKind.String && failure.GetProperty("historyCount").GetInt32() == 2 &&
            failure.GetProperty("snapshot").GetProperty("discussions").GetArrayLength() == 101, mode + " replaced the previous complete snapshot");
        await Reject(HttpMethod.Put, itemApi + "/mark", new { discussionId = "d-1", expectedVersion = Discussion(failure).GetProperty("version").GetString(), state = "Selected" }, HttpStatusCode.Conflict);
    }
    Check(fixtureState.RedirectHits == 0, "Reader followed a redirect with the private token");
    fixtureState.Mode = "NoHeaders"; fixtureState.Resolved = true;
    var recovered = await Send(HttpMethod.Post, itemApi + "/sync");
    Check(recovered.GetProperty("error").ValueKind == JsonValueKind.Null && Discussion(recovered).GetProperty("resolved").GetBoolean() &&
        recovered.GetProperty("marks").GetProperty("d-1").GetProperty("version").GetString() == version,
        "Missing pagination headers lost data, external resolved was not synced, or local state was rewritten");
    await Send(HttpMethod.Put, itemApi + "/tracking", new { enabled = false });
    await Reject(HttpMethod.Post, $"/api/plugins/gitlab-comments/projects/{Guid.NewGuid()}/subscriptions", new { mergeRequestUrl = mrUrl }, HttpStatusCode.NotFound);
    using (var foreign = new HttpRequestMessage(HttpMethod.Put, itemApi + "/tracking") { Content = JsonContent.Create(new { enabled = true }) })
    { foreign.Headers.Add("Origin", "https://foreign.example"); using var response = await http.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin plugin write admitted"); }
    Check(!string.Concat(Directory.GetFiles(pluginData, "*.json").Select(File.ReadAllText)).Contains(GitLabFixture.Secret), "Token leaked into persisted snapshots");
    await Send(HttpMethod.Post, $"/api/plugins/projects/{projectId}/gitlab-comments/enabled", new { enabled = false });
    var readsBeforeDisable = fixtureState.Requests.Count;
    await Reject(HttpMethod.Post, itemApi + "/sync", new { }, HttpStatusCode.Forbidden);
    Check(fixtureState.Requests.Count == readsBeforeDisable, "Project-disabled plugin still read GitLab");
    await Send(HttpMethod.Post, $"/api/plugins/projects/{projectId}/gitlab-comments/enabled", new { enabled = true });
    var movedData = Path.Combine(dataTarget, "plugins", "moved-state");
    Directory.Move(canonicalData, movedData); await Junction(canonicalData, movedData, token);
    try { await Reject(HttpMethod.Get, api, new { }, HttpStatusCode.Conflict); }
    finally { Directory.Delete(canonicalData); Directory.Move(movedData, canonicalData); }
    await Send(HttpMethod.Put, itemApi + "/tracking", new { enabled = true });
    if (args.Contains("--browser"))
    {
        // Keep the native/API assertions separate from UI writes, all restricted to this isolated server/data.
        var start = new ProcessStartInfo("node") { UseShellExecute = false }; start.ArgumentList.Add("tests/GitLabCommentsPluginSmoke/browser.mjs");
        foreach (var argument in new[] { app.Urls.Single(), projectId.ToString(), output, mrUrl }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome checks failed");
    }
    await File.WriteAllTextAsync(Path.Combine(output, "source-result.json"), JsonSerializer.Serialize(new { passed = true, subscriptions = 1, discussions = 101,
        getOnly = fixtureState.Requests.All(item => item.Method == "GET"), fixtureState.RedirectHits, pluginData, checks = "pagination, auth isolation, canonical dedup, version marks, immutable history, failure preservation, cross-origin, explicit tracking" }), token);
    await app.StopAsync(token);

    async Task<JsonElement> Get(string path) => await Send(HttpMethod.Get, path);
    async Task<JsonElement> Send(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
        Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
        using var json = JsonDocument.Parse(text); return json.RootElement.Clone();
    }
    async Task Reject(HttpMethod method, string path, object body, HttpStatusCode status)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        using var response = await http.SendAsync(request, token); Check(response.StatusCode == status, "Expected " + status + ", got " + response.StatusCode + ": " + await response.Content.ReadAsStringAsync(token));
    }
}
// A restart retains identity/editions/marks. The actual hosted worker discovers a durable subscription without a UI visit.
fixtureState.Mode = "Normal"; fixtureState.Revision = 9;
foreach (var file in Directory.GetFiles(pluginData, "*.json"))
{
    var data = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!.AsObject(); data["attemptedAt"] = DateTimeOffset.UtcNow.AddMinutes(-2);
    await File.WriteAllTextAsync(file, data.ToJsonString(), token);
}
projectSettings.Disabled = true;
var readsBeforeDisabledWorker = fixtureState.Requests.Count;
var (disabledHost, disabledCatalog) = Host(true);
await using (disabledHost)
using (disabledCatalog)
{
    await disabledHost.StartAsync(token);
    await Task.Delay(500, token);
    Check(fixtureState.Requests.Count == readsBeforeDisabledWorker, "Project-disabled background worker still contacted GitLab");
    await disabledHost.StopAsync(token);
}
projectSettings.Disabled = false;
var (restarted, restartedCatalog) = Host(true);
await using (restarted)
using (restartedCatalog)
{
    await restarted.StartAsync(token); using var client = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
    var success = false;
    for (var attempt = 0; attempt < 100; attempt++)
    {
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions", token);
        if (list.GetArrayLength() == 1 && list[0].GetProperty("snapshot").GetProperty("discussions")[0].GetProperty("notes")[0].GetProperty("body").GetString()!.Contains("revision 9"))
        { success = true; Check(list[0].GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() == "Done", "Restart lost local marks"); break; }
        await Task.Delay(100, token);
    }
    Check(success, "Real background worker did not restore/sync persisted subscriptions on restart");
    await restarted.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(output, "background-result.json"), JsonSerializer.Serialize(new
    { passed = true, trustedDataJunctionSupported = true, laterRootReparseRejected = true, projectDisabledWorkerMadeNoRequests = true,
        durableSubscriptionRestoredWithoutUi = true, marksPreserved = true }), token);
Console.WriteLine("PASS GitLab comments published DLL/API/HTTP fixture, 101 discussions, local marks/history/restart/background worker. " + output);

(WebApplication App, PluginCatalog Catalog) Host(bool workers)
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret;
    builder.Configuration["GitLabComments:DataDirectory"] = pluginData;
    builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
    builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, root));
    builder.Services.AddGitWorkspaces();
    builder.Services.AddSingleton<IPluginProjectSettings>(projectSettings);
    builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
    if (!workers) builder.Services.RemoveAll<IHostedService>();
    var discovered = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var host = builder.Build(); discovered.Map(host);
    host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Изолированный проект с длинным русским названием", fullPath = root } });
    host.MapGet("/api/projects/{id:guid}/tasks", () => new[] { new { id = Guid.NewGuid(), taskNumber = "FIXTURE-1", title = "Проверка комментариев", gitLabMergeRequestUrl = mrUrl } });
    host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted reviewer", providerId = "fixture", variants = new[] { "exact" } } });
    host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, root), "text/html"));
    host.MapPost("/fixture/change", () => { fixtureState.Revision++; return Results.Ok(); });
    host.MapPost("/fixture/fail", () => { fixtureState.Mode = "Unauthorized"; return Results.Ok(); });
    host.MapPost("/fixture/recover", () => { fixtureState.Mode = "Normal"; return Results.Ok(); });
    return (host, discovered);
}
static JsonElement Discussion(JsonElement item) => item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "d-1");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Junction(string link, string target, CancellationToken token)
{
    if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
    var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; await process.WaitForExitAsync(token);
    Check(process.ExitCode == 0, "Cannot create the isolated application-data junction: " + await process.StandardError.ReadToEndAsync(token));
}

sealed class Projects(Guid projectId, string directory, Guid? otherProject = null) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == projectId || id == otherProject ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid id, string path, CancellationToken token) => throw new Exception("Read-only GitLab plugin must not need a worktree mutation guard");
}
sealed class ProjectSettings(Guid projectId, Guid? otherProject = null) : IPluginProjectSettings
{
    public bool Disabled;
    public string DisabledPlugin = "gitlab-comments";
    public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => id == projectId || id == otherProject
        ? Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { DisabledPlugin } : new HashSet<string>()) : throw new KeyNotFoundException();
    public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token)
    { if (id != projectId || pluginId != "gitlab-comments") throw new KeyNotFoundException(); Disabled = !enabled; return Task.CompletedTask; }
}
sealed class GitLabFixture
{
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> CodeFiles = new(StringComparer.Ordinal);
    public bool OldSidePositions;
    public bool UnsafeCodePath;
    public string CodeFileMode = "Normal";
    public int DiscussionLimit = 100;
    public bool CompactDiscussionStates;
    public const string Secret = "fixture-private-token-not-a-real-secret";
    public string Server = ""; public string Mode = "Normal"; public int Revision = 1; public bool Resolved; public int MrReads; public int RedirectHits; public string DiffMode = "Ready"; public string TargetBranch = "main";
    public string AccessToken = Secret;
    public Func<Task>? BeforeDiscussions;
    public Func<Task>? BeforeSearch;
    public Func<string, Task>? BeforeBranchSearch;
    public string SearchMode = "Normal";
    public bool LargeNote;
    public Dictionary<long, string> Branches = [];
    public List<(string Method, bool Authenticated)> Requests = [];
    public string ReplyMode = "Normal";
    public int ReplyWrites;
    public Func<Task>? BeforeReply;
    public List<object> ReplyNotes = [];
    public long AccountId = 1;
    public string DeleteMode = "Normal";
    public int DeleteRequests;
    public HashSet<long> DeletedNotes = [];
    public Func<Task>? BeforeDelete;
    public int ResolutionWrites;
    public string ResolutionMode = "Normal";
    public async Task<IResult> ResolveDiscussion(HttpContext context)
    {
        Requests.Add((context.Request.Method, context.Request.Headers["PRIVATE-TOKEN"] == AccessToken));
        if (context.Request.Headers["PRIVATE-TOKEN"] != AccessToken) return Results.Unauthorized();
        ResolutionWrites++;
        if (ResolutionMode == "Forbidden") return Results.StatusCode(403);
        Resolved = (await context.Request.ReadFromJsonAsync<JsonElement>()).GetProperty("resolved").GetBoolean();
        if (ResolutionMode == "Unknown") return Results.StatusCode(503);
        return Results.Json(new { id = ResolutionMode == "WrongId" ? "wrong" : context.Request.Path.Value!.Split('/').Last(), notes = new[] { Note(1, "Resolution response", false) } });
    }
    public async Task<IResult> DeleteNote(HttpContext context)
    {
        Requests.Add((context.Request.Method, context.Request.Headers["PRIVATE-TOKEN"] == AccessToken));
        if (context.Request.Headers["PRIVATE-TOKEN"] != AccessToken) return Results.Unauthorized();
        if (!long.TryParse(context.Request.Path.Value!.Split('/').Last(), out var id)) return Results.BadRequest();
        DeleteRequests++;
        if (BeforeDelete is { } before) await before();
        if (DeleteMode == "Forbidden") return Results.StatusCode(403);
        if (DeleteMode == "NotFound" || !DeletedNotes.Add(id)) return Results.NotFound();
        if (DeleteMode == "Unknown") return Results.StatusCode(503);
        if (DeleteMode == "Redirect") return Results.Redirect(Server + "/redirect-target", false, true);
        if (DeleteMode == "WrongSuccess") return Results.Ok();
        return Results.NoContent();
    }
    public async Task<IResult> PostReply(HttpContext context)
    {
        Requests.Add((context.Request.Method, context.Request.Headers["PRIVATE-TOKEN"] == AccessToken));
        if (!context.Request.Path.Value!.EndsWith("/discussions/d-1/notes", StringComparison.Ordinal)) return Results.NotFound();
        if (context.Request.Headers["PRIVATE-TOKEN"] != AccessToken) return Results.Unauthorized();
        if (BeforeReply is { } before) await before();
        if (ReplyMode == "Forbidden") return Results.StatusCode(403);
        var data = await context.Request.ReadFromJsonAsync<JsonElement>();
        ReplyWrites++;
        var note = new { id = 2000 + ReplyWrites, body = data.GetProperty("body").GetString(), system = false,
            author = new { id = 1, username = "fixture-user" }, created_at = DateTimeOffset.UtcNow, updated_at = DateTimeOffset.UtcNow, resolvable = false };
        ReplyNotes.Add(note);
        if (ReplyMode == "Unknown") return Results.StatusCode(503);
        if (ReplyMode == "Redirect") return Results.Redirect(Server + "/redirect-target", false, true);
        if (ReplyMode == "Malformed") return Results.Content("not-json", "application/json", statusCode: 201);
        return Results.Json(note, statusCode: 201);
    }
    public IResult Handle(HttpContext context)
    {
        var path = context.Request.Path.Value!;
        if (path == "/redirect-target") { RedirectHits++; return Results.Ok(); }
        Requests.Add((context.Request.Method, context.Request.Headers["PRIVATE-TOKEN"] == AccessToken));
        if (Mode == "Unauthorized") return Results.StatusCode(401);
        if (Mode == "Throttle") return Results.StatusCode(429);
        if (Mode == "Redirect") return Results.Redirect(Server + "/redirect-target", false, true);
        if (path.EndsWith("/api/v4/user", StringComparison.Ordinal))
        {
            if (Mode == "MalformedUser") return Results.Json(new { missing = "user identity" });
            return context.Request.Headers["PRIVATE-TOKEN"] == AccessToken ? Results.Json(new { id = AccountId, username = "fixture-user" }) : Results.StatusCode(401);
        }
        if (Uri.UnescapeDataString(path) == "/api/v4/projects/group/subgroup/project")
            return Results.Json(new { id = 42, path_with_namespace = "group/subgroup/project" });
        if (path.EndsWith("/merge_requests", StringComparison.Ordinal))
        {
            var branch = context.Request.Query["source_branch"].ToString();
            if (branch == "feature/failure") return Results.StatusCode(403);
            if (SearchMode == "Malformed") return Results.Json(new { not = "a list" });
            var searchPage = int.Parse(context.Request.Query["page"].ToString());
            var count = SearchMode.StartsWith("Many", StringComparison.Ordinal) ? 101 : SearchMode == "Duplicate" ? 2 : branch == "feature/empty" ? 0 : branch == "feature/multiple" ? 2 : 1;
            var first = (searchPage - 1) * 100;
            if (SearchMode is not ("NoHeaders" or "ManyNoHeaders")) context.Response.Headers["X-Next-Page"] = SearchMode == "BadPages" ? "99" : first + 100 < count ? (searchPage + 1).ToString() : "";
            return Results.Json(Enumerable.Range(first, Math.Max(0, Math.Min(100, count - first))).Select(index => new
            {
                iid = SearchMode == "Duplicate" ? 7 : branch == "feature/multiple" ? 8 + index : branch == "feature/other" ? 10 : 7 + index,
                project_id = 42, source_project_id = SearchMode == "Fork" ? 99 : 42,
                web_url = (SearchMode == "Foreign" ? "https://foreign.invalid" : Server) + "/group/subgroup/project/-/merge_requests/" + (SearchMode == "Duplicate" ? 7 : branch == "feature/multiple" ? 8 + index : branch == "feature/other" ? 10 : 7 + index),
                title = SearchMode == "Large" ? new string('a', 1100000) : "Автоматически найденный MR — длинный русский заголовок проверки интерфейса",
                state = branch == "feature/other" && SearchMode == "Tags" ? "merged" : SearchMode == "Closed" ? "closed" : "opened",
                draft = SearchMode == "Draft" || SearchMode == "Tags" && branch == "feature/multiple" && index == 0,
                source_branch = SearchMode == "WrongSource" ? "feature/wrong" : branch, target_branch = "main"
            }));
        }
        if (path.EndsWith("/repository/tree", StringComparison.Ordinal))
        {
            var sha = context.Request.Query["ref"].ToString(); var treePage = int.Parse(context.Request.Query["page"].ToString());
            var files = CodeFiles.Keys.Where(key => key.StartsWith(sha + ":", StringComparison.Ordinal)).Select(key => key[(sha.Length + 1)..]).Order(StringComparer.Ordinal).ToArray();
            context.Response.Headers["X-Next-Page"] = treePage * 100 < files.Length ? (treePage + 1).ToString() : "";
            return Results.Json(files.Skip((treePage - 1) * 100).Take(100).Select(path => new { type = "blob", mode = "100644", path }));
        }
        if (path.Contains("/repository/files/", StringComparison.Ordinal))
        {
            var file = Uri.UnescapeDataString(path[(path.IndexOf("/repository/files/", StringComparison.Ordinal) + "/repository/files/".Length)..]);
            var sha = context.Request.Query["ref"].ToString();
            if (!CodeFiles.TryGetValue(sha + ":" + file, out var text)) return Results.NotFound();
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            return Results.Json(new { file_path = file, commit_id = CodeFileMode == "WrongSha" ? new string('f', 40) : sha, encoding = "base64", size = bytes.Length, content = Convert.ToBase64String(bytes) });
        }
        if (path.Contains("/versions", StringComparison.Ordinal))
        {
            if (DiffMode == "Unavailable") return Results.NotFound();
            var head = new string('a', 40); var baseSha = new string('1', 40); var startSha = new string('3', 40);
            if (path.EndsWith("/versions", StringComparison.Ordinal)) return Results.Json(new[] { new { id = 11, head_commit_sha = head, base_commit_sha = baseSha, start_commit_sha = startSha } });
            return Results.Json(new { id = 11, head_commit_sha = DiffMode == "WrongHead" ? new string('b', 40) : head, base_commit_sha = baseSha, start_commit_sha = startSha,
                state = DiffMode == "Limited" ? "overflow" : "collected", real_size = "1", diffs = new[] {
                    new { old_path = "src/old.cs", new_path = "src/ОченьДлинноеИмяФайлаДляПроверкиПереносаКомментариев.cs", diff = "@@ -10,1 +12,1 @@\n-return value;\n+return value ?? throw new InvalidOperationException();",
                        new_file = false, deleted_file = false, renamed_file = true, collapsed = false, too_large = DiffMode == "Limited" }
                } });
        }
        var matched = System.Text.RegularExpressions.Regex.Match(path, @"/merge_requests/(\d+)");
        var iid = matched.Success ? long.Parse(matched.Groups[1].Value) : 7;
        var url = Server + "/group/subgroup/project/-/merge_requests/" + iid;
        if (!path.EndsWith("/discussions", StringComparison.Ordinal))
        {
            MrReads++;
            return Results.Json(new { iid, project_id = 42, source_project_id = Mode == "ForkMr" ? 99 : 42, web_url = Mode == "WrongMr" ? url.Replace("/7", "/8") : url,
                title = "Замечания к обработке данных — длинный русский заголовок", state = Mode == "ClosedMr" ? "closed" : "opened", source_branch = Branches.GetValueOrDefault(iid, "feature/review"), target_branch = TargetBranch,
                sha = Mode == "MovedHead" && MrReads % 2 == 0 ? new string('b', 40) : new string('a', 40) });
        }
        if (Mode == "Malformed") return Results.Json(new { not = "a discussion list" });
        var page = int.Parse(context.Request.Query["page"].ToString());
        if (Mode != "NoHeaders") context.Response.Headers["X-Next-Page"] = page == 1 && DiscussionLimit > 99 ? "2" : "";
        var items = new List<object>();
        for (var i = page == 1 ? 1 : 100; i <= Math.Min(page == 1 ? 99 : 100, DiscussionLimit); i++)
        {
            var index = Mode == "Duplicate" && page == 2 ? 1 : i;
            var notes = new List<object>();
            if (!DeletedNotes.Contains(index)) notes.Add(Note(index, $"Комментарий revision {Revision} <img src=x onerror=\"globalThis.injected=true\">" + (LargeNote && index == 1 ? new string('x', 131072) : ""), false));
            if (index == 1 && Revision > 1 && !DeletedNotes.Contains(1001)) notes.Add(Note(1001, "Дополнительный ответ разработчика", false));
            if (index == 1) notes.AddRange(ReplyNotes.Where(note => !DeletedNotes.Contains(JsonSerializer.SerializeToElement(note).GetProperty("id").GetInt64())));
            if (notes.Count > 0) items.Add(new { id = "d-" + index, individual_note = false, notes });
        }
        if (page == 1) items.Add(new { id = "system", individual_note = true, notes = new[] { Note(5000, "SYSTEM-ONLY", true) } });
        // The second page has one additional standalone note, proving exact first-page boundaries.
        if (page == 2) items.Add(new { id = "d-101", individual_note = true, notes = new[] { Note(101, "Отдельный комментарий", false, false) } });
        return Results.Json(items);
    }
    private object Note(int id, string body, bool system, bool resolvable = true) => new
    {
        id, body, system, author = new { id = id == 1001 ? 2 : 1, username = id == 1001 ? "developer" : "reviewer" },
        created_at = "2026-11-24T10:00:00Z", updated_at = "2026-11-24T10:00:00Z", resolvable = resolvable && (!CompactDiscussionStates || id != 3), resolved = Resolved || CompactDiscussionStates && id == 2,
        position = new { new_path = UnsafeCodePath ? "../outside.txt" : "src/ОченьДлинноеИмяФайлаДляПроверкиПереносаКомментариев.cs", old_path = "src/old.cs", old_line = 10, new_line = OldSidePositions ? (int?)null : 12,
            base_sha = new string('1', 40), head_sha = new string('2', 40), start_sha = new string('3', 40) }
    };
}

internal static class FixturePage
{
    public static string Create(Guid projectId, string directory) => "<!DOCTYPE html><html lang=ru><meta charset=utf-8><title>GitLab comments fixture</title><style>@font-face{font-family:'Material Symbols Rounded';font-style:normal;font-weight:100 900;src:url(data:font/woff2;base64," +
        Convert.ToBase64String(File.ReadAllBytes("src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2")) +
        ") format('woff2')}body{margin:0;padding:24px;font-family:'Segoe UI',Arial,sans-serif;background:#f4f9f6}@media(max-width:650px){body{padding:16px}}</style><body><tg-gitlab-comments></tg-gitlab-comments><script type=module>import('/api/plugins/gitlab-comments/assets/ui/main.js').then(()=>{document.querySelector('tg-gitlab-comments').context=" +
        JsonSerializer.Serialize(new { projectId, directory }) + ";});</script></body></html>";
}
