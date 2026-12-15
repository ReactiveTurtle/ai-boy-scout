using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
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
using ModuleContracts.Plugins;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Host;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Api.Worktrees;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Domain.Projects;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "plugin-workflow", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
if (args.Contains("--shared-git-reads-only")) { await SharedGitChangesChecks.RunAsync(output, token); return; }
if (args.Contains("--inspect-native")) { await NativeTextChecks.InspectAsync(args[Array.IndexOf(args, "--inspect-native") + 1], token); return; }
var browserOnly = args.Contains("--browser-only") || args.Contains("--catalog-toolbar-only") || args.Contains("--plugin-tabs-only") || args.Contains("--extension-surfaces-only");
if (!browserOnly && !args.Contains("--migration-reload") && !args.Contains("--review-file-only") && !args.Contains("--comment-review-only") && !args.Contains("--file-context-only") && !args.Contains("--push-only") && !args.Contains("--parent-metadata-only") && !args.Contains("--line-source-parent-only")) await NativeTextChecks.RunAsync(output, token);
if (args.Contains("--native-real")) { await NativeTextChecks.RealAsync(output, args.Contains("--model") ? args[Array.IndexOf(args, "--model") + 1] : null, token); return; }
var catalogArguments = args.Select((value, index) => (value, index)).Where(item => item.value == "--plugin-catalog").ToArray();
if (catalogArguments.Length > 1 || catalogArguments.Length == 1 && (catalogArguments[0].index + 1 >= args.Length || args[catalogArguments[0].index + 1].StartsWith("--", StringComparison.Ordinal)))
    throw new ArgumentException("Use --plugin-catalog <prepared-package-directory> at most once.");
var sourceCatalog = Path.GetFullPath(catalogArguments.Length == 0 ? "artifacts/plugins-development" : args[catalogArguments[0].index + 1]);
if (!Directory.Exists(sourceCatalog)) throw new DirectoryNotFoundException("Prepared fixture plugin catalog does not exist: " + sourceCatalog);
// Read manifests only as bounded JSON data. This preflight neither installs nor
// executes source packages; the existing explicit fixture host admission stays below.
var sourcePackages = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (var directory in Directory.EnumerateDirectories(sourceCatalog))
{
    var manifest = Path.Combine(directory, "plugin.json");
    if (!File.Exists(manifest) || new FileInfo(manifest).Length is <= 0 or > 65536)
        throw new InvalidDataException("Prepared package requires a bounded plugin.json: " + directory);
    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, token));
    if (!document.RootElement.TryGetProperty("id", out var identity) || identity.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(identity.GetString()) ||
        !sourcePackages.TryAdd(identity.GetString()!, directory))
        throw new InvalidDataException("Prepared packages need distinct manifest IDs: " + manifest);
}
var expectedFixtureIds = catalogArguments.Length == 0
    ? new[] { "git-changes", "git-commit", "git-worktrees", "gitlab-comments" }
    : new[] { "git-changes", "remarks", "gitlab-comments", "git-commit", "git-worktrees" };
if (expectedFixtureIds.Any(id => !sourcePackages.ContainsKey(id)))
    throw new InvalidDataException("Prepared fixture catalog is missing required packages: " + string.Join(", ", expectedFixtureIds.Where(id => !sourcePackages.ContainsKey(id))));
var root = Path.Combine(output, "репозиторий & основной"); Directory.CreateDirectory(root);
await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Plugin fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "value = 1\n", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
var initialHead = await Git(root, "rev-parse", "HEAD");
var worktree = Path.Combine(output, "рабочая копия"); await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/fixture", worktree, "main");
await Git(root, "-c", "branch.autoSetupMerge=false", "branch", "--no-track", "feature/existing-free", "HEAD");
await Git(root, "config", "branch.feature/existing-free.remote", "."); await Git(root, "config", "branch.feature/existing-free.merge", "refs/heads/main");
var configBefore = await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token);
var packageRoot = Path.Combine(output, "plugins"); Directory.CreateDirectory(packageRoot);
foreach (var file in Directory.EnumerateFiles(sourceCatalog, "*", SearchOption.AllDirectories))
{ var destination = Path.Combine(packageRoot, Path.GetRelativePath(sourceCatalog, file)); Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination); }
var reviewOwnerId = "git-changes"; // Addressed fixture data, not generic host behavior.
var reviewOwnerPackage = Path.Combine(packageRoot, Path.GetRelativePath(sourceCatalog, sourcePackages[reviewOwnerId]));
// Invalid and disabled plugin packages must not execute or become API/UI contributions.
Directory.CreateDirectory(Path.Combine(packageRoot, "invalid")); await File.WriteAllTextAsync(Path.Combine(packageRoot, "invalid", "plugin.json"), "{\"id\":\"invalid\",\"name\":\"Invalid\",\"version\":\"1.0.0\",\"apiVersion\":99,\"contributions\":[]}", token);
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
var database = Path.Combine(output, "test.db");
builder.Configuration["GitChanges:DataDirectory"] = Path.Combine(output, "git-changes-data");
builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "plugin-data");
builder.Configuration["GitLabComments:DataDirectory"] = Path.Combine(output, "gitlab-comments");
builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "worktree-removal-queue");
builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.DbContext), "Microsoft.EntityFrameworkCore", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.DbContext)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute), "Microsoft.EntityFrameworkCore.Abstractions", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions), "Microsoft.EntityFrameworkCore.Relational", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions)));
builder.Services.AddPluginSharedLibrary(typeof(Microsoft.Data.Sqlite.SqliteConnection), "Microsoft.Data.Sqlite.Core", PluginSharedLibraries.PackageVersion(typeof(Microsoft.Data.Sqlite.SqliteConnection)));
builder.Services.RemoveAll<IHostedService>();
// Capture-only review fixtures must not contact a native provider when the private
// owner's worker starts. Explicit real-agent modes keep their normal session path.
if (!args.Contains("--commit-all-real") && !args.Contains("--worktree-ai-real"))
{
    builder.Services.AddSingleton<ModuleContracts.Sessions.IChatSessions, CaptureOnlyReviewSessions>();
    builder.Services.AddSingleton<ModuleContracts.Sessions.IReadOnlyChatRuns, CaptureOnlyReviewSessions>();
}
builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
var fakeAi = new TextFixture(); builder.Services.AddSingleton<IPluginTextAgent>(fakeAi);
var commitAllAi = new CommitAllFixture();
if (!args.Contains("--commit-all-real")) builder.Services.AddSingleton<IPluginCommitMessageAgent>(commitAllAi);
var worktreeAi = new WorktreePlanFixture();
if (args.Contains("--parent-metadata-only"))
{
    builder.Services.AddSingleton<ParentMetadataChecks.NoFullParentReader>();
    builder.Services.AddSingleton<IGitParentDiffReader>(provider => provider.GetRequiredService<ParentMetadataChecks.NoFullParentReader>());
}
if (args.Contains("--line-source-parent-only"))
{
    var nativeMetadata = builder.Services.Last(item => item.ServiceType == typeof(IGitParentMetadataReader));
    builder.Services.AddSingleton<LineSourceParentChecks.Probe>(provider => new(
        (IGitParentDiffReader)provider.GetRequiredService<IGitWorktreeReader>(),
        (IGitParentMetadataReader)ActivatorUtilities.CreateInstance(provider, nativeMetadata.ImplementationType!)));
    builder.Services.AddSingleton<IGitParentDiffReader>(provider => provider.GetRequiredService<LineSourceParentChecks.Probe>());
    builder.Services.AddSingleton<IGitParentMetadataReader>(provider => provider.GetRequiredService<LineSourceParentChecks.Probe>());
}
if (!args.Contains("--worktree-ai-real")) builder.Services.AddSingleton<IPluginWorktreePlanningAgent>(worktreeAi);
using var loggers = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
var extensionProject = args.Contains("--extension-surfaces-only") ? Project.Create("Проект проверочных расширений", root) : null;
if (extensionProject is not null) await PluginExtensionFixtureChecks.PrepareAsync(packageRoot, extensionProject.Id, token);
if (args.Contains("--plugin-tabs-only")) await PluginTabFixtureChecks.PrepareAsync(packageRoot, token);
var plugins = PluginCatalog.Discover(builder.Services, packageRoot, loggers.CreateLogger("Plugins"));
await using var app = builder.Build();
app.MapRepositoryGitEndpoints(); app.MapRepositoryReviewEndpoints(); app.MapRepositoryWorkspaceEndpoints(); plugins.Map(app);
app.MapGet("/api/projects", async (IProjectRepository projects) => (await projects.ListAsync(token)).Select(ProjectDto.From));
app.MapGet("/api/processes", () => Array.Empty<object>());
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
app.MapGet("/api/opencode/status", () => new { state = "Connected" });
app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/commit-message", name = "Fixture proposal", providerId = "fixture", variants = args.Contains("--worktree-ai-only") ? new[] { "careful" } : Array.Empty<string>() } });
var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) }); app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
await app.Services.InitializeGitWorkspaceRegistryAsync(token);
Guid projectId;
PluginImportSnapshotReceipt reviewImportReceipt;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    var project = extensionProject ?? Project.Create("Plugin workflow", root); projectId = project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    // Offline export of this newly migrated, uniquely owned fixture DB only. The
    // running plugin receives the real caller-bound immutable snapshot capability,
    // never this exporter or a root fake IPluginImportSnapshots.
    var archive = await new TodoGraph.Api.RepositoryReviews.LegacyRepositoryReviewMigration(db).ExportAsync(token);
    var imports = scope.ServiceProvider.GetRequiredService<PluginImportSnapshotStore>();
    Check(imports.Root == new PluginImportSnapshotStore(database).Root, "Fixture import assignment must use the canonical fixture DB parent, never user data");
    reviewImportReceipt = await imports.AssignAsync(reviewOwnerId, PluginInstallation.Read(reviewOwnerPackage).ProjectId, sourceOwner: null,
        Guid.NewGuid(), new PluginImportSnapshot("repository-review-v1", archive.SourceId, archive.Sha256, archive.Json), token);
    // Assigned once per unique fixture output. Lifecycle/reload reads this same
    // durable receipt/binding; it must not re-export/reassign with a new operation.
    Console.WriteLine($"Fixture import {reviewImportReceipt.OperationId}: {reviewImportReceipt.ReceiptPath}; source catalog {sourceCatalog}");
}
if (args.Contains("--worktree-ai-only") && args.Contains("--browser"))
    app.MapPost("/fixture/creation-recovery", () => CreationRecoveryChecks.SeedAsync(output, root, projectId, "browser-recovery", token));
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
var initialCatalog = await Get("/api/plugins"); var packageCount = initialCatalog.GetProperty("plugins").GetArrayLength();
var requiredPackageIds = expectedFixtureIds;
Check(requiredPackageIds.All(id => initialCatalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == id)) && initialCatalog.GetProperty("errors").GetArrayLength() == (args.Contains("--plugin-tabs-only") ? 4 : 1),
    "Required independent packages must load and incompatible ABI must be rejected");
if (args.Contains("--migration-reload"))
{
    var selectedIndex = Array.IndexOf(args, "--migration-id");
    var selectedId = selectedIndex >= 0 && selectedIndex + 1 < args.Length ? args[selectedIndex + 1] : null;
    await MigrationReloadChecks.RunAsync(app.Services, http, packageRoot, projectId, worktree, output, token, selectedId);
    await app.StopAsync(token); return;
}
if (args.Contains("--review-file-only"))
{
    await ReviewFileChecks.RunAsync(output, http, app.Services, token);
    await LineRangeChecks.RunAsync(output, http, app.Services, token);
    await FileContextChecks.RunAsync(output, http, app.Services, token, args.Contains("--browser"));
    await app.StopAsync(token); return;
}
if (args.Contains("--comment-review-only"))
{
    await LineRangeChecks.RunAsync(output, http, app.Services, token);
    await app.StopAsync(token); return;
}
if (args.Contains("--push-only"))
{
    await PushChecks.RunAsync(output, root, worktree, projectId, http, args.Contains("--browser"), token);
    await app.StopAsync(token); return;
}
if (args.Contains("--parent-metadata-only"))
{
    await ParentMetadataChecks.RunAsync(output, root, worktree, projectId, http, app.Services, token);
    await app.StopAsync(token); return;
}
if (args.Contains("--line-source-parent-only"))
{
    await LineSourceParentChecks.RunAsync(output, root, worktree, projectId, http, app.Services, token);
    await app.StopAsync(token); return;
}
if (args.Contains("--catalog-toolbar-only"))
{
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/toolbar-browser.mjs", app.Urls.Single(), projectId.ToString(), worktree, output }) start.ArgumentList.Add(argument);
    using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Repository/plugin toolbar Chrome check failed");
    await app.StopAsync(token); return;
}
if (args.Contains("--plugin-tabs-only"))
{
    await PluginTabFixtureChecks.RunAsync(output, app.Urls.Single(), projectId, worktree, http, token);
    await app.StopAsync(token); return;
}
if (args.Contains("--extension-surfaces-only"))
{
    await PluginExtensionFixtureChecks.RunAsync(output, app.Urls.Single(), projectId, root, worktree, token);
    await app.StopAsync(token); return;
}
if (args.Contains("--file-context-only"))
{
    await FileContextChecks.RunAsync(output, http, app.Services, token, args.Contains("--browser"));
    await app.StopAsync(token); return;
}
if (args.Contains("--commit-all-only") || args.Contains("--commit-all-real"))
{
    string? realModel = null;
    if (args.Contains("--commit-all-real"))
    {
        await app.Services.InitializeSessionManagementAsync(token);
        using var nativeHost = await app.Services.GetRequiredService<ModuleContracts.Sessions.Transport.ISessionTransport>().ConnectAsync(token);
        var selected = (await nativeHost.Client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("api/model/default", token))?["data"] ?? throw new Exception("No selected native model");
        realModel = selected["providerID"]!.GetValue<string>() + "/" + selected["id"]!.GetValue<string>();
    }
    await CommitAllChecks.RunAsync(output, root, worktree, projectId, http, commitAllAi, realModel, args.Contains("--browser"), token);
    await app.StopAsync(token); return;
}
if (args.Contains("--worktree-ai-only") || args.Contains("--worktree-ai-real"))
{
    string? realModel = null;
    if (args.Contains("--worktree-ai-real"))
    {
        await app.Services.InitializeSessionManagementAsync(token);
        using var nativeHost = await app.Services.GetRequiredService<ModuleContracts.Sessions.Transport.ISessionTransport>().ConnectAsync(token);
        var selected = (await nativeHost.Client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("api/model/default", token))?["data"] ?? throw new Exception("No selected native model");
        realModel = args.Contains("--model") ? args[Array.IndexOf(args, "--model") + 1]
            : selected["providerID"]!.GetValue<string>() + "/" + selected["id"]!.GetValue<string>();
    }
    await AiWorktreeChecks.RunAsync(output, root, projectId, http, worktreeAi, realModel, args.Contains("--browser"), token);
    await app.StopAsync(token); return;
}
if (!browserOnly)
{
    await ParentChangesChecks.RunAsync(output, app.Services.GetRequiredService<IGitParentDiffReader>(), app.Services.GetRequiredService<IGitWorktreeReader>(), token);
    await ParentCommentsChecks.RunAsync(output, http, app.Services, token);
    await LineRangeChecks.RunAsync(output, http, app.Services, token);
}
var changes = $"/api/plugins/git-changes/projects/{projectId}"; var commit = $"/api/plugins/git-commit/projects/{projectId}"; var trees = $"/api/plugins/git-worktrees/projects/{projectId}";
string committedHead;
if (browserOnly)
{
    // Fresh owned UI fixture with the same pre-browser state; do not rerun verified native/HTTP cases after harness restart.
    await File.WriteAllTextAsync(Path.Combine(worktree, "file.txt"), "value = 3\n", token);
    await Git(worktree, "add", "."); await Git(worktree, "commit", "-m", "browser fixture seed"); committedHead = await Git(worktree, "rev-parse", "HEAD");
    await File.WriteAllTextAsync(Path.Combine(worktree, "file.txt"), "value = 4\n", token);
}
else
{
var catalog = await Get("/api/plugins"); Check(catalog.GetProperty("plugins").GetArrayLength() == packageCount && catalog.GetProperty("errors").GetArrayLength() == 1, "Dynamic catalog changed packages or accepted incompatible ABI");
foreach (var id in new[] { "git-worktrees", "git-changes", "git-commit" }) using (var asset = await http.GetAsync($"/api/plugins/{id}/assets/ui/main.js", token)) Check(asset.IsSuccessStatusCode && asset.Content.Headers.ContentType?.MediaType == "text/javascript", "Plugin UI entry unavailable");
using (var traversal = await http.GetAsync("/api/plugins/git-commit/assets/%2e%2e%2fplugin.json", token)) Check(!traversal.IsSuccessStatusCode || traversal.Content.Headers.ContentType?.MediaType != "application/json", "Plugin path traversal exposed package metadata");
await File.WriteAllTextAsync(Path.Combine(worktree, "file.txt"), "value = 2\n", token);
var state = await State(); Check(Files(state,"unstaged").Length == 1 && Files(state,"staged").Length == 0, "Both groups must be independently observed");
using (var obsolete = await http.GetAsync(changes + "/parents", token)) Check(!obsolete.IsSuccessStatusCode || obsolete.Content.Headers.ContentType?.MediaType != "application/json", "Obsolete parent branch selector endpoint must not return a branch list");
var rootParent = await Get(changes + "/parent?directory=" + Uri.EscapeDataString(worktree));
Check(rootParent.GetProperty("state").GetString() == "Ready" && rootParent.GetProperty("baseRef").GetString() == "refs/heads/main" && rootParent.GetProperty("baseCommit").GetString() == initialHead, "Parent branch known from creation even before first feature commit");
var stageRequest = Move(state, "stage", "unstaged"); var stage = await Post(changes + "/index", stageRequest);
Check(stage.GetProperty("state").GetString() == "Completed" && await Git(worktree,"show",":file.txt") == "value = 2", "Stage did not update only index");
Check((await Post(changes + "/index", stageRequest)).GetRawText() == stage.GetRawText(), "Stage exact replay changed result");
await File.WriteAllTextAsync(Path.Combine(worktree,"file.txt"), "value = 3\n", token);
state = await State(); Check(Files(state,"staged").Length == 1 && Files(state,"unstaged").Length == 1, "Same physical file must be visible in both groups");
await Post(changes + "/index", Move(state,"unstage","staged"));
Check(await Git(worktree,"show",":file.txt") == "value = 1" && await File.ReadAllTextAsync(Path.Combine(worktree,"file.txt"),token) == "value = 3\n", "Unstage changed working files");
using (var stale = await http.PostAsJsonAsync(changes + "/index", stageRequest with { RequestId = Guid.NewGuid() }, token)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale index token accepted");
state = await State(); await Post(changes + "/index", Move(state,"stage","unstaged"));
await File.WriteAllTextAsync(Path.Combine(worktree,"file.txt"), "value = 4\n", token); state = await State();
var suggestion = await Post(commit + "/suggest", new { requestId = Guid.NewGuid(), directory = worktree, expectedToken = state.GetProperty("token").GetString(), model = "fixture/commit-message", variant = (string?)null });
Check(suggestion.GetProperty("proposalOnly").GetBoolean() && await Git(worktree,"rev-parse","HEAD") == initialHead && fakeAi.Calls == 1 && fakeAi.Context.Contains("value = 3") && !fakeAi.Context.Contains("value = 4"), "AI proposal committed, read unstaged or got wrong context");
var commitRequest = new { requestId = Guid.NewGuid(), directory = worktree, expectedToken = state.GetProperty("token").GetString(), message = "Изменить значение (человек отредактировал предложение)" };
var committed = await Post(commit + "/commit", commitRequest); Check(committed.GetProperty("state").GetString() == "Completed", committed.GetRawText());
committedHead = await Git(worktree,"rev-parse","HEAD");
var parent = await Get(changes + "/parent?directory=" + Uri.EscapeDataString(worktree));
Check(parent.GetProperty("comparison").GetString() == "Parent" && parent.GetProperty("baseRef").GetString() == "refs/heads/main" && parent.GetProperty("baseCommit").GetString() == initialHead && parent.GetProperty("headCommit").GetString() == committedHead && parent.GetProperty("parentDetection").GetString() == "ReflogCreation" && parent.GetProperty("files")[0].GetProperty("patch").GetString()!.Contains("+value = 4"), "Parent HTTP uses automatically detected branch merge-base plus working files");
Check(await Git(worktree,"show","HEAD:file.txt") == "value = 3" && await Git(worktree,"show",":file.txt") == "value = 3" && await File.ReadAllTextAsync(Path.Combine(worktree,"file.txt"),token) == "value = 4\n", "Commit staged-only contract broken");
await Post(commit + "/commit", commitRequest); Check(await Git(worktree,"rev-parse","HEAD") == committedHead && await Git(worktree,"rev-list","--count","HEAD") == "2", "Replay created a second commit");
state = await State(); await Post(changes + "/index", Move(state, "stage", "unstaged")); state = await State();
var hook = Path.Combine(root, ".git", "hooks", "pre-commit"); await File.WriteAllTextAsync(hook, "#!/bin/sh\nexit 1\n", token);
var rejectedCommit = new { requestId = Guid.NewGuid(), directory = worktree, expectedToken = state.GetProperty("token").GetString(), message = "Hook must reject this commit" };
try
{
    for (var attempt = 0; attempt < 2; attempt++)
    {
        using var rejected = await http.PostAsJsonAsync(commit + "/commit", rejectedCommit, token);
        Check(rejected.StatusCode == HttpStatusCode.Conflict && (await rejected.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("state").GetString() == "Unknown", "Hook was bypassed or failed request repeated");
        Check(await Git(worktree, "rev-parse", "HEAD") == committedHead, "Rejected hook still created a commit");
    }
}
finally { File.Delete(hook); }
state = await State(); await Post(changes + "/index", Move(state, "unstage", "staged"));
using (var foreign = new HttpRequestMessage(HttpMethod.Post, commit + "/commit") { Content = JsonContent.Create(commitRequest) }) { foreign.Headers.Add("Origin","https://foreign.example.invalid"); using var response = await http.SendAsync(foreign,token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin plugin mutation accepted"); }
var newBranch = "feature/created-through-plugin";
var created = await Post(trees + "/create", new { requestId = Guid.NewGuid(), mode = "new", branch = newBranch, directoryName = "created новая", startCommit = initialHead });
var createdDirectory = created.GetProperty("result").GetProperty("directory").GetString()!;
Check(await Git(createdDirectory,"rev-parse","HEAD") == initialHead && string.IsNullOrWhiteSpace(await Git(root,"for-each-ref","--format=%(upstream)","refs/heads/"+newBranch)), "New branch upstream/HEAD changed");
var existing = await Post(trees + "/create", new { requestId = Guid.NewGuid(), mode = "existing", branch = "feature/existing-free", directoryName = "existing", startCommit = initialHead });
var existingDirectory = existing.GetProperty("result").GetProperty("directory").GetString()!;
Check(await Git(existingDirectory,"symbolic-ref","--short","HEAD") == "feature/existing-free", "Existing branch not attached");
Check(await Git(existingDirectory,"rev-parse","--abbrev-ref","--symbolic-full-name","@{upstream}") == "main", "Existing tracking was not preserved");
using (var occupied = await http.PostAsJsonAsync(trees+"/create",new { requestId=Guid.NewGuid(),mode="existing",branch="feature/existing-free",directoryName="occupied",startCommit=initialHead },token)) Check(occupied.StatusCode == HttpStatusCode.Conflict,"Occupied branch accepted");
using (var main = await http.PostAsJsonAsync(trees+"/remove",new { requestId=Guid.NewGuid(),directory=root,expectedHead=initialHead,expectedBranch="main" },token)) Check(main.StatusCode == HttpStatusCode.Conflict && Directory.Exists(root),"Primary worktree removed");
await File.WriteAllTextAsync(Path.Combine(createdDirectory,"untracked.txt"),"keep me",token);
using (var dirty = await http.PostAsJsonAsync(trees+"/remove",new { requestId=Guid.NewGuid(),directory=createdDirectory,expectedHead=initialHead,expectedBranch=newBranch },token)) Check(dirty.StatusCode==HttpStatusCode.Conflict && File.Exists(Path.Combine(createdDirectory,"untracked.txt")),"Dirty worktree removed");
File.Delete(Path.Combine(createdDirectory,"untracked.txt"));
var removeRequest = new { requestId=Guid.NewGuid(),directory=createdDirectory,expectedHead=initialHead,expectedBranch=newBranch };
var removed = await Post(trees+"/remove",removeRequest);
Check(removed.GetProperty("state").GetString()=="Completed" && !Directory.Exists(createdDirectory) && await Git(root,"rev-parse","refs/heads/"+newBranch)==initialHead,"Remove lost branch or left directory");
await Git(root,"worktree","add","--",createdDirectory,newBranch);
await Post(trees+"/remove",removeRequest);
Check(Directory.Exists(createdDirectory),"Historical remove replay deleted a recreated native worktree");
// Ignored data must not disappear merely because ordinary status says clean.
await File.WriteAllTextAsync(Path.Combine(root,".git","info","exclude"),"ignored-build.txt\n",token);
await File.WriteAllTextAsync(Path.Combine(existingDirectory,"ignored-build.txt"),"keep ignored output",token);
using(var ignored=await http.PostAsJsonAsync(trees+"/remove",new {requestId=Guid.NewGuid(),directory=existingDirectory,expectedHead=initialHead,expectedBranch="feature/existing-free"},token))
    Check(ignored.StatusCode==HttpStatusCode.Conflict && File.Exists(Path.Combine(existingDirectory,"ignored-build.txt")),"Ignored file deleted");
File.Delete(Path.Combine(existingDirectory,"ignored-build.txt"));
await Git(root, "worktree", "lock", "--", existingDirectory);
using (var locked = await http.PostAsJsonAsync(trees+"/remove",new {requestId=Guid.NewGuid(),directory=existingDirectory,expectedHead=initialHead,expectedBranch="feature/existing-free"},token)) Check(locked.StatusCode == HttpStatusCode.Conflict && Directory.Exists(existingDirectory), "Locked worktree was removed");
await Git(root, "worktree", "unlock", "--", existingDirectory);
Guid ownerId;
await using(var scope=app.Services.CreateAsyncScope())
{
    var db=scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var definition=TodoGraph.Domain.Processes.Process.Create("Idle guard fixture","Do not run; persistence-only active owner."); definition.SetOpenCodeProfile("fixture/no-execution","No native work",null);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition,token);
    var owner=RepositoryWorkspace.Create(projectId,root,existingDirectory,RepositoryWorkspaceService.Scope(root,existingDirectory),"feature/existing-free"); ownerId=owner.Id;
    owner.StartProcess(definition); db.RepositoryWorkspaces.Add(owner); await db.SaveChangesAsync(token);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveForWorkContextAsync(owner.Id,owner.CurrentProcessRun!,token);
}
using(var active=await http.PostAsJsonAsync(trees+"/remove",new {requestId=Guid.NewGuid(),directory=existingDirectory,expectedHead=initialHead,expectedBranch="feature/existing-free"},token))
    Check(active.StatusCode==HttpStatusCode.Conflict && Directory.Exists(existingDirectory),"Active process worktree removed");
await using(var scope=app.Services.CreateAsyncScope())
{
    var repository=scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run=(await repository.GetForWorkContextAsync(ownerId,token))!;
    run.RequestStop(); run.RecordStopResult(null); await repository.SaveForWorkContextAsync(ownerId,run,token);
}
await Post(trees+"/remove",new {requestId=Guid.NewGuid(),directory=existingDirectory,expectedHead=initialHead,expectedBranch="feature/existing-free"});
var history=await Get($"/api/projects/{projectId}/git/workspace?directory="+Uri.EscapeDataString(existingDirectory));
Check(history.GetProperty("context").GetProperty("id").GetGuid()==ownerId && history.GetProperty("run").ValueKind==JsonValueKind.Object,"Removal lost saved workspace/process history");
Check(configBefore == await File.ReadAllTextAsync(Path.Combine(root,".git","config"),token),"Operations rewrote repository configuration/tracking");
var gitDirectory=(await Git(worktree,"rev-parse","--absolute-git-dir")).Trim();
var lockFile=Path.Combine(gitDirectory,"index.lock");
try
{
    using var foreignLock=new FileStream(lockFile,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    state=await State();
    using var blocked=await http.PostAsJsonAsync(changes+"/index",Move(state,"stage","unstaged"),token);
    Check(blocked.StatusCode==HttpStatusCode.Conflict && File.Exists(lockFile),"A foreign index.lock was ignored or deleted");
}
finally { if(File.Exists(lockFile)) File.Delete(lockFile); }
// Before first commit: stage and unstage must operate on the index, not delete working files.
var unborn=Path.Combine(output,"unborn"); Directory.CreateDirectory(unborn); await Git(unborn,"init","--initial-branch=main"); await Git(unborn,"config","user.name","Plugin fixture"); await Git(unborn,"config","user.email","fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(unborn,"new.txt"),"first commit\n",token); Guid unbornId;
await using(var scope=app.Services.CreateAsyncScope()) { var project=Project.Create("Unborn plugin fixture",unborn); unbornId=project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project,token); }
var unbornChanges=$"/api/plugins/git-changes/projects/{unbornId}"; var unbornCommit=$"/api/plugins/git-commit/projects/{unbornId}";
var unbornState=await Get(unbornChanges+"/state?directory="+Uri.EscapeDataString(unborn));
object UnbornMove(JsonElement observed,string action,string group) { var file=Files(observed,group).Single(); return new {requestId=Guid.NewGuid(),directory=unborn,expectedToken=observed.GetProperty("token").GetString(),action,fileId=file.GetProperty("id").GetString(),expectedVersion=file.GetProperty("version").Clone()}; }
await Post(unbornChanges+"/index",UnbornMove(unbornState,"stage","unstaged")); unbornState=await Get(unbornChanges+"/state?directory="+Uri.EscapeDataString(unborn));
await Post(unbornChanges+"/index",UnbornMove(unbornState,"unstage","staged"));
Check(await File.ReadAllTextAsync(Path.Combine(unborn,"new.txt"),token)=="first commit\n","Unborn unstage deleted source file");
unbornState=await Get(unbornChanges+"/state?directory="+Uri.EscapeDataString(unborn)); await Post(unbornChanges+"/index",UnbornMove(unbornState,"stage","unstaged"));
unbornState=await Get(unbornChanges+"/state?directory="+Uri.EscapeDataString(unborn)); await Post(unbornCommit+"/commit",new {requestId=Guid.NewGuid(),directory=unborn,expectedToken=unbornState.GetProperty("token").GetString(),message="Первый коммит через плагин"});
Check(await Git(unborn,"rev-list","--count","HEAD")=="1" && await Git(unborn,"show","HEAD:new.txt")=="first commit","Unborn commit failed or duplicated");
}
if (args.Contains("--browser") || browserOnly)
{
    var start = new ProcessStartInfo("node") { UseShellExecute=false }; foreach(var argument in new[]{"tests/PluginWorkflowSmoke/browser.mjs",app.Urls.Single(),projectId.ToString(),worktree,output,initialHead}) start.ArgumentList.Add(argument);
    using var browser=System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode==0,"Visible Chrome plugin workflow failed");
}
using (var disable = await http.PostAsJsonAsync("/api/plugins/git-commit/enabled", new { enabled = false }, token))
{
    var body = await disable.Content.ReadAsStringAsync(token);
    await File.WriteAllTextAsync(Path.Combine(output, "global-disable-response.json"), JsonSerializer.Serialize(new {
        status = (int)disable.StatusCode, body, sourceCatalog, packageRoot }), token);
    Check(disable.IsSuccessStatusCode, "Disable setting not persisted: HTTP " + (int)disable.StatusCode + " " + body);
}
Check((await Get("/api/plugins")).GetProperty("plugins").GetArrayLength() == packageCount, "Disable unexpectedly hot-unloaded endpoints");
await app.StopAsync(token);
await PluginLifecycleChecks.RunAsync(packageRoot, database, output, args.Contains("--browser") || browserOnly, token, packageCount, builder.Configuration, reviewImportReceipt);
await File.WriteAllTextAsync(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new { passed=true,projectId,worktree,packages=packageCount,dynamicLoading=true,browserOnly,ai="scripted text provider; production native adapter verified separately",committedHead,initialHead }),token);
Console.WriteLine((browserOnly ? "PASS resumed UI/lifecycle: fresh isolated fixture; previously passed native/HTTP cases were not rerun. " : "PASS dynamic plugin host + native Git/HTTP: four separate DLL/UI packages, ABI rejection, same-file staged+unstaged, stage/unstage, proposal without commit, staged-only commit/replay, create new/existing, occupied/main/dirty guards, branch/history/config preservation. ")+output);

async Task<JsonElement> Get(string path) { using var response=await http.GetAsync(path,token); var text=await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode,text); return JsonDocument.Parse(text).RootElement.Clone(); }
async Task<JsonElement> Post(string path,object body) { using var response=await http.PostAsJsonAsync(path,body,token); var text=await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode,path+": "+response.StatusCode+" "+text); return JsonDocument.Parse(text).RootElement.Clone(); }
async Task<JsonElement> State() => await Get(changes+"/state?directory="+Uri.EscapeDataString(worktree));
static JsonElement[] Files(JsonElement state,string group) => state.GetProperty(group).GetProperty("files").EnumerateArray().ToArray();
MoveRequest Move(JsonElement state,string action,string group) { var file=Files(state,group).Single(); return new(Guid.NewGuid(),worktree,state.GetProperty("token").GetString()!,action,file.GetProperty("id").GetString()!,file.GetProperty("version").Clone()); }
static void Check(bool value,string message) { if(!value) throw new Exception(message); }
static async Task<string> Git(string path,params string[] args) { var start=new ProcessStartInfo("git") { WorkingDirectory=path,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true }; foreach(var arg in args) start.ArgumentList.Add(arg); using var process=System.Diagnostics.Process.Start(start)!; var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if(process.ExitCode!=0) throw new Exception(string.Join(' ',args)+": "+await error); return (await output).Trim(); }
public sealed record MoveRequest(Guid RequestId,string Directory,string ExpectedToken,string Action,string FileId,JsonElement ExpectedVersion);
public sealed class TextFixture : IPluginTextAgent
{ public int Calls; public string Context=""; public Task<string> SuggestAsync(Guid requestId,string directory,string model,string? variant,string context,string stateDirectory,CancellationToken token) { Calls++; Context=context; return Task.FromResult("Изменить значение из staged"); } }
