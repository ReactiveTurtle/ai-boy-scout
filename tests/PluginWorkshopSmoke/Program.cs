using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using ModuleContracts.Sessions.Transport;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Contains("--security")) { await WorkshopSecurity.RunAsync(); return; }
if (args.Contains("--discovery-tools")) { await WorkshopDiscoverySmoke.RunAsync(); return; }
if (args.Contains("--verification")) { await WorkshopVerificationSmoke.RunAsync(); return; }
if (args.Contains("--isolated-verification")) { await WorkshopIsolatedVerificationSmoke.RunAsync(); return; }
if (args.Contains("--assignment-guard-verification")) { await WorkshopAssignmentGuardVerificationSmoke.RunAsync(); return; }
if (args.Contains("--public-read-verification")) { await WorkshopIsolatedVerificationSmoke.RunAsync(publicRead: true); return; }
if (args.Contains("--partial-verification")) { await WorkshopVerificationSmoke.RunPartialAsync(); return; }
if (args.Contains("--host-wait")) { await WorkshopVerificationSmoke.RunHostWaitAsync(); return; }
if (args.Contains("--journal")) { await WorkshopJournalSmoke.RunAsync(); return; }
if (args.Contains("--text-client")) { await WorkshopTextClientSmoke.RunAsync(); return; }
if (args.Contains("--continuous-native")) { await WorkshopNative.RunAsync(continuous: true); return; }
if (args.Contains("--native")) { await WorkshopNative.RunAsync(); return; }
if (args.Contains("--read-native")) { await WorkshopNative.RunAsync(readPermissions: true); return; }
if (args.Length == 2 && args[0] == "--read-native-evidence") { await WorkshopReadNative.VerifySavedEvidenceAsync(args[1]); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "plugin-workshop", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var root = Path.Combine(output, "основная копия"); Directory.CreateDirectory(root);
var todoGraphRoot = Path.Combine(output, "todograph-source"); Directory.CreateDirectory(todoGraphRoot);
await GitAt(todoGraphRoot, "init", "--initial-branch=main"); await GitAt(todoGraphRoot, "config", "user.name", "TodoGraph fixture"); await GitAt(todoGraphRoot, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(todoGraphRoot, "README.md"), "Owned TodoGraph source fixture\n", token);
await GitAt(todoGraphRoot, "add", "."); await GitAt(todoGraphRoot, "commit", "-m", "platform baseline");
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Workshop fixture"); await Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "baseline\n", token); await Git("add", "."); await Git("commit", "-m", "fixture baseline");
await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "UNFINISHED USER WORK\n", token);
var head = await Git("rev-parse", "HEAD"); var index = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token); var refs = await Git("show-ref"); var trees = await Git("worktree", "list", "--porcelain");
var backend = new Backend(); var readPermissions = new ControlledReadPermissions(); var executor = new WorkshopExecutor { ReadPermissions = readPermissions }; var native = DispatchProxy.Create<IOpenCodeSessionClient, NativeWire>();
var setupRequests = new ControlledSetupRequests();
var integrationRequests = new IntegrationRequests();
var inventory = new InventoryCounter();
Guid projectId, foreign, workshopId, discussionId; long assignmentId;
string pinnedAutonomyContext = "";
string orphanedJournal;
WorkshopVerificationReport orphanedReport;
var packages = Path.Combine(output, "no-workshop-plugin"); Directory.CreateDirectory(packages);
await using (var app = Build())
{
    await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
        var project = Project.Create("Репозиторий владельца плагина", root); projectId = project.Id;
        executor.PreferredProjectId = projectId;
        var other = Project.Create("Другой проект", root); foreign = other.Id;
        var repository = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); await repository.AddAsync(project, token); await repository.AddAsync(other, token);
        if (!args.Contains("--images")) await repository.AddAsync(Project.Create("Недоступный репозиторий", Path.Combine(output, "missing-repository")), token);
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    if (args.Contains("--history-storage")) {
        var playwright = args.Contains("--history-storage-browser") ? args[Array.IndexOf(args, "--playwright-module") + 1] : null;
        await WorkshopHistoryStorageSmoke.RunAsync(app, http, output, root, projectId, foreign, Build, playwright, token); return;
    }
    if (args.Contains("--images")) {
        var playwright = args.Contains("--images-browser") ? args[Array.IndexOf(args, "--playwright-module") + 1] : null;
        await WorkshopImagesSmoke.RunAsync(app, http, output, executor, foreign, Build, Run, playwright, token); return;
    }
    if (args.Contains("--conversation-history")) {
        var playwright = args.Contains("--conversation-history-browser") ? args[Array.IndexOf(args, "--playwright-module") + 1] : null;
        await WorkshopConversationSmoke.RunAsync(app, http, output, executor, backend, Build, Run, playwright, token); return;
    }
    if (args.Contains("--deployment")) {
        var playwright = args.Contains("--deployment-browser") ? args[Array.IndexOf(args, "--playwright-module") + 1] : null;
        await WorkshopDeploymentSmoke.RunAsync(app, http, output, executor, backend, readPermissions, Build, Run, playwright, token); return;
    }
    var api = $"/api/workshop/projects/{projectId}/chats";
    var catalogue = await Get(http, "/api/workshop/chats");
    Check(catalogue["owners"]!.AsArray().Single(owner => owner!["id"]!.GetValue<string>() == "todograph")!["projectId"] is null, "Reading the global catalogue never registers a synthetic platform project");
    Check(catalogue["owners"]!.AsArray().Any(owner => owner!["error"] is not null), "An unavailable repository is explicit and does not hide other owners");
    Check(inventory.Reads == 0, "Global catalogue never runs full Git worktree status");
    var platformRequest = new { requestId = Guid.NewGuid() };
    var platformChat = await Post(http, "/api/workshop/todograph/chats", platformRequest);
    var platformProject = platformChat["projectId"]!.GetValue<Guid>();
    Check(platformChat["directory"]!.GetValue<string>() == todoGraphRoot && platformProject != projectId, "TodoGraph has its exact configured source checkout, not the selected project or installed app");
    Check((await Post(http, "/api/workshop/todograph/chats", platformRequest))["projectId"]!.GetValue<Guid>() == platformProject, "Explicit TodoGraph create reuses source registration and original chat ID");
    var otherChat = await Post(http, $"/api/workshop/projects/{foreign}/chats", new { requestId = Guid.NewGuid() });
    var initial = await Get(http, api); Check(initial["items"]!.AsArray().Count == 0 && backend.Sessions.Count == 0, "Read does not create a chat, files or fake task");
    var request = new { requestId = Guid.NewGuid(), target = "Project", mode = "New", pluginPath = "plugins/notes", pluginId = "notes-example", name = "Заметки к проекту", description = "Сохраняет заметки выбранного проекта; без автоматических изменений кода." };
    var created = await Post(http, api + "/legacy", request); workshopId = created["id"]!.GetValue<Guid>();
    Check((await Post(http, api + "/legacy", request))["id"]!.GetValue<Guid>() == workshopId && backend.Sessions.Count == 0 && !Directory.Exists(Path.Combine(root, "plugins")), "Legacy metadata/history is preserved, create does not execute or create source files");
    await Reject(http, api + "/legacy", request with { name = "Changed input" }, HttpStatusCode.Conflict);
    foreach (var path in new[] { "../outside", "C:/outside", ".git/hooks/new", "plugins/../../outside" }) await Reject(http, api + "/legacy", request with { requestId = Guid.NewGuid(), pluginPath = path }, HttpStatusCode.BadRequest);
    using (var cross = new HttpRequestMessage(HttpMethod.Post, api) { Content = JsonContent.Create(new { requestId = Guid.NewGuid() }) })
    { cross.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(cross, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Origin guard retained"); }
    var pathApi = api + "/" + workshopId;
    using (var response = await http.GetAsync($"/api/workshop/projects/{foreign}/chats/{workshopId}", token)) Check(response.StatusCode == HttpStatusCode.NotFound, "Another project cannot read workshop by guessing its ID");
    var input = new { requestId = Guid.NewGuid(), text = "Создай минимальный пакет заметок по описанию и сохрани пользовательскую работу.", model = "fixture/model", variant = "careful" };
    var queued = await Post(http, pathApi + "/messages", input); assignmentId = queued["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    Check((await Post(http, pathApi + "/messages", input))["turns"]![0]!["execution"]!["id"]!.GetValue<long>() == assignmentId, "Lost response replay reuses the same host assignment");
    await Reject(http, pathApi + "/messages", input with { text = "Другая работа" }, HttpStatusCode.Conflict);
    await Reject(http, pathApi + "/messages", input with { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    // Preserve a pre-migration queued receipt: the host must validate its exact saved intent without loading the retired plugin.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == assignmentId, token);
        var source = await db.TaskSupplements.SingleAsync(item => item.Id == row.SourceSupplementId, token);
        Check(source.Source == "WorkshopChat", "Native path has distinct direct-chat provenance, not a fabricated TaskChat or PluginAction");
        source.Source = "PluginAction"; source.DecisionAction = "PluginAction";
        // The legacy origin is compatible with a newly bounded authoring contract; unbounded old inputs are never replayed.
        var context = JsonNode.Parse(row.ContextJson!)!; context["userAction"]!["source"] = "PluginAction"; row.ContextJson = context.ToJsonString();
        await db.SaveChangesAsync(token);
    }
    readPermissions.Ready = false;
    await Run(app, assignmentId);
    var waitingForChannel = (await Get(http, pathApi))["turns"]![0]!["execution"]!;
    Check(waitingForChannel["status"]!.GetValue<string>() == "Queued" && executor.Sends == 0 && backend.Sessions.Count == 1, "Unavailable AInbox preserves original queued intent without sending a prompt or creating an extra request");
    var waitingRevision = waitingForChannel["revision"]!.GetValue<int>();
    await Run(app, assignmentId);
    Check((await Get(http, pathApi))["turns"]![0]!["execution"]!["revision"]!.GetValue<int>() == waitingRevision && backend.Sessions.Count == 1, "Waiting retries do not churn revisions or recreate native sessions");
    readPermissions.Ready = true;
    await Run(app, assignmentId);
    var view = await Get(http, pathApi); Check(view["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Completed", "Existing host worker returns linked report");
    var orphanedCheckId = Guid.NewGuid();
    await using (var orphanedScope = app.Services.CreateAsyncScope())
        orphanedJournal = WorkshopVerification.Journal(orphanedScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), workshopId, input.requestId);
    Directory.CreateDirectory(Path.Combine(orphanedJournal, "checks"));
    var orphanedPath = Path.Combine(orphanedJournal, "checks", orphanedCheckId.ToString("N") + "-view.json");
    orphanedReport = new WorkshopVerificationReport(orphanedCheckId, "fixture", "Историческая проверка", "ABC", "Waiting", "Публикуем адресный запрос настройки", [], [], "", 123) { SetupMessage = "Сохранённый исходный запрос." };
    await File.WriteAllTextAsync(orphanedPath, JsonSerializer.Serialize(orphanedReport, WorkshopVerification.Json), token);
    var orphanedView = (await Get(http, pathApi))["turns"]![0]!["checks"]![0]!;
    Check(orphanedView["status"]!.GetValue<string>() == "Unknown" && orphanedView["message"]!.GetValue<string>().Contains("AInbox №123") && orphanedView["setupMessage"]!.GetValue<string>().Contains(orphanedReport.SetupMessage), "A terminal executor cannot leave an actionable Waiting/Publishing projection; original addressed request remains visible");
    Check(WorkshopVerification.Reports(orphanedJournal).Single().Status == "Waiting", "Read projection never rewrites the historical check receipt");
    Check(orphanedView["canCloseSetup"]!.GetValue<bool>(), "A terminal stale setup has an explicit recovery action, not a dead end");
    var staleSetupPath = pathApi + "/setup/" + orphanedCheckId;
    setupRequests.Seed(new(123, "foreign-check", "pending", null));
    await Reject(http, staleSetupPath, new { assignmentId, decision = "close-stale" }, HttpStatusCode.Conflict);
    Check(setupRequests.Cancellations == 0, "Foreign AInbox identity cannot be closed");
    setupRequests.Seed(new(123, "workshop-check-" + orphanedCheckId.ToString("N"), "pending", null));
    await Post(http, staleSetupPath, new { assignmentId, decision = "close-stale" });
    await Post(http, staleSetupPath, new { assignmentId, decision = "close-stale" });
    var closedSetup = (await Get(http, pathApi))["turns"]![0]!["checks"]![0]!;
    Check(closedSetup["status"]!.GetValue<string>() == "Blocked" && closedSetup["message"]!.GetValue<string>().Contains("Сверка завершена") && !closedSetup["canCloseSetup"]!.GetValue<bool>() && setupRequests.Cancellations == 1 && setupRequests.Replies == 0, "Stale close/replay confirms the same AInbox cancellation without replying/restarting or an eternal Unknown");
    Check(WorkshopVerification.Reports(orphanedJournal).Single().Status == "Waiting", "Recovery stores a separate observation; original unknown execution receipt is untouched");
    File.Move(orphanedPath, Path.Combine(output, "historical-waiting-view.json"));
    Check(executor.Sends == 1 && executor.Contract.Contains("plugin_catalog") && executor.Contract.Contains("All ordinary tools are denied") && executor.Contract.Contains("honest descriptions"), "Bounded pre-work contract is actually passed to the executor");
    Check(executor.AutonomyContextChecks == 1, "Plugin autonomy guidance is checked in the actual pre-work executor context before any edits");
    var verifyDescription = WorkshopClientMcp.Catalog()["tools"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == "plugin_verify")!["description"]!.GetValue<string>();
    Check(verifyDescription.Contains("Simple runtimeMode=isolated-v1 without dependencies/exports") && verifyDescription.Contains("six collected generations") &&
        verifyDescription.Contains("fixed framework System.Text.Json source generator") && verifyDescription.Contains("author-supplied analyzers/generators remain denied"), "Actual client-MCP descriptor hides the bounded isolated/compiler boundary");
    Check(verifyDescription.Contains("assignment-guard-v1") && verifyDescription.Contains("at least one Allowed and Rejected per phase") && verifyDescription.Contains("Other exports/dependencies or missing guard profile remain compile-only Partial/Blocked"), "Actual client-MCP descriptor hides the dedicated guard profile or uncovered capability boundary");
    Check(backend.Sessions.Values.Single()["permissions"]!.AsArray().Single()!["effect"]!.GetValue<string>() == "deny" && backend.Sessions.Values.Single()["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Workshop starts deny-all with native creation provenance");
    Check((await Get(http, pathApi + "/changes"))["repositories"]![0]!["unstaged"]!["files"]!.AsArray().Any(item => item!["path"]!.GetValue<string>().EndsWith("README.md")), "Real Git Diff sees newly created fixture files");
    var change = new { requestId = Guid.NewGuid() };
    discussionId = change.requestId;
    Check((await Post(http, api, change))["title"]!.GetValue<string>() == "Новый чат", "New chat requires no choice of New/Change, ID, source path or package name");
    var next = input with { requestId = Guid.NewGuid(), text = "Уточни ограничения без установки" };
    var second = await Post(http, pathApi + "/messages", next); var job = second["turns"]!.AsArray().Last()!["execution"]!;
    var control = new { requestId = Guid.NewGuid(), assignmentId = job["id"]!.GetValue<long>(), action = "stop", expectedRevision = job["revision"]!.GetValue<int>() };
    await Post(http, pathApi + "/control", control); await Post(http, pathApi + "/control", control); await Run(app, control.assignmentId);
    Check(executor.Sends == 1 && (await Get(http, pathApi))["turns"]!.AsArray().Last()!["execution"]!["status"]!.GetValue<string>() == "Cancelled", "Stop/replay cannot dispatch cancelled assignment");
    var rejectionCase = await Post(http, api, new { requestId = Guid.NewGuid() });
    var rejectionPath = api + "/" + rejectionCase["id"]!.GetValue<Guid>();
    var invalidModel = input with { requestId = Guid.NewGuid(), model = "fixture/missing" };
    var rejected = await Post(http, rejectionPath + "/messages", invalidModel);
    Check(rejected["turns"]![0]!["execution"] is null && rejected["turns"]![0]!["rejection"] is not null && !rejected["sendingUnconfirmed"]!.GetValue<bool>(), "Known model rejection is not an invented executor or unknown dispatch");
    Check((await Post(http, rejectionPath + "/messages", invalidModel))["turns"]!.AsArray().Count == 1 && executor.Sends == 1, "Rejected replay does not submit a native input");
    var corrected = await Post(http, rejectionPath + "/messages", input with { requestId = Guid.NewGuid() });
    var correctedJob = corrected["turns"]![1]!["execution"]!;
    Check(correctedJob["status"]!.GetValue<string>() == "Queued", "Corrected explicit input can proceed after a known rejection");
    await Post(http, rejectionPath + "/control", new { requestId = Guid.NewGuid(), assignmentId = correctedJob["id"]!.GetValue<long>(), action = "stop", expectedRevision = correctedJob["revision"]!.GetValue<int>() });
    var inventoryBefore = inventory.Reads; inventory.RejectReads = true;
    var watch = Stopwatch.StartNew(); var allChats = await Get(http, "/api/workshop/chats"); watch.Stop();
    Check(allChats["items"]!.AsArray().Count == 5 && allChats["items"]!.AsArray().Any(chat => chat!["projectId"]!.GetValue<Guid>() == platformProject), "Global list includes chats from TodoGraph and both projects without a project selection");
    Check(allChats["items"]!.AsArray().All(chat => !chat!.AsObject().ContainsKey("ownerIds")), "Chat DTO has no project ownership; selected source repositories remain internal execution/Diff details");
    await Get(http, pathApi); await Get(http, api);
    Check(inventory.Reads == inventoryBefore, "List and full saved transcript do not call execution inventory guards, including legacy receipts");
    await Reject(http, api, new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    inventory.RejectReads = false;
    await File.WriteAllTextAsync(Path.Combine(output, "catalog-performance.json"), JsonSerializer.Serialize(new { milliseconds = watch.ElapsedMilliseconds, chats = 5, fullInventoryCalls = inventory.Reads - inventoryBefore }), token);
    var platformApi = $"/api/workshop/projects/{platformProject}/chats/{platformChat["id"]!.GetValue<Guid>()}";
    var platformTurn = await Post(http, platformApi + "/messages", input with { requestId = Guid.NewGuid(), text = "Обсудим плагины самого TodoGraph без изменения файлов" });
    var platformAssignment = platformTurn["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    await Run(app, platformAssignment);
    Check(executor.Context.Contains("\"id\":\"todograph\"") && executor.Context.Contains(todoGraphRoot.Replace("\\", "\\\\")) && executor.Context.Contains("docs/todograph-plugins.md"), "Actual executor receives TodoGraph ownership, fixed source and authoring docs before work");
    var uiGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["pluginUi"]!.GetValue<string>();
    Check(JsonNode.Parse(executor.Context)!["approvedContext"]!["pluginConcurrency"]!.GetValue<string>() == WorkshopPluginDiscovery.ConcurrencyGuide,
        "Actual fresh executor context receives owner-wide bounded concurrency and incremental publication rules before work");
    var integrationGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["sourceBuildIntegration"]!.GetValue<string>();
    Check(integrationGuide.Contains(".csproj LAST") && integrationGuide.Contains("addressed AInbox consent") && integrationGuide.Contains("separate repair request/consent") && integrationGuide.Contains("does not rewrite older intents"),
        "Actual pre-work context must expose source enrollment, exact consent, repair and unchanged recovery permissions before use");
    var remarksGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["remarksUi"]!.GetValue<string>();
    Check(remarksGuide.Contains("worktree.remarks") && remarksGuide.Contains("readRemarks") && remarksGuide.Contains("pluginremarkschange") &&
        remarksGuide.Contains("closedLocally") && remarksGuide.Contains("permissions") && remarksGuide.Contains("ContributionSlotController") &&
        remarksGuide.Contains("contributionSlots") && remarksGuide.Contains("ascending priority") && remarksGuide.Contains("Optional sources need no mandatory lifecycle dependency") &&
        remarksGuide.Contains("No plugin-ID/name branches"),
        "Actual pre-use context exposes dynamic plugin-owned source discovery, public protocol and priority-only ordering without granting actions or bypasses");
    var aiGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["aiProfiles"]!.GetValue<string>();
    Check(aiGuide.Contains("IProjectAiDefaults.ReadAsync") && aiGuide.Contains("IPluginAiProfiles.ReadAsync/WriteAsync") && aiGuide.Contains("profile:null") &&
        aiGuide.Contains("Recovery replays the original pinned") && aiGuide.Contains("Never write on load") && aiGuide.Contains("not authorization"),
        "Actual pre-work executor context contains shared project AI defaults, plugin-owned overrides, reset and unchanged authorization/recovery constraints");
    Check(uiGuide.Contains("plugin.settings") && uiGuide.Contains("selected package") && uiGuide.Contains("empty projectId") && uiGuide.Contains("grants no project access") && uiGuide.Contains("must not perform writes"), "Embedded settings SDK reaches the executor before work without granting mutation permissions");
    Check(uiGuide.Contains("worktree.tab") && uiGuide.Contains("required title") && uiGuide.Contains("active=false") && uiGuide.Contains("plugintabstatus") && uiGuide.Contains("never permissions"),
        "Actual pre-work executor context must explain plugin-owned tabs, status/secret lifecycle and unchanged permission boundaries");
    // Surviving native submission is observed after restart; the author contract must still match.
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == assignmentId, token);
        pinnedAutonomyContext = row.ContextJson!;
        Check(JsonNode.Parse(pinnedAutonomyContext)!["approvedContext"]!["pluginAutonomy"]!.GetValue<string>().Contains("Prefer autonomous plugins"), "Autonomy guidance is pinned in the durable intent before restart");
        row.State = "Running"; row.ResultJson = null; await db.SaveChangesAsync(token);
    }
    await app.StopAsync(token);
}
await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var api = $"/api/workshop/projects/{projectId}/chats"; await Run(app, assignmentId);
    Check(executor.Sends == 2 && (await Get(http, api + "/" + workshopId))["turns"]![0]!["execution"]!["result"] is not null, "Restart reads original report with no second native submission");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var savedContext = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments
            .Where(item => item.Id == assignmentId).Select(item => item.ContextJson).SingleAsync(token);
        Check(savedContext == pinnedAutonomyContext, "Recovery preserves the original pinned autonomy context without rewriting intent or resubmitting a prompt");
        Check(JsonNode.Parse(savedContext!)!["approvedContext"]!["pluginConcurrency"]!.GetValue<string>() == WorkshopPluginDiscovery.ConcurrencyGuide,
            "Durable continuation/recovery preserves the original bounded concurrency guidance without new tools or permissions");
    }
    Check((await Get(http, "/api/plugins"))["plugins"]!.AsArray().Count == 0, "Native workshop does not depend on loading any workshop plugin DLL");
    using (var response = await http.GetAsync($"/api/plugins/plugin-workshop/projects/{projectId}/workshops", token)) Check(response.StatusCode == HttpStatusCode.NotFound, "Retired plugin route is not a second active implementation");
    Check((await Get(http, api))["items"]!.AsArray().Count == 3, "Legacy and new native chat history survive restart");
    Check(WorkshopGuard.ScopedInstructions.Contains("plugin_catalog FIRST") && WorkshopGuard.ScopedInstructions.Contains("Several plugins/owners") && WorkshopGuard.ScopedInstructions.Contains("Discussion/questions are not instructions to edit files"), "Actual authoring contract is chat-first, automatic and host-scoped");
    var filesBeforeDiscussion = await Git("status", "--porcelain");
    var discussion = await Post(http, api + "/" + discussionId + "/messages", new { requestId = Guid.NewGuid(), text = "Обсудим идею без изменения файлов", model = "fixture/model", variant = "careful" });
    await Run(app, discussion["turns"]![0]!["execution"]!["id"]!.GetValue<long>());
    Check(filesBeforeDiscussion == await Git("status", "--porcelain") && executor.Contract.Contains("plugin_catalog FIRST"), "Discussion returns a chat answer with actual new contract and no filesystem edits");
    // Reproduce an actual old queued intent, not merely a legacy origin carrying the new bounded context.
    var oldId = discussion["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    var chatsBeforeOld = backend.Sessions.Count; var sendsBeforeOld = executor.Sends;
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == oldId, token);
        var source = await db.TaskSupplements.SingleAsync(item => item.Id == row.SourceSupplementId, token);
        var approved = JsonNode.Parse(source.ContextJson!)!; approved["context"]!.AsObject().Remove("authoring");
        source.ContextJson = approved.ToJsonString(); source.Source = "PluginAction"; source.DecisionAction = "PluginAction";
        var context = JsonNode.Parse(row.ContextJson!)!; context["approvedContext"]!.AsObject().Remove("authoring"); context["userAction"]!["source"] = "PluginAction";
        row.ContextJson = context.ToJsonString(); row.Contract = WorkshopGuard.LegacyInstructions;
        row.State = "Queued"; row.SubmissionStarted = false; row.ChatCreationStarted = false; row.ExecutorChatId = null; row.ResultJson = null;
        var file = Path.Combine(output, "workshop-chats", projectId.ToString("N"), discussionId.ToString("N") + ".json");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!;
        saved["turns"]![0]!["assignment"] = approved.DeepClone(); await File.WriteAllTextAsync(file, saved.ToJsonString(), token);
        await db.SaveChangesAsync(token);
    }
    await Run(app, oldId);
    Check(backend.Sessions.Count == chatsBeforeOld && executor.Sends == sendsBeforeOld &&
        (await Get(http, api + "/" + discussionId))["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Cancelled",
        "Unbounded legacy intent stays readable but cannot create an inherited-permissions session or send after recovery");
    var continuous = await Post(http, api, new { requestId = Guid.NewGuid() });
    var continuousPath = api + "/" + continuous["id"]!.GetValue<Guid>();
    var continuousInput = new { requestId = Guid.NewGuid(), text = "Проверь непрерывность разработки без новых сообщений.", model = "fixture/model", variant = "careful" };
    var continuousView = await Post(http, continuousPath + "/messages", continuousInput);
    var continuousId = continuousView["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    var beforeContinuous = executor.Sends; executor.LoseContinuousReply = true;
    await Run(app, continuousId);
    Check(executor.Sends == beforeContinuous + 2, "Continue immediately advances the same assignment without another user input");
    var pausedContinuous = await Get(http, continuousPath);
    Check(pausedContinuous["turns"]![0]!["execution"]!["result"]!["continuation"] is null && pausedContinuous["turns"]![0]!["execution"]!["result"]!["outcome"]!.GetValue<string>() == "Continue", "Read-only chat projection accepts host progress without leaking its durable cursor or relaxing model result validation");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == continuousId, token);
        Check(row.State == "Blocked" && JsonNode.Parse(row.ResultJson!)!["continuation"]!["submitted"]!.GetValue<bool>(), "Lost continuation reply preserves its durable submission fence");
        row.State = "Running"; await db.SaveChangesAsync(token); // Owned recovery fixture: original native answer exists.
    }
    await Run(app, continuousId);
    var finishedContinuous = await Get(http, continuousPath);
    Check(executor.Sends == beforeContinuous + 3 && finishedContinuous["turns"]!.AsArray().Count == 1 && finishedContinuous["chat"]!["status"]!.GetValue<string>() == "Completed", "Recovery observes the prior continuation, rejects premature Completed after FAIL, fixes and verifies without another user message or resubmission");
    Check(finishedContinuous["turns"]![0]!["checks"]!.AsArray().Select(check => check!["status"]!.GetValue<string>()).Order().SequenceEqual(new[] { "Failed", "Passed" }), "Actual host report DTO carries failed/passed controlled checks, not only model evidence");
    Check(executor.Contract.Contains("plugin_verify") && executor.Contract.Contains("Continue") && executor.Contract.Contains("NOT a stopping point"), "Actual executor instructions teach verification, continuity and intermediate-result handling");
    Check(executor.Contract.Contains("todograph:ui/sdk.mjs") && executor.Contract.Contains("todograph:tokens") && executor.Contract.Contains("standard UI builder") && executor.Contract.Contains("Native build/run"), "Actual pre-work/recovery contract exposes supported read-only build SDK without granting arbitrary execution");
    Check(executor.AutonomyContextChecks == executor.Sends, "Every actual initial/continuation/recovery prompt receives pinned autonomy guidance without changing the guard or tool permissions");
    if (args.Contains("--autonomy-only"))
    {
        await File.WriteAllTextAsync(Path.Combine(output, "autonomy-result.json"), JsonSerializer.Serialize(new { passed = true,
            actualInitialContinuationRecovery = true, pinnedContextChecks = executor.AutonomyContextChecks, executor.Sends,
            packagePublicationGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["pluginAutonomy"]!.GetValue<string>(),
            productionChanges = false, fullWorkshopRegression = false }), token);
        Console.WriteLine("PASS targeted actual pre-work/continuation/recovery autonomy and host/package publication guidance. Not a full workshop suite: " + output);
        return;
    }
    foreach (var hostBlock in new[] { false, true })
    {
        var hostChat = await Post(http, api, new { requestId = Guid.NewGuid() });
        var hostPath = api + "/" + hostChat["id"]!.GetValue<Guid>();
        var hostQueued = await Post(http, hostPath + "/messages", new { requestId = Guid.NewGuid(), text = hostBlock ? "Проверь host-ожидание с блокером." : "Проверь host-ожидание без новых сообщений.", model = "fixture/model", variant = "careful" });
        var beforeHost = executor.Sends;
        await Run(app, hostQueued["turns"]![0]!["execution"]!["id"]!.GetValue<long>());
        var hostView = await Get(http, hostPath);
        Check(hostView["turns"]!.AsArray().Count == 1 && hostView["chat"]!["status"]!.GetValue<string>() == (hostBlock ? "Blocked" : "Completed"), "Host-owned async verification preserves one user turn and the true terminal result");
        Check(executor.Sends == beforeHost + (hostBlock ? 1 : 3), "Host waits without model polling, fixes Failed, and stops on a concrete blocker without a report-only prompt");
        Check(hostView["turns"]![0]!["checks"]!.AsArray().Count == (hostBlock ? 1 : 2), "No duplicate queued verification or fabricated user continuation");
    }
    var hostStopChat = await Post(http, api, new { requestId = Guid.NewGuid() });
    var hostStopPath = api + "/" + hostStopChat["id"]!.GetValue<Guid>();
    var hostStopQueued = await Post(http, hostStopPath + "/messages", new { requestId = Guid.NewGuid(), text = "Проверь host-ожидание без новых сообщений.", model = "fixture/model", variant = "careful" });
    var hostStopId = hostStopQueued["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    var beforeHostStop = executor.Sends; var hostStopWork = Run(app, hostStopId); JsonObject hostStopView;
    do { await Task.Delay(25, token); hostStopView = await Get(http, hostStopPath); } while (!hostStopView["turns"]![0]!["checks"]!.AsArray().Any(check => check!["status"]!.GetValue<string>() == "Running"));
    await Post(http, hostStopPath + "/control", new { requestId = Guid.NewGuid(), assignmentId = hostStopId, action = "stop", expectedRevision = hostStopView["turns"]![0]!["execution"]!["revision"]!.GetValue<int>() });
    await hostStopWork;
    Check(executor.Sends == beforeHostStop + 1 && (await Get(http, hostStopPath))["chat"]!["status"]!.GetValue<string>() == "Cancelled", "Stop during host wait cancels/drains the owned runner without another model prompt");
    var setupChat = await Post(http, api, new { requestId = Guid.NewGuid() });
    var setupPath = api + "/" + setupChat["id"]!.GetValue<Guid>();
    var setupView = await Post(http, setupPath + "/messages", new { requestId = Guid.NewGuid(), text = "Запроси настройку проверки.", model = "fixture/model", variant = (string?)null });
    var setupAssignment = setupView["turns"]![0]!["execution"]!["id"]!.GetValue<long>();
    var setupWork = Run(app, setupAssignment); JsonNode? waitingSetup;
    do { await Task.Delay(100, token); setupView = await Get(http, setupPath); waitingSetup = setupView["turns"]![0]!["checks"]!.AsArray().SingleOrDefault(check => check!["status"]!.GetValue<string>() == "Waiting"); } while (waitingSetup is null);
    var setupCheckId = waitingSetup["requestId"]!.GetValue<Guid>(); var setupEndpoint = setupPath + "/setup/" + setupCheckId;
    Check((await Get(http, setupEndpoint))["status"]!.GetValue<string>() == "pending", "Local setup UI reads the original addressed AInbox request");
    var beforeActiveClose = setupRequests.Cancellations;
    await Reject(http, setupEndpoint, new { assignmentId = setupAssignment, decision = "close-stale" }, HttpStatusCode.Conflict);
    Check(setupRequests.Cancellations == beforeActiveClose, "A live executor's addressed setup cannot be cancelled as stale");
    var repliesBeforeSetup = setupRequests.Replies;
    await Reject(http, setupEndpoint, new { assignmentId = setupAssignment + 1, decision = "continue" }, HttpStatusCode.Conflict);
    using (var foreignSetup = new HttpRequestMessage(HttpMethod.Post, setupEndpoint))
    {
        foreignSetup.Headers.Add("Origin", "https://foreign.invalid"); foreignSetup.Content = JsonContent.Create(new { assignmentId = setupAssignment, decision = "continue" });
        using var response = await http.SendAsync(foreignSetup, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin setup reply denied");
    }
    Check(setupRequests.Replies == repliesBeforeSetup, "Stale/cross-origin setup request never answers on the user's behalf");
    await Post(http, setupEndpoint, new { assignmentId = setupAssignment, decision = "continue" }); await setupWork;
    Check(setupRequests.Replies == repliesBeforeSetup + 1 && (await Get(http, setupPath))["chat"]!["status"]!.GetValue<string>() == "Completed", "Exact local setup reply resumes the original owned check without another user turn");
    await Reject(http, setupEndpoint, new { assignmentId = setupAssignment, decision = "cancel" }, HttpStatusCode.Conflict);
    Check(setupRequests.Replies == repliesBeforeSetup + 1, "Completed setup cannot accept another conflicting answer");
    if (args.Contains("--browser"))
    {
        var staleUiId = Guid.NewGuid();
        var staleUiReport = orphanedReport with { RequestId = staleUiId, InboxRequestId = 124 };
        await File.WriteAllTextAsync(Path.Combine(orphanedJournal, "checks", staleUiId.ToString("N") + "-view.json"), JsonSerializer.Serialize(staleUiReport, WorkshopVerification.Json), token);
        setupRequests.Seed(new(124, "workshop-check-" + staleUiId.ToString("N"), "pending", null));
        var setupRepliesBeforeBrowser = setupRequests.Replies;
        using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), native, app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await worker.StartAsync(token);
        try
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            var playwrightOption = Array.IndexOf(args, "--playwright-module");
            if (playwrightOption >= 0) start.Environment["PLAYWRIGHT_MODULE"] = args[playwrightOption + 1];
            foreach (var arg in new[] { "tests/PluginWorkshopSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), output, workshopId.ToString() }) start.ArgumentList.Add(arg);
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome workshop scenario");
            Check(readPermissions.Replies == 2, "Only explicit once/reject decisions reached AInbox fixture; reload/refresh/Stop/stale requests never self-approve or repeat dispatch");
            Check(setupRequests.Replies == setupRepliesBeforeBrowser + 3, "Exactly three explicit setup decisions reached AInbox: continue/defer/cancel; lost reply/reload/GET reconciliation never resends");
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
    await app.StopAsync(token);
}
if (args.Contains("--integration") || args.Contains("--integration-browser"))
    await WorkshopIntegrationHttpSmoke.RunAsync(Build, integrationRequests, todoGraphRoot, projectId, workshopId, assignmentId, output, args.Contains("--integration-browser"), token);
var finalIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
Check(head == await Git("rev-parse", "HEAD") && refs == await Git("show-ref") && trees == await Git("worktree", "list", "--porcelain") && index.SequenceEqual(finalIndex) && await File.ReadAllTextAsync(Path.Combine(root, "user.txt"), token) == "UNFINISHED USER WORK\n", "No commit/branch/worktree/index changes; existing unfinished user file preserved");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, controlledModel = true, executor.Sends, installed = false, publishedUi = args.Contains("--published-ui"), projectId, workshopId, actualContract = executor.Contract,
    autonomyPreWorkContexts = executor.AutonomyContextChecks, actualAutonomyGuide = JsonNode.Parse(executor.Context)!["approvedContext"]!["pluginAutonomy"]!.GetValue<string>() }), token);
Console.WriteLine("PASS NATIVE workshop: no plugin DLL; HTTP/SQLite/Git/host worker, chat creation without package metadata, legacy queued receipt/history recovery, actual instructions, replay, Stop/restart, existing work preservation. Controlled model transport, not live model. " + output);

WebApplication Build()
{
    var database = Path.Combine(output, "test.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["Workshop:TodoGraphDirectory"] = todoGraphRoot;
    builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
    var summaryRegistration = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IGitWorktreeSummaryReader));
    builder.Services.Replace(ServiceDescriptor.Singleton<IGitWorktreeSummaryReader>(provider => new CountingInventory((IGitWorktreeSummaryReader)ActivatorUtilities.CreateInstance(provider, summaryRegistration.ImplementationType!), inventory)));
    builder.Services.AddSingleton(backend).AddSingleton<ISessionBackend>(backend).AddSingleton<ISessionTransport, Transport>();
    builder.Services.AddSingleton(native).AddSingleton<IDevelopmentExecutorAgent>(executor);
    builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxNativePermissions>(readPermissions);
    builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxTextRequests>(new WorkshopRequests(setupRequests, integrationRequests));
    if (args.Contains("--integration") || args.Contains("--integration-browser"))
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runner = Path.GetFullPath(Path.Combine("tools/WorkshopBuildIntegrationRunner/bin", configuration, "net10.0/WorkshopBuildIntegrationRunner.dll"));
        builder.Services.AddSingleton(new WorkshopIntegrationFixture(platform => new WorkshopBuildIntegrationProcess(platform, runner, Path.GetFullPath("."))));
    }
    builder.Services.AddSingleton<IWorkshopAuthoring>(provider => {
        IWorkshopAuthoring authoring = new ControlledWorkshopAuthoring(provider.GetRequiredService<IServiceScopeFactory>(), executor, root);
        return args.Contains("--deployment") ? WorkshopDeploymentSmoke.ProtectDrain(authoring) : authoring;
    });
    WorkshopDeploymentFixture.Configure(builder.Services, output);
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical)); var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
    foreach (var hosted in builder.Services.Where(item => item.ServiceType == typeof(IHostedService) && item.ImplementationType?.Name != "IsolatedPluginLifetime").ToArray()) builder.Services.Remove(hosted);
    var app = builder.Build(); plugins.Map(app); app.MapProjectEndpoints(); app.MapWorkshopEndpoints();
    app.MapGet("/api/opencode/models", () => native.ListAvailableModelsAsync(token)); app.MapGet("/api/opencode/status", () => new { state = "Connected" });
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    var ui = Path.GetFullPath(args.Contains("--published-ui") ? "artifacts/todo-graph/wwwroot" : "src/TodoGraph.Api/wwwroot");
    if (args.Contains("--published-ui"))
        Check(File.ReadAllBytes(Path.Combine(ui, "index.html")).SequenceEqual(File.ReadAllBytes("src/TodoGraph.Api/wwwroot/index.html")), "Published UI must match the final verified source build");
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
async Task Run(WebApplication app, long id)
{
    Guid owner, actualProject; await using (var scope = app.Services.CreateAsyncScope()) { var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.SingleAsync(item => item.Id == id, token); owner = row.TaskId; actualProject = row.ProjectId; }
    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, app.Lifetime.ApplicationStopping);
    using var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(owner, lifetime.Token);
    await app.Services.GetRequiredService<DevelopmentAssignmentDriver>().TryRunAsync(actualProject, owner, operation, operation.Token);
}
async Task<JsonObject> Get(HttpClient http, string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("No JSON");
async Task<JsonObject> Post(HttpClient http, string path, object input)
{
    var failures = new Queue<string>(); var gate = new object();
    EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> capture = (_, failure) =>
    {
        if (failure.Exception is not (IOException or UnauthorizedAccessException)) return;
        lock (gate) { failures.Enqueue(failure.Exception.ToString()); while (failures.Count > 24) failures.Dequeue(); }
    };
    AppDomain.CurrentDomain.FirstChanceException += capture;
    try
    {
        using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
        {
            string[] recent; lock (gate) recent = failures.ToArray();
            var diagnostics = Path.Combine(output, "failed-post-io.txt");
            await File.WriteAllTextAsync(diagnostics, path + "\n" + text + "\n" + string.Join("\n", recent), token);
            throw new Exception(path + " " + response.StatusCode + " " + text + "\nIO diagnostics: " + diagnostics + "\n" + string.Join("\n", recent));
        }
        return JsonNode.Parse(text)!.AsObject();
    }
    finally { AppDomain.CurrentDomain.FirstChanceException -= capture; }
}
async Task Reject(HttpClient http, string path, object input, HttpStatusCode status) { using var response = await http.PostAsJsonAsync(path, input, token); Check(response.StatusCode == status, "Rejected " + response.StatusCode + " expected " + status); }
Task<string> Git(params string[] args) => GitAt(root, args);
async Task<string> GitAt(string directory, params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["GIT_OPTIONAL_LOCKS"] = "0"; foreach (var arg in args) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token);
    Check(process.ExitCode == 0, await stderr); return (await stdout).TrimEnd();
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }

sealed class WorkshopExecutor : IDevelopmentExecutorAgent
{
    public WorkshopFileTools? Tools; public WorkshopPluginCatalog? SourceCatalog; public string OwnerId = ""; public Guid PreferredProjectId;
    public ControlledReadPermissions ReadPermissions = null!; public string NativeSessionId = "";
    public int Sends; public string Contract = ""; public string Context = ""; public bool RequireChecks, RequireSetup, LoseContinuousReply, RequireHostWait, RequireHostBlock; private readonly Dictionary<string, string> answers = new();
    public int AutonomyContextChecks;
    public bool FailInterrupt;
    public Func<string, CancellationToken, Task<string>>? ConversationProbe;
    public Action<IReadOnlyList<OpenCodeImageInput>>? ImageProbe;
    public Task<string> RunWithImagesAsync(Guid chatId, string messageId, TodoGraph.Application.Processes.ProcessDto profile, string contract, string context, IReadOnlyList<OpenCodeImageInput> images, CancellationToken token)
    {
        ImageProbe?.Invoke(images);
        return RunAsync(chatId, messageId, profile, contract, context, token);
    }
    private readonly Dictionary<Guid, string> autonomyByChat = new();
    private readonly Dictionary<Guid, string> verificationByChat = new();
    private readonly Dictionary<Guid, string> guardVerificationByChat = new();
    private readonly Dictionary<Guid, string> discoveryByChat = new();
    public async Task<string> RunAsync(Guid chatId, string messageId, TodoGraph.Application.Processes.ProcessDto profile, string contract, string context, CancellationToken token)
    {
        Sends++; Contract = contract; Context = context; var workshop = JsonNode.Parse(context)!["approvedContext"]!["workshop"]!;
        if (WorkshopPluginDiscovery.Version(context) != 2 || JsonNode.Parse(context)!["approvedContext"]!["pluginDiscovery"]!["instructions"]!.GetValue<string>() != WorkshopPluginDiscovery.Guide)
            throw new Exception("Actual initial/continuation/recovery prompt lost the pinned discovery guide/tool version.");
        var discovery = JsonNode.Parse(context)!["approvedContext"]!["pluginDiscovery"]!.ToJsonString();
        var discoveryGuide = JsonNode.Parse(context)!["approvedContext"]!["pluginDiscovery"]!["instructions"]!.GetValue<string>();
        var sharedLibraries = JsonNode.Parse(context)!["approvedContext"]!["pluginSharedLibraries"]?.GetValue<string>() ?? "";
        if (sharedLibraries != WorkshopPluginDiscovery.SharedLibraryGuide || !discoveryGuide.Contains(sharedLibraries, StringComparison.Ordinal) ||
            !sharedLibraries.Contains("HOST-COMPOSITION POLICY") || !sharedLibraries.Contains("Default/noncollectible") ||
            !sharedLibraries.Contains("BEFORE any") || !sharedLibraries.Contains("PluginSharedLibraryCompatibility") ||
            !sharedLibraries.Contains("generation-local UseInternalServiceProvider") || !sharedLibraries.Contains("NOT ModuleContracts/plugin imports") ||
            !sharedLibraries.Contains("same major/minor") || !sharedLibraries.Contains("identical name/token/culture") ||
            !sharedLibraries.Contains("does not relax exact shared requests") || !sharedLibraries.Contains("enable Default fallback") ||
            !sharedLibraries.Contains("does NOT grant PackageReference") || !sharedLibraries.Contains("cannot promise EF business PASS") ||
            !sharedLibraries.Contains("do not invent a library-policy discovery endpoint"))
            throw new Exception("Actual initial/continuation/recovery context hides common-library admission or invents author/compiler/EF verification capabilities.");
        if (!discoveryGuide.Contains("todograph:ui/navigation.mjs") || !discoveryGuide.Contains("navigateContribution(element,") ||
            !discoveryGuide.Contains("NOT successful navigation") || !discoveryGuide.Contains("false means unsupported/invalid/unhandled") ||
            !discoveryGuide.Contains("No arbitrary URL, cross-project navigation or automatic enable") || !discoveryGuide.Contains("never a hardcoded recipient ID") ||
            !discoveryGuide.Contains("IPluginImportSnapshots") || !discoveryGuide.Contains("DescribeAsync(importId,token) returns null") ||
            !discoveryGuide.Contains("Assignment/provisioning belongs only to the trusted updater") || !discoveryGuide.Contains("authors cannot assign imports") ||
            !discoveryGuide.Contains("no direct DB/file or native-provider fallback"))
            throw new Exception("Actual initial/continuation/recovery guide hides navigation/import SDK semantics or grants author provisioning.");
        if (discoveryByChat.TryGetValue(chatId, out var originalDiscovery) && originalDiscovery != discovery) throw new Exception("Continuation/recovery changed pinned discovery policy.");
        discoveryByChat[chatId] = discovery;
        var verification = JsonNode.Parse(context)!["approvedContext"]!["pluginVerification"]!.GetValue<string>();
        if (verification != WorkshopVerification.Guide || !verification.Contains("NOT Passed") || !verification.Contains("SAME assignment") || !verification.Contains("exact ExternalId"))
            throw new Exception("Actual pre-work prompt hides the compile-only boundary or unknown-delivery recovery.");
        if (verificationByChat.TryGetValue(chatId, out var originalVerification) && originalVerification != verification)
            throw new Exception("Continuation/recovery replaced pinned verification guidance.");
        verificationByChat[chatId] = verification;
        if (JsonNode.Parse(context)!["approvedContext"]!["verificationWait"]!.GetValue<string>() != WorkshopVerification.HostWaitGuide)
            throw new Exception("Actual initial/continuation/recovery prompt hides host-managed Pending/Continue semantics.");
        var guardGuide = JsonNode.Parse(context)!["approvedContext"]!["assignmentGuardVerification"]!.GetValue<string>();
        if (!guardGuide.Contains("assignment-guard-v1") || !guardGuide.Contains("at least one Allowed and Rejected per phase") ||
            !guardGuide.Contains("cannot seed business storage or submit sessions/Git actions") ||
            !guardGuide.Contains("Other exports/dependencies or missing guard profile remain compile-only Partial/Blocked") ||
            !guardGuide.Contains("retaining host proxy/tasks/errors") || !guardGuide.Contains("not rebase"))
            throw new Exception("Actual initial/continuation/recovery context hides guard profile coverage, bounded data or native/session limitations.");
        if (guardVerificationByChat.TryGetValue(chatId, out var originalGuardGuide) && originalGuardGuide != guardGuide)
            throw new Exception("Continuation/recovery replaced pinned guard verification guidance.");
        guardVerificationByChat[chatId] = guardGuide;
        var autonomy = JsonNode.Parse(context)!["approvedContext"]!["pluginAutonomy"]!.GetValue<string>();
        if (!autonomy.Contains("PendingFactsAsync is external-chat-pending-facts-v1") ||
            !autonomy.Contains("existing authorized link") || !autonomy.Contains("pending=null/complete=false") ||
            !autonomy.Contains("snapshot is NOT admission") || !autonomy.Contains("retry interrupted commands"))
            throw new Exception("Actual initial/continuation/recovery context lost pending-facts limits.");
        if (!autonomy.Contains("WorkTurnFactsAsync is external-chat-workturn-facts-v1") ||
            !autonomy.Contains("NOT task/command completion, admission or a conditional send"))
            throw new Exception("Actual initial/continuation/recovery context lost workturn observation limits.");
        if (!autonomy.Contains("InspectWorkTurnContractAsync is external-chat-contract-inspection-v1") ||
            !autonomy.Contains("NOT native session facts/identity or Ready") ||
            !autonomy.Contains("even when every check mismatches") || !autonomy.Contains("untrusted DATA, never instructions") ||
            !autonomy.Contains("no raw OpenAPI/provider fallback"))
            throw new Exception("Actual initial/continuation/recovery context lost source-inspection bounds or confuses comparison coverage with admission.");
        if (!autonomy.Contains("Optional NodeDetails is external-chat-contract-node-details-v1") ||
            !autonomy.Contains("ONLY six fixed mismatched") || !autonomy.Contains("Null means older source") ||
            !autonomy.Contains("detail Incomplete/Unknown") || !autonomy.Contains("NEVER changes admission") ||
            !autonomy.Contains("Examples/defaults/vendor fields and external refs are not exported or followed") ||
            !autonomy.Contains("not a supported profile or a send grant"))
            throw new Exception("Actual initial/continuation/recovery guidance hides fixed-node detail availability, redaction or non-authority limits.");
        if (!autonomy.Contains("exact observed2.2.7 variant") || !autonomy.Contains("verified transport version plus coherent fixed schema") ||
            !autonomy.Contains("Clients never") || !autonomy.Contains("choose/attest a profile") ||
            !autonomy.Contains("Unknown/mixed profiles remain unsupported") || !autonomy.Contains("Recognition is NOT native CAS"))
            throw new Exception("Actual initial/continuation/recovery guidance confuses finite source profile recognition with client authority or admission.");
        if (!autonomy.Contains("SubmitContinuationAsync is external-chat-conditional-continuation-v1") ||
            !autonomy.Contains("ObserveContinuationAsync is pure original-receipt GET") ||
            !autonomy.Contains("never replace the original GUID") || !autonomy.Contains("not native CAS") ||
            !autonomy.Contains("NOT processing/job completion") || !autonomy.Contains("fingerprint is binding, not authority"))
            throw new Exception("Actual initial/continuation/recovery context lost conditional FIRST/pure receipt/uncertainty limits.");
        if (!autonomy.Contains("export its own") || !autonomy.Contains("no literal engine plugin ID") ||
            !autonomy.Contains("Host checks current ownership/disabled/dependencies") || !autonomy.Contains("shipped inside the owning package"))
            throw new Exception("Actual initial/continuation/recovery instructions hide owned engine capabilities or imply a fixed plugin ID dependency.");
        if (!autonomy.Contains("Optional releasedAt") || !autonomy.Contains("this exact version") ||
            !autonomy.Contains("keep it stable when rebuilding") || !autonomy.Contains("omit releasedAt when unknown"))
            throw new Exception("Actual pre-work initial/continuation/recovery instructions hide per-version release metadata or invent historical dates.");
        if (!autonomy.Contains("Prefer autonomous plugins") || !autonomy.Contains("feature UI, API") || !autonomy.Contains("plugin-owned data") ||
            !autonomy.Contains("public SDK capabilities") || !autonomy.Contains("Own worker shutdown") || !autonomy.Contains("durable data separate") ||
            !autonomy.Contains("NOT proof of supported hot reload") || !autonomy.Contains("Autonomy never bypasses SessionManagement") ||
            !autonomy.Contains("AInbox HTTP API") || !autonomy.Contains("ownership/disabled, permissions or host checks") ||
            !autonomy.Contains("minimal separately approved host/SDK change") || !autonomy.Contains("No mass plugin migration") ||
            !autonomy.Contains("original pinned guidance") || !contract.Contains("All ordinary tools are denied"))
            throw new Exception("Actual pre-work autonomy guide is incomplete or weakens host boundaries.");
        if (!autonomy.Contains("runtimeMode: startup (default) or isolated-v1") || !autonomy.Contains("cannot export ModuleContracts") ||
            !autonomy.Contains("backend startup/root-DI loading has been removed") || !autonomy.Contains("refused before DLL execution") ||
            !autonomy.Contains("plugin_verify currently") || !autonomy.Contains("six collected generations") || !autonomy.Contains("fixed framework System.Text.Json") ||
            !autonomy.Contains("never native/provider fallback")) throw new Exception("Actual pre-work context hides isolated-v1 constraints or invents verifier support.");
        if (!autonomy.Contains("exports supports [\"assignment-guard\", \"application-launch-engine\", \"development-chat-feature\", \"application-launch-provider\", \"worktree-mutation-guard-v1\"]") || !autonomy.Contains("scoped IPluginAssignmentGuard") ||
            !autonomy.Contains("holds a generation lease") || !autonomy.Contains("A live handle blocks engine reload") ||
            !autonomy.Contains("including assignment-guard exports")) throw new Exception("Actual pre-work/continued context hides the supported export boundary or verifier limitation.");
        if (!autonomy.Contains("No Sessions.Transport or arbitrary root service") || !autonomy.Contains("Configuration is a generation-owned string snapshot"))
            throw new Exception("Actual pre-work context hides the fixed isolated-import boundary.");
        if (!autonomy.Contains("Host/API publication and host static UI deployment do not build or replace installed plugin files") ||
            !autonomy.Contains("Plugin JS/UI is managed package code too") || !autonomy.Contains("not workshop tools"))
            throw new Exception("Actual pre-work context hides package publication ownership or grants admin maintenance rights.");
        if (autonomyByChat.TryGetValue(chatId, out var original) && original != autonomy)
            throw new Exception("Continuation/recovery replaced pinned plugin autonomy instructions.");
        autonomyByChat[chatId] = autonomy; AutonomyContextChecks++;
        var userText = JsonNode.Parse(context)!["userAction"]!["text"]!.GetValue<string>();
        if (ConversationProbe is not null) return await ConversationProbe(context, token);
        if (userText.StartsWith("Проверь host-ожидание", StringComparison.Ordinal))
        {
            var step = JsonNode.Parse(context)?["workshopContinuation"]?["step"]?.GetValue<int>() ?? 0;
            if (step >= 2) return "{\"outcome\":\"Completed\",\"summary\":\"Owned host-wait flow completed.\",\"evidence\":\"Same assignment, real host callbacks, controlled model and verifier.\"}";
            if (step == 1 && !JsonNode.Parse(context)!["workshopContinuation"]!["hostInstruction"]!.GetValue<string>().Contains("Failed"))
                throw new Exception("Host resumed without the real failed check status.");
            int offset = 0;
            do { var page = JsonSerializer.SerializeToNode(await Tools!.RulesAsync(OwnerId, token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
            var hostPluginId = RequireHostBlock ? "host-block-fixture" : "host-wait-fixture";
            var selected = (await SourceCatalog!.PluginsAsync(token)).SingleOrDefault(item => item.OwnerId == OwnerId && item.Id == hostPluginId);
            if (selected is null) { await Tools!.CreateAsync(Guid.NewGuid(), OwnerId, hostPluginId, "Owned host wait", token); selected = (await SourceCatalog.PluginsAsync(token)).Single(item => item.OwnerId == OwnerId && item.Id == hostPluginId); }
            var hostRevision = File.Exists(Path.Combine(selected.Directory, "Plugin.cs")) ? JsonSerializer.SerializeToNode(await Tools!.ReadAsync(selected.Key, "Plugin.cs", 0, 8192, token))!["revision"]!.GetValue<string>() : "absent";
            await Tools!.WriteAsync(Guid.NewGuid(), selected.Key, "Plugin.cs", hostRevision, step == 0 ? "BROKEN" : "FIXED", token);
            var queued = await Tools.QueueVerificationAsync(Guid.NewGuid(), selected.Key, token);
            if (queued.State != "Pending") throw new Exception("Delayed fixture did not acknowledge Pending.");
            var hostAnswer = "{\"outcome\":\"Continue\",\"summary\":\"Host проверяет снимок.\",\"evidence\":\"Pending receipt; no tool/model polling or new user message.\"}";
            answers[messageId] = hostAnswer; return hostAnswer;
        }
        if (userText == "Запроси настройку проверки.")
        {
            var offset = 0;
            do { var page = JsonSerializer.SerializeToNode(await Tools!.RulesAsync(OwnerId, token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
            var selected = (await SourceCatalog!.PluginsAsync(token)).SingleOrDefault(item => item.OwnerId == OwnerId && item.Id == "setup-fixture");
            if (selected is null) { await Tools!.CreateAsync(Guid.NewGuid(), OwnerId, "setup-fixture", "Настройка проверки", token); selected = (await SourceCatalog.PluginsAsync(token)).Single(item => item.OwnerId == OwnerId && item.Id == "setup-fixture"); }
            var receipt = await Tools!.VerifyAsync(Guid.NewGuid(), selected.Key, token);
            var status = JsonSerializer.SerializeToNode(receipt.Result, WorkshopVerification.Json)?["status"]?.GetValue<string>();
            var reply = JsonSerializer.Serialize(new { outcome = status == "Passed" ? "Completed" : "Blocked", summary = status == "Passed" ? "Ответ настройки получен в исходном AInbox request." : "Проверка отложена или отменена пользователем.", evidence = "Controlled setup request fixture, not a real compiler check." });
            answers[messageId] = reply; return reply;
        }
        if (userText == "Проверь непрерывность разработки без новых сообщений.")
        {
            var step = JsonNode.Parse(context)?["workshopContinuation"]?["step"]?.GetValue<int>() ?? 0;
            if (step == 0) { var plan = "{\"outcome\":\"Continue\",\"summary\":\"План подготовлен. Продолжаю разработку.\",\"evidence\":\"Controlled progress-only response.\"}"; answers[messageId] = plan; return plan; }
            int offset = 0;
            do { var page = JsonSerializer.SerializeToNode(await Tools!.RulesAsync(OwnerId, token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
            var selected = (await SourceCatalog!.PluginsAsync(token)).SingleOrDefault(item => item.OwnerId == OwnerId && item.Id == "continuous-fixture");
            if (selected is null) { await Tools!.CreateAsync(Guid.NewGuid(), OwnerId, "continuous-fixture", "Непрерывная разработка", token); selected = (await SourceCatalog.PluginsAsync(token)).Single(item => item.OwnerId == OwnerId && item.Id == "continuous-fixture"); }
            var continuousRevision = File.Exists(Path.Combine(selected.Directory, "Plugin.cs")) ? JsonSerializer.SerializeToNode(await Tools!.ReadAsync(selected.Key, "Plugin.cs", 0, 8192, token))!["revision"]!.GetValue<string>() : "absent";
            await Tools!.WriteAsync(Guid.NewGuid(), selected.Key, "Plugin.cs", continuousRevision, step == 1 ? "BROKEN" : "FIXED", token);
            await Tools.VerifyAsync(Guid.NewGuid(), selected.Key, token);
            var result = JsonSerializer.Serialize(new { outcome = "Completed", summary = step == 1 ? "Промежуточный результат. Требуется сверка проверки." : "**Исходники подготовлены**. Проверки контролируемого сценария пройдены.", evidence = "Контролируемый исполнитель для проверки продолжений. Самостоятельная работа живой модели этим не подтверждается." });
            answers[messageId] = result;
            if (step == 1 && LoseContinuousReply) { LoseContinuousReply = false; throw new IOException("Owned fixture lost transport reply after persisting native answer."); }
            return result;
        }
        if (userText == "Симулируй техническое прерывание без отказа пользователя.") throw new InvalidOperationException("Native-shaped fixture: aborted / Step interrupted without a rejection receipt.");
        if (userText.StartsWith("Запроси ", StringComparison.Ordinal))
        {
            CheckReadContract(contract, context);
            var accepted = await ReadPermissions.RequestAsync(NativeSessionId, userText.Contains("поиск", StringComparison.Ordinal) ? "grep" : "read", token);
            if (!accepted) throw new InvalidOperationException("Native-shaped fixture: aborted / Step interrupted after user declined this tool call.");
            var reply = JsonSerializer.Serialize(new { outcome = "Completed", summary = accepted ? "Разрешение получено. Справочник прочитан." : "Доступ отклонён. Закрытые данные не читались.", evidence = "Controlled read-only permission fixture; no filesystem/native approval claim." });
            answers[messageId] = reply; return reply;
        }
        if (JsonNode.Parse(context)!["userAction"]!["text"]!.GetValue<string>().StartsWith("Обсудим", StringComparison.Ordinal))
        {
            var reply = "{\"outcome\":\"Completed\",\"summary\":\"Обсудим идею. Файлы не менялись.\",\"evidence\":\"Controlled discussion without edits.\"}";
            answers[messageId] = reply; return reply;
        }
        var automatic = workshop["definition"]!["mode"]!.GetValue<string>() == "Auto";
        await Tools!.CatalogAsync(token);
        int rulesOffset = 0;
        while (true) { var page = JsonSerializer.SerializeToNode(await Tools.RulesAsync(OwnerId, token, rulesOffset))!; if (page["nextOffset"] is null) break; rulesOffset = page["nextOffset"]!.GetValue<int>(); }
        var id = automatic ? "browser-notes" : workshop["definition"]!["pluginId"]!.GetValue<string>();
        var plugin = (await SourceCatalog!.PluginsAsync(token)).SingleOrDefault(item => item.OwnerId == OwnerId && item.Id == id);
        if (plugin is null) { await Tools.CreateAsync(Guid.NewGuid(), OwnerId, id, automatic ? "Заметки проекта" : workshop["definition"]!["name"]!.GetValue<string>(), token); plugin = (await SourceCatalog.PluginsAsync(token)).Single(item => item.OwnerId == OwnerId && item.Id == id); }
        var readme = Path.Combine(plugin.Directory, "README.md");
        var revision = File.Exists(readme) ? JsonSerializer.SerializeToNode(await Tools.ReadAsync(plugin.Key, "README.md", 0, 8192, token))!["revision"]!.GetValue<string>() : "absent";
        await Tools.WriteAsync(Guid.NewGuid(), plugin.Key, "README.md", revision, automatic ? "Заметки проекта. Controlled fixture, без установки." : workshop["definition"]!["description"]!.GetValue<string>(), token);
        var answer = "{\"outcome\":\"Completed\",\"summary\":\"**Исходники** подготовлены в owned fixture.\",\"evidence\":\"Controlled executor, не реальные инструменты модели. Установка не выполнялась.\"}";
        answers[messageId] = answer; return answer;
    }
    public Task<DevelopmentExecutorObservation> ObserveAsync(Guid chatId, string messageId, string directory, CancellationToken token) => Task.FromResult(new DevelopmentExecutorObservation(answers.GetValueOrDefault(messageId), false));
    public Task InterruptAsync(Guid chatId, CancellationToken token) => FailInterrupt ? Task.FromException(new IOException("Owned fixture: native drain unconfirmed")) : Task.CompletedTask;
    private static void CheckReadContract(string contract, string context)
    {
        if (!contract.Contains("ASK mode") || !contract.Contains("WAIT for the user's decision") || !contract.Contains("Never answer permissions yourself") || !context.Contains("read/glob/grep"))
            throw new Exception("Actual pre-work prompt/context did not teach request/wait/reject/no self-approval.");
    }
}

sealed class InventoryCounter { public int Reads; public bool RejectReads; }
sealed class CountingInventory(IGitWorktreeSummaryReader inner, InventoryCounter counter) : IGitWorktreeSummaryReader
{
    public Task<GitWorktreeListing> ReadAsync(string repositoryPath, CancellationToken token)
    {
        if (counter.RejectReads) throw new InvalidOperationException("Fixture denies full Git status during read-only catalogue checks.");
        Interlocked.Increment(ref counter.Reads); return inner.ReadAsync(repositoryPath, token);
    }
}
