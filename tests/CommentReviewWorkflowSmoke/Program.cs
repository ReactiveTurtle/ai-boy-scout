using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.RepositoryReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var playwrightArgument = Array.IndexOf(args, "--playwright-module");
if (playwrightArgument >= 0)
{
    if (playwrightArgument + 1 >= args.Length || !File.Exists(args[playwrightArgument + 1])) throw new ArgumentException("--playwright-module requires an existing Playwright module path.");
    Environment.SetEnvironmentVariable("PLAYWRIGHT_MODULE", Path.GetFullPath(args[playwrightArgument + 1]));
}
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "comment-review-workflow", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var pluginRoot = Path.GetFullPath("artifacts/plugins-development");
var catalogArgument = Array.IndexOf(args, "--plugin-catalog");
if (catalogArgument >= 0)
{
    if (args.Count(value => value == "--plugin-catalog") != 1 || catalogArgument + 1 >= args.Length || args[catalogArgument + 1].StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException("--plugin-catalog requires exactly one existing prepared catalog path.");
    pluginRoot = Path.GetFullPath(args[catalogArgument + 1]);
}
if (!Directory.Exists(pluginRoot)) throw new ArgumentException("Prepared fixture plugin catalog does not exist: " + pluginRoot);
var sourcePluginCatalog = pluginRoot;
// This selects only the code catalog for the isolated fixture host. It never
// prepares, installs, updates or writes the selected immutable source packages.
var changesManifest = Path.Combine(pluginRoot, "git-changes", "plugin.json");
if (!File.Exists(changesManifest)) throw new ArgumentException("Prepared fixture catalog must contain git-changes/plugin.json: " + pluginRoot);
using (var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(changesManifest, token)))
    if (manifest.RootElement.GetProperty("id").GetString() != "git-changes") throw new ArgumentException("Fixture catalog git-changes package identity does not match its expected manifest.");
var packageArgument = Array.IndexOf(args, "--git-changes-package");
if (args.Contains("--reload") && packageArgument < 0) throw new ArgumentException("--reload requires --git-changes-package to clone code into the owned fixture before mutation.");
if (packageArgument >= 0)
{
    if (packageArgument + 1 >= args.Length) throw new ArgumentException("--git-changes-package requires an explicit prepared package.");
    var selected = Path.GetFullPath(args[packageArgument + 1]);
    using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(selected, "plugin.json"), token));
    if (manifest.RootElement.GetProperty("id").GetString() != "git-changes") throw new ArgumentException("Select the existing git-changes package.");
    var fixtureCatalog = Path.Combine(output, "plugins"); Directory.CreateDirectory(fixtureCatalog);
    foreach (var original in Directory.EnumerateDirectories(pluginRoot))
    {
        var name = Path.GetFileName(original); var source = name == "git-changes" ? selected : original;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(fixtureCatalog, name, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
        }
    }
    if (!Directory.Exists(Path.Combine(fixtureCatalog, "git-changes"))) throw new ArgumentException("Fixture catalog must already contain git-changes.");
    pluginRoot = fixtureCatalog;
}
var directory = Path.Combine(output, "repository"); Directory.CreateDirectory(directory);
Console.WriteLine("Owned comment workflow fixture: " + output);
await using var unified = args.Contains("--unified") || args.Contains("--unified-only") ? await UnifiedRemarksFixture.StartAsync(token) : null;
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Review workflow fixture"); await Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(directory, "review.txt"), "value = 1\n", token);
await File.WriteAllTextAsync(Path.Combine(directory, "unrelated.txt"), "preserve original work\n", token);
await Git("add", "."); await Git("commit", "-m", "baseline"); await Git("checkout", "--no-track", "-b", "feature/review");
await File.WriteAllTextAsync(Path.Combine(directory, "review.txt"), "value = 2\n", token);
var beforeHead = await Git("rev-parse", "HEAD"); var beforeIndex = Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(directory, ".git/index"), token));
var backend = new Backend(); var native = DispatchProxy.Create<IOpenCodeSessionClient, NativeWire>();
var executor = new ReviewExecutor(); var reviewer = new ReviewWire(); Guid projectId; long acceptedId = 0; Guid ownerId = Guid.Empty;
var importOperationId = Guid.NewGuid(); PluginImportSnapshotInfo? initialImport = null;
await using (var app = Build())
{
    await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
        var project = Project.Create("Review reply workflow", directory); projectId = project.Id;
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        // Trusted fixture preparation, before any private plugin/worker starts. The
        // exporter reads this migrated temporary DB only; it is not a runtime import.
        var archive = await new LegacyRepositoryReviewMigration(db).ExportAsync(token);
        var assigned = await app.Services.GetRequiredService<PluginImportSnapshotStore>().AssignAsync(
            "git-changes", null, null, importOperationId,
            new PluginImportSnapshot("repository-review-v1", archive.SourceId, archive.Sha256, archive.Json), token);
        initialImport = assigned.Info;
        Check(initialImport.SourceId == archive.SourceId && initialImport.Sha256 == archive.Sha256,
            "Fixture initial archive explicitly assigned through the trusted store before private host startup");
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var first = await AddComment(app.Services, http, "Первое замечание"); var second = await AddComment(app.Services, http, "Второе, не обрабатывать вместе с первым");
    var single = await Post(http, CommentPath(first.Id) + "/review", new StartCommentReview(Guid.NewGuid(), first.Revision, "fixture/model", "careful"));
    Check(single["commentIds"]!.AsArray().Count == 1 && single["commentIds"]![0]!.GetValue<string>() == first.Id.ToString(), "Single-review HTTP captures only its addressed comment");
    await WaitReview(http, single);
    first = await Latest(http, first.Id);
    Check(first.LatestReply is { Status: "Answered", Reply: not null } && (await Latest(http, second.Id)).LatestReply is null, "Existing runner returns one substantive answer without processing another comment");
    var reject = Action(first, "Reject", "Не подходит: сначала уточните поведение");
    await Post(http, CommentPath(first.Id) + "/actions", reject);
    await Post(http, CommentPath(first.Id) + "/actions", reject);
    using (var changed = await http.PostAsJsonAsync(CommentPath(first.Id) + "/actions", reject with { Text = "Changed request" }, token))
        Check(changed.StatusCode == HttpStatusCode.Conflict, "Reject request ID cannot be reused with different human text");
    Check(executor.Sends == 0 && await File.ReadAllTextAsync(Path.Combine(directory, "review.txt"), token) == "value = 2\n", "Reject/replay starts no executor and does not edit code");
    var reply = Action(first, "Reply", "Уточнение человека: измените значение на 4, не трогайте unrelated.txt");
    var replied = await Post(http, CommentPath(first.Id) + "/actions", reply);
    Check((await Post(http, CommentPath(first.Id) + "/actions", reply))["jobId"]!.GetValue<string>() == replied["jobId"]!.GetValue<string>(), "Human reply exact replay reuses the same single-comment job");
    await WaitReview(http, replied);
    var conversation = JsonNode.Parse(reviewer.LastContext)?["conversation"]?.AsArray();
    Check(conversation is not null && conversation.Any(turn => turn?["humanText"]?.GetValue<string>() == reply.Text && turn?["quotedAiReply"]?.GetValue<string>() == first.LatestReply!.Reply) &&
        conversation.Any(turn => turn?["humanAction"]?.GetValue<string>() == "Reject"), "Read-only reviewer receives actual human reply/rejection separately from quoted prior AI text");
    var oldReply = first.LatestReply!.Sequence; first = await Latest(http, first.Id);
    using (var stale = await http.PostAsJsonAsync(CommentPath(first.Id) + "/actions", Action(first, "Accept", "") with { ReplySequence = oldReply }, token))
        Check(stale.StatusCode == HttpStatusCode.Conflict, "Accept cannot target the replaced AI answer");
    var accept = Action(first, "Accept", "Согласен с уточнённым предложением");
    using (var wrongModel = await http.PostAsJsonAsync(CommentPath(first.Id) + "/actions", accept with { RequestId = Guid.NewGuid(), Model = "fixture/unavailable" }, token))
        Check(wrongModel.StatusCode == HttpStatusCode.BadRequest, "Unavailable executor model is not silently replaced");
    using (var wrongRun = await http.PostAsJsonAsync(CommentPath(first.Id) + "/actions", accept with { RequestId = Guid.NewGuid(), ExpectedRunId = Guid.NewGuid() }, token))
        Check(wrongRun.StatusCode == HttpStatusCode.Conflict, "Acceptance cannot attach itself to a changed/foreign process");
    var accepted = await Post(http, CommentPath(first.Id) + "/actions", accept); acceptedId = accepted["id"]!.GetValue<long>();
    Check((await Post(http, CommentPath(first.Id) + "/actions", accept))["id"]!.GetValue<long>() == acceptedId, "Accept replay creates exactly one durable assignment");
    using (var duplicate = await http.PostAsJsonAsync(CommentPath(first.Id) + "/actions", accept with { RequestId = Guid.NewGuid() }, token))
        Check(duplicate.StatusCode == HttpStatusCode.Conflict, "A different request cannot accept the same proposal twice");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(x => x.Id == acceptedId, token); ownerId = row.TaskId;
        var source = await db.TaskSupplements.AsNoTracking().SingleAsync(x => x.Id == row.SourceSupplementId, token);
        Check(source.Source == "PluginAction" && source.Text == accept.Text && source.DialogueModel is null && !await db.TaskSupplements.AnyAsync(x => x.Source == "TaskChat", token), "Acceptance is a real typed PluginAction, never a fabricated TaskChat or coordinator turn");
        Check(row.Contract!.Contains("USER-ACCEPTED") && row.Contract.Contains("Do not stage, commit, push") && row.Model == "fixture/model", "Executor receives bounded acceptance contract and exact profile before work");
        Check(row.Contract.Contains("Вывод по замечанию") && row.Contract.Contains("можно закрыть") && row.Contract.Contains("исправлено частично") && row.Contract.Contains("закрывать рано") &&
            row.Contract.Contains("A human question about closure") && row.Contract.Contains("re-read the affected code"), "New accepted executor receives the explicit evidence-based closure assessment instruction without closure permission");
        var forged = JsonSerializer.Deserialize<ApprovedPluginAssignment>(source.ContextJson!, DevelopmentDialogGateway.Json)! with { RequestId = Guid.NewGuid() };
        try { await scope.ServiceProvider.GetRequiredService<IPluginApprovedAssignments>().QueueAsync(projectId, forged, token); throw new Exception("A recorded proposal was reused as a new approval"); }
        catch (InvalidOperationException) { Check(true, "Generic admission binds the exact user action ID, not merely a previously accepted proposal"); }
    }
    var driver = app.Services.GetRequiredService<DevelopmentAssignmentDriver>();
    using (app.Services.GetRequiredService<DevelopmentWorktreeGate>().TryEnter(directory))
    using (var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(ownerId, token))
    { await driver.TryRunAsync(projectId, ownerId, operation, token); Check(executor.Sends == 0, "Existing directory mutex makes accepted work wait without another executor"); }
    await Run(app, ownerId);
    Check((await Row(app.Services, acceptedId)).State == "Completed" && executor.Sends == 1 &&
        await File.ReadAllTextAsync(Path.Combine(directory, "review.txt"), token) == "value = 4\n", "Actual existing driver executes the accepted bounded fixture edit and saves result");
    Check(await File.ReadAllTextAsync(Path.Combine(directory, "unrelated.txt"), token) == "preserve original work\n" && !(await Latest(http, first.Id)).Resolved,
        "Accepted edit preserves unrelated work and does not automatically resolve the comment");
    await Post(http, CommentPath(first.Id) + "/actions", accept); await Run(app, ownerId); Check(executor.Sends == 1, "Polling/replaying completed acceptance does not re-execute edits");
    var closureQuestion = Action(await Latest(http, first.Id), "Reply", "Можно ли закрыть замечание после исправления?");
    var closureReply = await Post(http, CommentPath(first.Id) + "/actions", closureQuestion);
    Check((await Post(http, CommentPath(first.Id) + "/actions", closureQuestion))["jobId"]!.GetValue<string>() == closureReply["jobId"]!.GetValue<string>(), "A closure question after completed acceptance replays one read-only reviewer job, not another correction");
    await WaitReview(http, closureReply);
    var closureInput = JsonNode.Parse(reviewer.LastContext)!;
    Check(closureInput["conversation"]!.AsArray().Last()!["humanText"]!.GetValue<string>() == closureQuestion.Text &&
        closureInput["current"]!["file"]!.ToJsonString().Contains("value = 4") && executor.Sends == 1 &&
        await File.ReadAllTextAsync(Path.Combine(directory, "review.txt"), token) == "value = 4\n" && !(await Latest(http, first.Id)).Resolved,
        "Post-correction question receives fresh current code and exact human text without edits, a second executor or automatic closure");
    await using (var scope = app.Services.CreateAsyncScope())
        Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.CountAsync(token) == 1, "Reply after acceptance creates no new execution assignment");
    var staleComment = await AddComment(app.Services, http, "Следующая доработка требует актуальный код");
    var job = await Post(http, CommentPath(staleComment.Id) + "/review", new StartCommentReview(Guid.NewGuid(), 0, "fixture/model"));
    await WaitReview(http, job); staleComment = await Latest(http, staleComment.Id);
    await File.WriteAllTextAsync(Path.Combine(directory, "review.txt"), "changed before acceptance\n", token);
    using (var staleCode = await http.PostAsJsonAsync(CommentPath(staleComment.Id) + "/actions", Action(staleComment, "Accept", ""), token))
        Check(staleCode.StatusCode == HttpStatusCode.Conflict, "Stale code is rejected at acceptance, not silently applied to a new version");
    await File.WriteAllTextAsync(Path.Combine(directory, "review.txt"), "value = 4\n", token);
    var staleAccept = await Post(http, CommentPath(staleComment.Id) + "/actions", Action(staleComment, "Accept", ""));
    await File.WriteAllTextAsync(Path.Combine(directory, "review.txt"), "human change after acceptance\n", token);
    await Run(app, ownerId);
    Check((await Row(app.Services, staleAccept["id"]!.GetValue<long>())).State == "Cancelled" && executor.Sends == 1, "Changes after queueing fence native submission instead of overwriting human work");
    var disabledComment = await AddComment(app.Services, http, "Отключение плагина блокирует новое исполнение");
    var disabledJob = await Post(http, CommentPath(disabledComment.Id) + "/review", new StartCommentReview(Guid.NewGuid(), 0, "fixture/model"));
    await WaitReview(http, disabledJob); disabledComment = await Latest(http, disabledComment.Id);
    var disabledAccept = await Post(http, CommentPath(disabledComment.Id) + "/actions", Action(disabledComment, "Accept", ""));
    await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(projectId, "git-changes", false, token);
    using (var denied = await http.GetAsync(CommentPath(disabledComment.Id) + "/discussion?directory=" + Uri.EscapeDataString(directory), token))
        Check(denied.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin blocks its discussion/action API without a legacy fallback");
    await Run(app, ownerId);
    Check((await Row(app.Services, disabledAccept["id"]!.GetValue<long>())).State == "Cancelled" && executor.Sends == 1, "Disabled-before-start plugin prevents a queued assignment from creating a new native executor");
    await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>().SetEnabledAsync(projectId, "git-changes", true, token);
    var stopComment = await AddComment(app.Services, http, "Явная остановка согласованных правок");
    var stopJob = await Post(http, CommentPath(stopComment.Id) + "/review", new StartCommentReview(Guid.NewGuid(), 0, "fixture/model"));
    await WaitReview(http, stopJob); stopComment = await Latest(http, stopComment.Id);
    var stopAccept = await Post(http, CommentPath(stopComment.Id) + "/actions", Action(stopComment, "Accept", "")); var stopId = stopAccept["id"]!.GetValue<long>();
    executor.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously); executor.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var working = Run(app, ownerId); await executor.Started.Task.WaitAsync(token);
    var running = await Row(app.Services, stopId);
    using (var whileRunning = await http.PostAsJsonAsync(CommentPath(stopComment.Id) + "/actions", Action(stopComment, "Reply", "Можно закрывать?"), token))
        Check(whileRunning.StatusCode == HttpStatusCode.Conflict, "A question cannot race an active or uncertain correction through a duplicate-accept bypass");
    var stopRequest = new { requestId = Guid.NewGuid(), action = "stop", expectedRevision = running.Revision };
    var stopPath = $"/api/plugins/git-changes/projects/{projectId}/comment-executions/{stopId}/control";
    Check((await Post(http, stopPath, stopRequest))["status"]!.GetValue<string>() == "Cancelled", "Explicit execution Stop waits for cancellation/drain and saves its result");
    await working; executor.Hold = null;
    Check((await Post(http, stopPath, stopRequest))["status"]!.GetValue<string>() == "Cancelled" &&
        await File.ReadAllTextAsync(Path.Combine(directory, "review.txt"), token) == "human change after acceptance\n", "Stop replay cannot restart or complete the held edit");
    var afterStopSends = executor.Sends;
    var afterStop = await Post(http, CommentPath(stopComment.Id) + "/actions", Action(await Latest(http, stopComment.Id), "Reply", "Что осталось проверить после остановки?"));
    await WaitReview(http, afterStop);
    Check(executor.Sends == afterStopSends && await File.ReadAllTextAsync(Path.Combine(directory, "review.txt"), token) == "human change after acceptance\n", "A question after confirmed cancellation is allowed without restarting the correction");
    Check(await Git("rev-parse", "HEAD") == beforeHead && Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(directory, ".git/index"), token)) == beforeIndex,
        "Reply/reject/accept/executor never stage, commit or change HEAD/index");
    if (args.Contains("--browser"))
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "example.ts"), "const markup: string = \"<img src=x onerror=globalThis.reviewCodeAttack=true>\";\nexport type Price = number;\nconst needsPrice: boolean = true;\n", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "example.xml"), "<button ng-change=\"onConditionsChanged()\" data-value=\"one &amp; two\">Цена</button>\n", token);
        await AddComment(app.Services, http, "Подсветка TypeScript и точный многострочный фрагмент", "example.ts", 3);
        await AddComment(app.Services, http, "Подсветка XML без исполнения разметки", "example.xml");
        using var executionWorker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), native, app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
        await executionWorker.StartAsync(token); // Reviewer worker is supervised by the actual private plugin host.
        if (!args.Contains("--unified-only"))
        {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/CommentReviewWorkflowSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), directory, output }) start.ArgumentList.Add(arg);
        Check(await RunBrowser(start) == 0, "Visible Chrome reply/reject/accept/per-comment flow");
        var compact = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/CommentReviewWorkflowSmoke/compact-list-browser.mjs", app.Urls.Single(), projectId.ToString(), directory, output }) compact.ArgumentList.Add(arg);
        Check(await RunBrowser(compact) == 0, "Visible Chrome compact list/profile recovery/disclosure");
        }
        if (unified is not null)
        {
            var local = (await http.GetFromJsonAsync<RepositoryReviewState>($"/api/plugins/git-changes/projects/{projectId}/review/comments?directory=" + Uri.EscapeDataString(directory), token))!;
            unified.Head = await Git("rev-parse", "HEAD");
            unified.NewDate = local.Items.Max(item => item.CreatedAt).AddSeconds(1);
            unified.MiddleDate = local.Items.OrderByDescending(item => item.CreatedAt).Skip(2).First().CreatedAt.AddMilliseconds(-1);
            var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}";
            var worktree = (await http.GetFromJsonAsync<JsonObject>(prefix + "/worktree?directory=" + Uri.EscapeDataString(directory), token))!;
            var subscription = await Post(http, prefix + "/subscriptions", new { mergeRequestUrl = unified.MrUrl, directory,
                expectedWorktreeToken = worktree["token"]!.GetValue<string>(), expectedWorktreeRevision = worktree["revision"]!.GetValue<string>() });
            using (var closed = await http.PutAsJsonAsync(prefix + "/subscriptions/" + subscription["id"]!.GetValue<string>() + "/local-status", new {
                requestId = Guid.NewGuid(), discussionId = "remote-local-closed", expectedVersion = subscription["snapshot"]!["discussions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "remote-local-closed")!["version"]!.GetValue<string>(),
                expectedBinding = subscription["reviewBinding"]!.GetValue<string>(), expectedMarkRevision = "none", state = "Done" }, token)) closed.EnsureSuccessStatusCode();
            var together = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var arg in new[] { "tests/CommentReviewWorkflowSmoke/unified-browser.mjs", app.Urls.Single(), projectId.ToString(), directory, output }) together.ArgumentList.Add(arg);
            Check(await RunBrowser(together) == 0 && unified.ExternalWrites == 0, "Unified Chrome list/actions/disabled recovery with both real plugin APIs and no external GitLab writes");
        }
        await executionWorker.StopAsync(token);
        Check(await Git("rev-parse", "HEAD") == beforeHead && Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(directory, ".git/index"), token)) == beforeIndex, "Browser acceptance also preserves HEAD/index");
    }
    if (args.Contains("--reload"))
    {
        var batch = await Post(http, $"/api/plugins/git-changes/projects/{projectId}/review/jobs", new StartRepositoryReview(Guid.NewGuid(), directory, "fixture/model", "careful"));
        var batchIds = batch["commentIds"]!.AsArray().Select(id => id!.GetValue<Guid>()).ToArray();
        Check(batchIds.Length > 1 && batchIds.Contains(first.Id) && batchIds.Contains(second.Id), "Absent selected-comment filter still captures all open comments in the owned scope");
        await WaitReview(http, batch);
        await PopulatedReloadChecks.RunAsync(app.Services, http, pluginRoot, projectId, directory, first.Id, accept, acceptedId, output, token);
    }
    // Restore the first already-sent phase to exercise durable observation with the same registered chat/message.
    await using (var scope = app.Services.CreateAsyncScope())
    { var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.DevelopmentAssignments.SingleAsync(x => x.Id == acceptedId, token); row.State = "Running"; row.ResultJson = null; await db.SaveChangesAsync(token); }
    await app.StopAsync(token);
}
await using (var app = Build())
{
    // Do not export/assign again or allocate a new operation on recovery. The private
    // importer also checks this retained assignment through Describe, not Read.
    var retainedImport = await app.Services.GetRequiredService<PluginImportSnapshotStore>().DescribeAsync(
        "git-changes", null, "repository-review-v1", token);
    Check(initialImport is not null && retainedImport == initialImport,
        "Recovery retains the original immutable snapshot assignment without re-export/reassignment");
    await app.StartAsync(token); var sends = executor.Sends; var creates = backend.Sessions.Count;
    await Run(app, ownerId);
    Check((await Row(app.Services, acceptedId)).State == "Completed" && executor.Sends == sends && backend.Sessions.Count == creates, "Fresh host recovers accepted execution result without new chat or input, even after legitimate edits");
    await app.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, executorSends = executor.Sends, reviewerSends = reviewer.Sends,
    sourcePluginCatalog, fixturePluginCatalog = pluginRoot,
    importOperationId, initialImport, assignedBeforePrivateStartup = true, recoveryReusedAssignment = true,
    actualFixtureFileEdit = true, nativeModel = false, populatedReload = args.Contains("--reload"), browserMode = args.Contains("--unified-only") ? "unified-only" : args.Contains("--browser") ? "full" : "none", unified = unified is not null }), token);
Console.WriteLine("PASS comment workflow HTTP/SQLite/native Git/plugin journal/existing executor. Controlled model transport, actual fixture edits; not live LLM evidence. " + output);

WebApplication Build()
{
    var database = Path.Combine(output, "test.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "removal-queue");
    builder.Configuration["GitLabComments:DataDirectory"] = Path.Combine(output, "gitlab-data");
    builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "plugin-data");
    builder.Configuration["Plugins:ImportSnapshotsDirectory"] = Path.Combine(output, "plugin-imports");
    builder.Configuration["GitChanges:DataDirectory"] = Path.Combine(output, "git-changes-data");
    if (unified is not null) { builder.Configuration["GitLabComments:ServerUrl"] = unified.Server; builder.Configuration["GitLabComments:Token"] = "isolated-unified-fixture"; }
    builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
    builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.DbContext), "Microsoft.EntityFrameworkCore", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.DbContext)));
    builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute), "Microsoft.EntityFrameworkCore.Abstractions", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.BackingFieldAttribute)));
    builder.Services.AddPluginSharedLibrary(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions), "Microsoft.EntityFrameworkCore.Relational", PluginSharedLibraries.PackageVersion(typeof(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions)));
    builder.Services.AddPluginSharedLibrary(typeof(Microsoft.Data.Sqlite.SqliteConnection), "Microsoft.Data.Sqlite.Core", PluginSharedLibraries.PackageVersion(typeof(Microsoft.Data.Sqlite.SqliteConnection)));
    builder.Services.RemoveAll<IHostedService>(); builder.Services.AddSingleton(backend).AddSingleton<ISessionBackend>(backend).AddSingleton<ISessionTransport, Transport>();
    builder.Services.AddSingleton(native).AddSingleton<IDevelopmentExecutorAgent>(executor).AddSingleton<IReadOnlyChatRuns>(reviewer);
    using var logger = LoggerFactory.Create(x => x.SetMinimumLevel(LogLevel.Critical)); var plugins = PluginCatalog.Discover(builder.Services, pluginRoot, logger.CreateLogger("Plugins"));
    // Only application workers are removed above. Keep the host-owned isolated
    // plugin lifetime registered by discovery so real plugin routes can start.
    var app = builder.Build(); app.MapRepositoryGitEndpoints(); app.MapRepositoryReviewEndpoints(); app.MapRepositoryWorkspaceEndpoints(); plugins.Map(app);
    app.MapGet("/api/projects", async (IProjectRepository projects) => (await projects.ListAsync(token)).Select(ProjectDto.From));
    app.MapGet("/api/processes", () => Array.Empty<object>()); app.MapGet("/api/opencode/models", () => native.ListAvailableModelsAsync(token));
    app.MapGet("/api/opencode/status", () => new { state = "Connected" }); app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
string CommentPath(Guid id) => $"/api/plugins/git-changes/projects/{projectId}/comments/{id}";
async Task WaitReview(HttpClient http, JsonObject receipt)
{
    var id = receipt["jobId"]!.GetValue<string>();
    while (true)
    {
        var page = (await http.GetFromJsonAsync<RepositoryReviewState>($"/api/plugins/git-changes/projects/{projectId}/review/comments?directory=" + Uri.EscapeDataString(directory), token))!;
        if (page.LatestJob?.Id.ToString() == id && page.LatestJob.Status is "Completed" or "CompletedWithIssues") return;
        await Task.Delay(100, token);
    }
}
async Task<int> RunBrowser(ProcessStartInfo start)
{
    using var process = System.Diagnostics.Process.Start(start)!;
    try { await process.WaitForExitAsync(token); return process.ExitCode; }
    finally
    {
        if (!process.HasExited)
        {
            Console.Error.WriteLine($"Stopping owned browser fixture process {process.Id} after cancellation: {start.ArgumentList[0]}");
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
    }
}
CommentAction Action(RepositoryCommentView comment, string action, string text) => new(Guid.NewGuid(), action, comment.Revision, comment.LatestReply!.Sequence, text, "fixture/model", "careful", null);
async Task<RepositoryCommentView> Latest(HttpClient http, Guid id)
{
    var page = (await http.GetFromJsonAsync<RepositoryReviewState>($"/api/plugins/git-changes/projects/{projectId}/review/comments?directory=" + Uri.EscapeDataString(directory), token))!;
    return page.Items.Single(x => x.Id == id);
}
async Task<RepositoryCommentView> AddComment(IServiceProvider services, HttpClient http, string text, string path = "review.txt", int? endNumber = null)
{
    var diff = await services.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(directory, directory, "Unstaged", token); var file = diff.Files.Single(x => x.Path == path);
    var saved = await Post(http, $"/api/plugins/git-changes/projects/{projectId}/review/comments", new AddRepositoryComment(Guid.NewGuid(), directory, "Unstaged", file.Id, file.Version!, text, new("New", 1, endNumber)));
    return saved["comment"]!.Deserialize<RepositoryCommentView>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
async Task<JsonObject> Post(HttpClient http, string path, object request)
{ using var response = await http.PostAsJsonAsync(path, request, token); var text = await response.Content.ReadAsStringAsync(token); if (!response.IsSuccessStatusCode) throw new Exception(path + " " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
async Task Run(WebApplication app, Guid owner)
{ using var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(owner, token); await app.Services.GetRequiredService<DevelopmentAssignmentDriver>().TryRunAsync(projectId, owner, operation, operation.Token); }
async Task<TodoGraph.Infrastructure.Persistence.Entities.DevelopmentAssignmentRecord> Row(IServiceProvider services, long id)
{ await using var scope = services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().SingleAsync(x => x.Id == id, token); }
async Task<string> Git(params string[] args)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in args) start.ArgumentList.Add(arg); using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(token); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim(); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }
internal sealed record CommentAction(Guid RequestId, string Action, long ExpectedRevision, long ReplySequence, string Text, string Model, string? Variant, Guid? ExpectedRunId);
internal sealed class ReviewWire : IReadOnlyChatRuns
{
    public int Sends; public string LastContext = "";
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        await guard(); if (request.MaySubmit) { await beforeSubmit(); Sends++; } LastContext = request.Context;
        if (!request.InterruptOnFailure) throw new Exception("Reviewer omitted platform-owned failure cleanup");
        if (request.InstructionKey != "worktree-review" || !request.InputId.StartsWith("msg_worktree_review_")) throw new Exception("Historical review addressing changed.");
        var commentId = JsonNode.Parse(request.Context)!["commentId"]!.GetValue<Guid>();
        return JsonSerializer.Serialize(new RepositoryReviewAnswer(commentId, "Answered", "**Предложение**: изменить значение в review.txt на 4; unrelated.txt сохранить. Это предложение, код ещё не изменён."));
    }
}
internal sealed class ReviewExecutor : IDevelopmentExecutorAgent
{
    public int Sends; private readonly Dictionary<string, string> answers = [];
    public TaskCompletionSource? Hold = null;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<string> RunAsync(Guid chatId, string messageId, ProcessDto profile, string contract, string context, CancellationToken token)
    {
        if (!contract.Contains("USER-ACCEPTED") || !contract.Contains("Do not stage, commit, push")) throw new Exception("Missing actual pre-work acceptance instructions");
        if (!contract.Contains("Вывод по замечанию") || !contract.Contains("applicable checks support it") || !contract.Contains("not permission to close")) throw new Exception("Missing actual pre-work closure assessment instruction");
        Sends++; Started.TrySetResult(); if (Hold is { } hold) await hold.Task.WaitAsync(token);
        var data = JsonNode.Parse(context)!; var proposal = data["approvedContext"]!;
        await File.WriteAllTextAsync(Path.Combine(proposal["directory"]!.GetValue<string>(), "review.txt"), "value = 4\n", token);
        var answer = "{\"outcome\":\"Completed\",\"summary\":\"Согласованное значение изменено\",\"evidence\":\"Реальная запись/проверка файла в controlled executor fixture. Не native LLM tools.\"}";
        answers[messageId] = answer; return answer;
    }
    public Task<DevelopmentExecutorObservation> ObserveAsync(Guid chatId, string messageId, string directory, CancellationToken token) => Task.FromResult(new DevelopmentExecutorObservation(answers.GetValueOrDefault(messageId), false));
    public Task InterruptAsync(Guid chatId, CancellationToken token) => Task.CompletedTask;
}
