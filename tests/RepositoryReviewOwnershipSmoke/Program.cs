using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Api.Endpoints;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using Owner = TodoGraph.GitChangesPlugin;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = timeout.Token;
var root = Path.GetFullPath(Path.Combine("artifacts", "repository-review-ownership", Guid.NewGuid().ToString("N")));
var repository = Path.Combine(root, "repository"); Directory.CreateDirectory(repository);
var source = Path.Combine(root, "legacy.sqlite"); var pluginData = Path.Combine(root, "plugins"); var data = Path.Combine(pluginData, "git-changes");
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Ownership fixture"); await Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "review.txt"), "old first\nold second\n", token);
await Git("add", "."); await Git("commit", "-m", "baseline");
await File.WriteAllTextAsync(Path.Combine(repository, "review.txt"), "new first\nnew second\n", token);
var head = await Git("rev-parse", "HEAD"); var index = Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"), token));
await using var readers = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
var snapshot = await readers.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(repository, repository, "Unstaged", token);
var file = snapshot.Files.Single(); var project = Project.Create("Ownership fixture", repository); var projectId = project.Id;
var comments = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
var jobs = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
var items = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
var requestId = Guid.NewGuid(); var decisionId = Guid.NewGuid(); var jobRequestId = Guid.NewGuid(); var oldChat = Guid.NewGuid();
var address = Path.TrimEndingDirectorySeparator(repository) + '\0' + Path.TrimEndingDirectorySeparator(repository);
var legacyScope = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? address.ToUpperInvariant() : address)));
var add = new Owner.AddRepositoryComment(requestId, repository, "Unstaged", file.Id, file.Version!, "Оригинальный текст без пересказа", new("New", 1, 2));
var original = new Owner.RepositoryReviewTarget(snapshot.CapturedAt, "Unstaged", snapshot.BaseRef!, snapshot.BaseCommit, snapshot.Version!, file.Id,
    file.Path, file.OldPath, file.Status, file.Source, file.Kind, file.Message, file.Version!, new("New", 1, "new first\nnew second", 2));
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
await using (var db = LegacyDb())
{
    await db.Database.EnsureCreatedAsync(token); db.Projects.Add(project);
    for (var n = 0; n < comments.Length; n++)
        db.RepositoryReviewComments.Add(new() { Id = comments[n], Sequence = n + 10, ProjectId = projectId, Scope = legacyScope, RepositoryPath = repository,
            Directory = repository, RequestId = n == 0 ? requestId : Guid.NewGuid(), RequestJson = JsonSerializer.Serialize(add, web), Text = add.Text,
            TargetJson = JsonSerializer.Serialize(original, web), Patch = file.Patch, Revision = n == 0 ? 7 : 0, Resolved = n == 0, CreatedAt = snapshot.CapturedAt });
    db.RepositoryReviewDecisions.Add(new() { ProjectId = projectId, RequestId = decisionId, CommentId = comments[0], ExpectedRevision = 6, Revision = 7, Resolved = true, CreatedAt = snapshot.CapturedAt });
    db.RepositoryReviewJobs.Add(new() { Id = jobs[0], Sequence = 20, ProjectId = projectId, RequestId = Guid.NewGuid(), RequestJson = "historical-completed-request", Scope = "complete", Directory = repository,
        Model = "fixture/model", Status = "Completed", CreatedAt = snapshot.CapturedAt, CompletedAt = snapshot.CapturedAt });
    db.RepositoryReviewJobs.Add(new() { Id = jobs[1], Sequence = 21, ProjectId = projectId, RequestId = jobRequestId,
        RequestJson = JsonSerializer.Serialize(new Owner.StartRepositoryReview(jobRequestId, repository, "fixture/model"), web),
        Scope = legacyScope, ActiveScope = legacyScope, Directory = repository, Model = "fixture/model", Status = "Queued", CreatedAt = snapshot.CapturedAt });
    db.RepositoryReviewJobs.Add(new() { Id = jobs[2], Sequence = 22, ProjectId = projectId, RequestId = Guid.NewGuid(), RequestJson = "unknown-request",
        Scope = "unknown-scope", ActiveScope = "unknown-scope", Directory = repository, Model = "fixture/model", Status = "Running", CreatedAt = snapshot.CapturedAt });
    db.RepositoryReviewItems.Add(new() { Id = items[0], Sequence = 30, JobId = jobs[0], CommentId = comments[0], CommentRevision = 7,
        ContextJson = Context(comments[0]), Status = "Answered", ChatId = oldChat, Reply = "Точный старый ответ", CompletedAt = snapshot.CapturedAt });
    for (var n = 1; n <= 3; n++) db.RepositoryReviewItems.Add(new() { Id = items[n], Sequence = n + 30, JobId = jobs[1], CommentId = comments[n],
        ContextJson = Context(comments[n]), Status = new[] { "Pending", "CreatingChat", "Awaiting" }[n - 1], ChatId = n == 3 ? oldChat : null });
    db.RepositoryReviewItems.Add(new() { Id = items[4], Sequence = 34, JobId = jobs[2], CommentId = comments[4], ContextJson = "unparsed historical unknown context", Status = "UnknownNativeFence" });
    await db.SaveChangesAsync(token);
    foreach (var table in new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" })
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sqlite_sequence SET seq = {1000L} WHERE name = {table}", token);
}
var archiveBytes = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source, token)));
// Fixture-only offline freeze, before any owner host starts. Runtime receives only an
// assigned immutable snapshot, never a service capable of reading the host database.
var exported = await FreezeSnapshot();
var assignedFile = Path.Combine(root, "assigned-repository-review-v1.json");
await File.WriteAllTextAsync(assignedFile, exported.Json, new System.Text.UTF8Encoding(false), token);
var archive = new AssignedSnapshots(exported, assignedFile);
var authority = new Authority(projectId, repository); var sessions = new Sessions(); var assignments = new CaptureAssignments();
await using (var app = Build())
{
    string startupGuardContract;
    Check(!Directory.Exists(data), "Guard metadata regression starts before the owner data directory exists");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var guard = scope.ServiceProvider.GetRequiredService<IPluginAssignmentGuard>();
        startupGuardContract = guard.Contract;
        Check(guard.PluginId == "git-changes" && startupGuardContract == Owner.CommentWorkflow.AssignmentContract &&
            !Directory.Exists(data) && archive.Reads == 0 && archive.Describes == 0,
            "Exported guard resolves its exact contract before initialization without constructing persistence, opening/creating SQLite or reading imports");
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    var persistence = app.Services.GetRequiredService<Owner.RepositoryReviewPersistence>();
    Check(persistence.FileName == Path.Combine(data, "repository-reviews.sqlite"), "Generic configured host plugin data root keeps owner storage inside this isolated fixture, not real LOCALAPPDATA");
    await using (var db = persistence.Open())
    {
        Check(await db.RepositoryReviewComments.CountAsync(token) == 5 && await db.RepositoryReviewDecisions.CountAsync(token) == 1 &&
            await db.RepositoryReviewJobs.CountAsync(token) == 3 && await db.RepositoryReviewItems.CountAsync(token) == 5, "All four tables imported, with exact counts");
        Check((await db.ImportMarkers.SingleAsync(token)).Digest == exported.Sha256, "Validated archive digest committed with import marker");
        Check((await db.RepositoryReviewItems.OrderBy(x => x.Sequence).Select(x => x.Status).ToArrayAsync(token)).SequenceEqual(new[] { "Answered", "Pending", "CreatingChat", "Awaiting", "UnknownNativeFence" }), "All original durable phases imported unchanged before workers start");
        Check((await db.RepositoryReviewComments.OrderBy(x => x.Sequence).Select(x => x.Id).ToArrayAsync(token)).SequenceEqual(comments) &&
            (await db.RepositoryReviewJobs.OrderBy(x => x.Sequence).Select(x => x.Id).ToArrayAsync(token)).SequenceEqual(jobs) &&
            (await db.RepositoryReviewItems.OrderBy(x => x.Sequence).Select(x => x.Id).ToArrayAsync(token)).SequenceEqual(items), "IDs and sequence ordering preserved");
        Check((await db.RepositoryReviewComments.SingleAsync(x => x.Id == comments[0], token)).Revision == 7 &&
            (await db.RepositoryReviewItems.SingleAsync(x => x.Id == items[0], token)).ChatId == oldChat, "Revision and registered native chat address preserved");
    }
    var replay = await Post(http, OwnerPath("comments"), add);
    Check(replay["comment"]!["id"]!.GetValue<Guid>() == comments[0] && replay["patch"]!.GetValue<string>() == file.Patch, "Original add RequestId replays its exact historical comment and patch");
    var decision = await Post(http, OwnerPath("comments/" + comments[0] + "/decision"), new Owner.DecideRepositoryComment(decisionId, 6, true));
    Check(decision["revision"]!.GetValue<long>() == 7, "Historical decision receipt replays without incrementing revision");
    var receipt = await Post(http, OwnerPath("jobs"), new Owner.StartRepositoryReview(jobRequestId, repository, "fixture/model"));
    Check(receipt["jobId"]!.GetValue<Guid>() == jobs[1], "Historical queued job receipt replays without creating a second job");
    var replies = await http.GetFromJsonAsync<JsonObject>(OwnerPath("comments/" + comments[0] + "/replies"), token);
    Check(replies!["items"]![0]!["reply"]!.GetValue<string>() == "Точный старый ответ", "Original AI reply is not summarized or regenerated");
    using (var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = http.BaseAddress })
    {
        using var redirected = await noRedirect.GetAsync(LegacyPath("comments"), token);
        Check(redirected.StatusCode == HttpStatusCode.Gone && redirected.Headers.Location is null, "Legacy route is retired without a hardcoded owner redirect or database fallback");
    }
    var fresh = await Post(http, OwnerPath("comments"), add with { RequestId = Guid.NewGuid(), Text = "Новый комментарий после cutover" });
    var listed = await http.GetFromJsonAsync<JsonObject>(OwnerPath("comments") + "?directory=" + Uri.EscapeDataString(repository), token);
    Check(listed!["totalCount"]!.GetValue<int>() == 6 && listed["items"]!.AsArray().Any(x => x!["id"]!.GetValue<Guid>() == comments[0]), "Owner list preserves the historical worktree scope alongside new comments");
    await using (var db = persistence.Open()) Check((await db.RepositoryReviewComments.SingleAsync(x => x.Id == fresh["comment"]!["id"]!.GetValue<Guid>(), token)).Sequence > 1000,
        "Post-cutover sequence continues above archived deleted-row high-water mark");
    authority.Enabled = false;
    using (var disabled = await http.GetAsync(LegacyPath("comments") + "?directory=" + Uri.EscapeDataString(repository), token))
        Check(disabled.StatusCode == HttpStatusCode.Gone, "Retired legacy read cannot bypass disabled owner");
    using (var disabled = await http.PostAsJsonAsync(OwnerPath("comments"), add with { RequestId = Guid.NewGuid() }, token))
        Check(disabled.StatusCode == HttpStatusCode.Forbidden, "Disabled owner cannot write");
    try { await Run(app, jobs[1]); throw new Exception("Disabled worker admitted work"); } catch (UnauthorizedAccessException) { }
    Check(sessions.Creates == 0 && sessions.Submits == 0, "Disabled owner leaves native work and durable queue untouched");
    authority.Enabled = true;
    await Run(app, jobs[1]);
    Check(sessions.Creates == 1 && sessions.Submits == 1 && sessions.Recoveries == 1, "Pending submits once; CreatingChat creates nothing; Awaiting observes only its original input");
    var nativeCount = sessions.Submits; await Run(app, jobs[1]);
    Check(sessions.Submits == nativeCount && sessions.Creates == 1, "Reprocessing completed queue does not send/create again");
    await Run(app, jobs[2]);
    await using (var db = persistence.Open())
    {
        Check((await db.RepositoryReviewJobs.SingleAsync(x => x.Id == jobs[2], token)).ActiveScope == "unknown-scope" &&
            (await db.RepositoryReviewItems.SingleAsync(x => x.Id == items[4], token)).Status == "UnknownNativeFence", "Unknown native phase remains a blocking fence, not a fabricated completion");
        Check(await db.RepositoryReviewComments.CountAsync(token) == 6 && (await db.RepositoryReviewComments.SingleAsync(x => x.Id == comments[0], token)).Resolved, "Worker never silently closes/reopens comments");
    }
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var workflow = scope.ServiceProvider.GetRequiredService<Owner.CommentWorkflow>();
        var guard = scope.ServiceProvider.GetRequiredService<IPluginAssignmentGuard>();
        Check(System.Text.Encoding.UTF8.GetBytes(startupGuardContract).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(workflow.Contract)),
            "Pre-start export and actual workflow retain byte-identical assignment instructions");
        var reply = await scope.ServiceProvider.GetRequiredService<Owner.RepositoryReviewDbContext>().RepositoryReviewItems.AsNoTracking().SingleAsync(x => x.Id == items[1], token);
        await workflow.ActAsync(projectId, comments[1], new(Guid.NewGuid(), "Accept", 0, reply.Sequence, "Fixture explicit acceptance", "fixture/model"), token);
        var accepted = assignments.LastQueued ?? throw new Exception("Actual owner workflow did not queue its captured accepted proposal");
        await guard.ValidateAsync(projectId, accepted, true, token);
        Check(true, "Lazy exported guard delegates valid post-start validation to the actual persisted-acceptance/current-code workflow");
        try { await guard.ValidateAsync(projectId, accepted with { UserText = "Not the accepted human text" }, true, token); throw new Exception("Forged acceptance passed the exported guard"); }
        catch (InvalidOperationException) { Check(true, "Lazy exported guard still rejects mismatched explicit acceptance"); }
        var currentText = await File.ReadAllTextAsync(Path.Combine(repository, "review.txt"), token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(repository, "review.txt"), currentText + "fixture stale-code evidence\n", token);
            try { await guard.ValidateAsync(projectId, accepted, true, token); throw new Exception("Stale code passed the exported guard"); }
            catch (InvalidOperationException error) when (error.Message.Contains("Код изменился", StringComparison.Ordinal))
            { Check(true, "Lazy exported guard retains the actual SQLite/reply/current-Git-version validation after startup"); }
        }
        finally { await File.WriteAllTextAsync(Path.Combine(repository, "review.txt"), currentText, token); }
    }
    await app.StopAsync(token);
}
archive.FailPayloadRead = true;
await using (var app = Build())
{
    await app.StartAsync(token); await using var db = app.Services.GetRequiredService<Owner.RepositoryReviewPersistence>().Open();
    Check(archive.Reads == 1 && archive.Describes == 2 && await db.RepositoryReviewComments.CountAsync(token) == 6,
        "Restart checks assigned metadata only: no second payload read/reimport and no overwrite of later owner data");
    await app.StopAsync(token);
}
await using (var app = Build(withOwner: false))
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    using var missing = await http.GetAsync(LegacyPath("comments") + "?directory=" + Uri.EscapeDataString(repository), token);
    Check(missing.StatusCode == HttpStatusCode.Gone, "Missing owner has no legacy database fallback or owner-specific route integration"); await app.StopAsync(token);
}
await FailedImport(exported with { Sha256 = new string('0', 64) }, "bad-digest");
var corrupt = JsonNode.Parse(exported.Json)!.AsObject(); corrupt["items"]![0]!["commentId"] = Guid.NewGuid();
var corruptJson = corrupt.ToJsonString(web);
await FailedImport(exported with { Json = corruptJson, Sha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(corruptJson))) }, "invalid-reference");
await FailedImport(exported, "missing-assignment", service => service.Info = null, expectedReads: 0);
await FailedImport(exported, "wrong-import-id", service => service.Info = service.Info! with { ImportId = "another-format-v1" }, expectedReads: 0);
await FailedImport(exported, "byte-count-mismatch", service => service.Info = service.Info! with { Bytes = service.Info.Bytes + 1 });
await FailedImport(exported, "descriptor-payload-source-mismatch", service => service.Info = service.Info! with { SourceId = "another-assigned-source" });
await FailedImport(exported, "descriptor-payload-digest-mismatch", service => service.Info = service.Info! with { Sha256 = new string('0', 64) });
var emptyJson = JsonSerializer.Serialize(new { comments = Array.Empty<object>(), decisions = Array.Empty<object>(), jobs = Array.Empty<object>(), items = Array.Empty<object>(),
    sequences = new[] { new FixtureSequence("repository_review_comments", 0), new FixtureSequence("repository_review_jobs", 0), new FixtureSequence("repository_review_items", 0) } }, web);
var explicitEmpty = exported with { SourceId = "fixture-explicit-empty-source", Json = emptyJson, Sha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(emptyJson))) };
var emptyConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["GitChanges:DataDirectory"] = Path.Combine(root, "explicitly-assigned-empty") }).Build();
using (var empty = new Owner.RepositoryReviewPersistence(emptyConfig))
{
    var assigned = new FixedSnapshots(explicitEmpty); await empty.InitializeAsync(assigned, token);
    await using var db = empty.Open();
    Check(empty.Ready && assigned.Reads == 1 && !await db.RepositoryReviewComments.AnyAsync(token) && (await db.ImportMarkers.SingleAsync(token)).Comments == 0,
        "Explicitly assigned and validated empty archive is allowed; absence of an assignment is not converted into it");
}
var bindingConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["GitChanges:DataDirectory"] = data }).Build();
using (var bound = new Owner.RepositoryReviewPersistence(bindingConfig))
{
    var different = new FixedSnapshots(exported with { SourceId = "different-configured-archive" });
    try { await bound.InitializeAsync(different, token); throw new Exception("Store silently rebound to another archive"); }
    catch (IOException) { }
    await using var db = bound.Open();
    Check(!bound.Ready && different.Reads == 0 && await db.RepositoryReviewComments.CountAsync(token) == 6 && (await db.ImportMarkers.SingleAsync(token)).Digest == exported.Sha256,
        "Changed archive binding fails closed without overwriting the valid owner store or import marker");
}
using (var retained = new Owner.RepositoryReviewPersistence(bindingConfig))
{
    var changed = new FixedSnapshots(exported with { Sha256 = new string('0', 64) });
    try { await retained.InitializeAsync(changed, token); throw new Exception("Changed immutable assignment was silently accepted"); } catch (IOException) { }
    await using var db = retained.Open();
    Check(!retained.Ready && changed.Reads == 0 && await db.RepositoryReviewComments.CountAsync(token) == 6,
        "Changed assignment digest is rejected through metadata alone, never a second import into later owner data");
}
using (var retained = new Owner.RepositoryReviewPersistence(bindingConfig))
{
    var missing = new FixedSnapshots(exported) { Info = null };
    try { await retained.InitializeAsync(missing, token); throw new Exception("Missing existing assignment was treated as an empty archive"); } catch (IOException) { }
    await using var db = retained.Open();
    Check(!retained.Ready && missing.Reads == 0 && await db.RepositoryReviewComments.CountAsync(token) == 6 && await db.ImportMarkers.CountAsync(token) == 1,
        "Missing assignment preserves the imported store/marker and requests binding recovery, not an empty reimport");
}
var orphanConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["GitChanges:DataDirectory"] = Path.Combine(root, "unmarked-store") }).Build();
using (var orphan = new Owner.RepositoryReviewPersistence(orphanConfig))
{
    await using (var db = orphan.Open())
    {
        await db.Database.EnsureCreatedAsync(token);
        db.RepositoryReviewComments.Add(new() { Id = Guid.NewGuid(), ProjectId = projectId, RequestId = Guid.NewGuid(), Text = "Unmarked data must not be overwritten" });
        await db.SaveChangesAsync(token);
    }
    try { await orphan.InitializeAsync(new FixedSnapshots(exported), token); throw new Exception("Unmarked existing data was auto-merged"); } catch (IOException) { }
    await using var retained = orphan.Open();
    Check(!orphan.Ready && await retained.RepositoryReviewComments.CountAsync(token) == 1 && !await retained.ImportMarkers.AnyAsync(token),
        "Preexisting unmarked data is fenced, not auto-merged/reimported or discarded");
}
Check(archiveBytes == Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source, token))), "Legacy archive is byte-for-byte unchanged by migration, replay, worker and failures");
Check(await Git("rev-parse", "HEAD") == head && Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"), token)) == index &&
    await File.ReadAllTextAsync(Path.Combine(repository, "review.txt"), token) == "new first\nnew second\n", "Actual Git HEAD/index/worktree untouched by review ownership workflows");
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, exported.SourceId, archiveDigest = exported.Sha256,
    imported = new { comments = 5, decisions = 1, jobs = 3, items = 5 }, latestComments = 6, sessions.Creates, sessions.Submits, sessions.Recoveries,
    archiveUnchanged = true, gitUnchanged = true, actualSqliteHttpGit = true, controlledPublicSessionSeam = true,
    isolatedHost = false, nativeProvider = false, browser = false }, web), token);
Console.WriteLine("PASS ownership storage/HTTP/real Git with controlled public session seam; NOT isolated ALC/native-provider/browser proof. " + root);

WebApplication Build(bool withOwner = true)
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["Plugins:DataDirectory"] = pluginData;
    builder.Services.AddSingleton<IPluginImportSnapshots>(archive).AddSingleton<IPluginProjectContext>(authority)
        .AddSingleton<IPluginProjectScope>(authority).AddSingleton<IPluginProjectSettings>(authority).AddSingleton<IPluginProjectAvailability>(authority)
        .AddSingleton<IChatSessions>(sessions).AddSingleton<IReadOnlyChatRuns>(sessions).AddSingleton<IPluginApprovedAssignments>(assignments).AddGitWorkspaces();
    if (withOwner)
    {
        new Owner.ChangesPlugin().ConfigureServices(builder.Services);
        builder.Services.RemoveAll<IHostedService>(); builder.Services.AddHostedService<Owner.RepositoryReviewStartup>(); // Deterministic, explicit queue ticks below.
    }
    var app = builder.Build(); app.MapRepositoryReviewEndpoints();
    if (withOwner)
    {
        var group = app.MapGroup("/api/plugins/git-changes");
        group.AddEndpointFilter(async (context, next) => authority.Enabled ? await next(context) : Results.StatusCode(403));
        new Owner.ChangesPlugin().MapEndpoints(group);
    }
    return app;
}
TodoGraphDbContext LegacyDb() => new(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + source + ";Pooling=False").Options);
string OwnerPath(string suffix) => $"/api/plugins/git-changes/projects/{projectId}/review/" + suffix;
string LegacyPath(string suffix) => $"/api/projects/{projectId}/git/review/" + suffix;
string Context(Guid id) => new JsonObject { ["commentId"] = id, ["original"] = new JsonObject { ["text"] = add.Text,
    ["target"] = JsonSerializer.SerializeToNode(original, web), ["patch"] = file.Patch }, ["current"] = new JsonObject { ["file"] = JsonSerializer.SerializeToNode(file, web) } }.ToJsonString(web);
async Task Run(WebApplication app, Guid id)
{ await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<Owner.RepositoryReviewRunner>().ProcessAsync(id, token); }
async Task<JsonObject> Post(HttpClient http, string uri, object body)
{ using var response = await http.PostAsJsonAsync(uri, body, token); var text = await response.Content.ReadAsStringAsync(token); if (!response.IsSuccessStatusCode) throw new Exception(uri + " " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
async Task FailedImport(PluginImportSnapshot snapshot, string name, Action<FixedSnapshots>? configure = null, int expectedReads = 1)
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["GitChanges:DataDirectory"] = Path.Combine(root, name) }).Build();
    using var store = new Owner.RepositoryReviewPersistence(config);
    var assigned = new FixedSnapshots(snapshot); configure?.Invoke(assigned);
    try { await store.InitializeAsync(assigned, token); throw new Exception("Invalid snapshot was accepted"); }
    catch (Exception error) when (error is IOException or DbUpdateException) { }
    await using var db = store.Open();
    Check(!store.Ready && assigned.Reads == expectedReads && !await db.ImportMarkers.AnyAsync(token) && !await db.RepositoryReviewComments.AnyAsync(token) && !await db.RepositoryReviewItems.AnyAsync(token), name + " fails closed and atomically rolls back without a misleading import marker");
}
async Task<PluginImportSnapshot> FreezeSnapshot()
{
    var connection = new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
    await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(connection.ToString()).Options);
    await db.Database.OpenConnectionAsync(token);
    await using var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
    await using var attached = await db.Database.UseTransactionAsync(transaction, token);
    var sequences = new List<FixtureSequence>();
    foreach (var table in new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" })
    {
        var values = await db.Database.SqlQuery<long>($"SELECT seq AS Value FROM sqlite_sequence WHERE name = {table}").ToArrayAsync(token);
        sequences.Add(new(table, values.SingleOrDefault()));
    }
    var json = JsonSerializer.Serialize(new {
        comments = await db.RepositoryReviewComments.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token),
        decisions = await db.RepositoryReviewDecisions.AsNoTracking().OrderBy(x => x.ProjectId).ThenBy(x => x.RequestId).ToArrayAsync(token),
        jobs = await db.RepositoryReviewJobs.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token),
        items = await db.RepositoryReviewItems.AsNoTracking().OrderBy(x => x.Sequence).ToArrayAsync(token), sequences = sequences.ToArray() }, web);
    await transaction.CommitAsync(token);
    return new(Owner.RepositoryReviewPersistence.ImportId, "fixture-source:" + Guid.NewGuid().ToString("N"),
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json))), json);
}
async Task<string> Git(params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); if (process.ExitCode != 0) throw new Exception(await error); return (await output).Trim();
}
static void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS " + label); }

sealed record FixtureSequence(string Name, long Value);
sealed class FixedSnapshots(PluginImportSnapshot snapshot) : IPluginImportSnapshots
{
    public int Reads;
    public PluginImportSnapshotInfo? Info = new(snapshot.ImportId, snapshot.SourceId, snapshot.Sha256, System.Text.Encoding.UTF8.GetByteCount(snapshot.Json));
    public Task<PluginImportSnapshotInfo?> DescribeAsync(string importId, CancellationToken token)
    {
        if (importId != Owner.RepositoryReviewPersistence.ImportId) throw new Exception("Unexpected import format key");
        token.ThrowIfCancellationRequested(); return Task.FromResult(Info);
    }
    public Task<PluginImportSnapshot> ReadAsync(string importId, CancellationToken token)
    {
        if (importId != Owner.RepositoryReviewPersistence.ImportId) throw new Exception("Unexpected import format key");
        token.ThrowIfCancellationRequested(); Reads++; return Task.FromResult(snapshot);
    }
}
sealed class AssignedSnapshots(PluginImportSnapshot snapshot, string file) : IPluginImportSnapshots
{
    private readonly PluginImportSnapshotInfo info = new(snapshot.ImportId, snapshot.SourceId, snapshot.Sha256, System.Text.Encoding.UTF8.GetByteCount(snapshot.Json));
    public int Reads; public int Describes; public bool FailPayloadRead;
    public Task<PluginImportSnapshotInfo?> DescribeAsync(string importId, CancellationToken token)
    {
        if (importId != snapshot.ImportId) throw new Exception("Unexpected import format key");
        token.ThrowIfCancellationRequested(); Describes++;
        return Task.FromResult<PluginImportSnapshotInfo?>(info);
    }
    public async Task<PluginImportSnapshot> ReadAsync(string importId, CancellationToken token)
    {
        if (importId != snapshot.ImportId) throw new Exception("Unexpected import format key");
        if (FailPayloadRead) throw new Exception("Snapshot payload must not be read after the durable import marker");
        Reads++; return snapshot with { Json = await File.ReadAllTextAsync(file, token) };
    }
}
sealed class Authority(Guid project, string directory) : IPluginProjectContext, IPluginProjectScope, IPluginProjectSettings, IPluginProjectAvailability
{
    public bool Enabled = true;
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == project ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid id, string worktree, CancellationToken token) => Task.CompletedTask;
    public bool Allows(string plugin, Guid id) => plugin == "git-changes" && id == project;
    public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Enabled ? new HashSet<string>() : new HashSet<string> { "git-changes" });
    public Task SetEnabledAsync(Guid id, string plugin, bool enabled, CancellationToken token) { Enabled = enabled; return Task.CompletedTask; }
    public Task<bool> EnabledAsync(string plugin, Guid id, CancellationToken token) => Task.FromResult(Allows(plugin, id) && Enabled);
}
sealed class Sessions : IChatSessions, IReadOnlyChatRuns
{
    public int Creates; public int Submits; public int Recoveries;
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) { Creates++; return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        await guard();
        if (!request.InterruptOnFailure) throw new Exception("Migrated review must opt into platform-owned awaited failure interruption");
        if (request.InstructionKey != "worktree-review" || !request.InputId.StartsWith("msg_worktree_review_")) throw new Exception("Historical native addressing changed");
        if (request.MaySubmit) { await beforeSubmit(); Submits++; } else Recoveries++;
        var comment = JsonNode.Parse(request.Context)!["commentId"]!.GetValue<Guid>();
        return JsonSerializer.Serialize(new { commentId = comment, outcome = "Answered", reply = "Адресный ответ; изменений кода нет." });
    }
}
sealed class CaptureAssignments : IPluginApprovedAssignments
{
    public ApprovedPluginAssignment? LastQueued;
    public Task<Guid?> CurrentRunAsync(Guid projectId, string directory, CancellationToken token) => Task.FromResult<Guid?>(null);
    public Task<JsonObject> QueueAsync(Guid projectId, ApprovedPluginAssignment request, CancellationToken token)
    {
        // Controlled public assignment seam only; no executor/native side effect. The
        // production owner workflow still persists and validates the actual acceptance.
        token.ThrowIfCancellationRequested(); LastQueued = request;
        return Task.FromResult(new JsonObject { ["id"] = 1L, ["requestId"] = request.RequestId.ToString(), ["status"] = "Queued" });
    }
    public Task<JsonObject> ReadAsync(Guid projectId, string pluginId, long id, CancellationToken token) => throw new NotSupportedException();
    public Task<JsonObject> ControlAsync(Guid projectId, string pluginId, long id, Guid requestId, string action, int revision, CancellationToken token) => throw new NotSupportedException();
}
