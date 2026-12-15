using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModuleContracts.Plugins;
using TodoGraph.Api.RepositoryReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Path.GetFullPath(args.Single());
var database = Path.Combine(root, "data", "legacy.sqlite"); Directory.CreateDirectory(Path.GetDirectoryName(database)!);
var token = CancellationToken.None;
await using (var db = Open())
{
    await db.Database.MigrateAsync(token);
    var registered = TodoGraph.Domain.Projects.Project.Create("Import snapshot fixture", root); db.Projects.Add(registered);
    var project = registered.Id; var comment = Guid.NewGuid(); var job = Guid.NewGuid();
    db.RepositoryReviewComments.Add(new() { Id = comment, Sequence = 12, ProjectId = project, Scope = "scope", RepositoryPath = root,
        Directory = root, RequestId = Guid.NewGuid(), RequestJson = "{\"original\":true}", Text = "Исходный текст", TargetJson = "{}", Patch = "patch", CreatedAt = DateTimeOffset.UtcNow });
    db.RepositoryReviewDecisions.Add(new() { ProjectId = project, RequestId = Guid.NewGuid(), CommentId = comment, Revision = 3, ExpectedRevision = 2, CreatedAt = DateTimeOffset.UtcNow });
    db.RepositoryReviewJobs.Add(new() { Id = job, Sequence = 22, ProjectId = project, RequestId = Guid.NewGuid(), RequestJson = "original-job", Scope = "scope", Directory = root, Model = "fixture/model", Status = "Running", CreatedAt = DateTimeOffset.UtcNow });
    db.RepositoryReviewItems.Add(new() { Id = Guid.NewGuid(), Sequence = 32, JobId = job, CommentId = comment, ContextJson = "original-context", Status = "UnknownNativeFence", Reply = "Старый ответ" });
    await db.SaveChangesAsync();
    foreach (var table in new[] { "repository_review_comments", "repository_review_jobs", "repository_review_items" })
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sqlite_sequence SET seq = {1000L} WHERE name = {table}");
}
SqliteConnection.ClearAllPools();
var original = SHA256.HashData(await File.ReadAllBytesAsync(database));
LegacyRepositoryReviewSnapshot archive;
await using (var db = Open()) archive = await new LegacyRepositoryReviewMigration(db).ExportAsync(token);
var afterExport = SHA256.HashData(await File.ReadAllBytesAsync(database));
Check(original.SequenceEqual(afterExport), "offline export leaves the original SQLite file byte-exact");
var body = JsonNode.Parse(archive.Json)!;
foreach (var name in new[] { "comments", "decisions", "jobs", "items" }) Check(body[name]!.AsArray().Count == 1, "archive retains " + name);
Check(body["sequences"]!.AsArray().All(x => x!["value"]!.GetValue<long>() == 1000), "deleted-row high-water marks retained");
Check(body["items"]![0]!["status"]!.GetValue<string>() == "UnknownNativeFence", "unknown native phase retained");
var store = new PluginImportSnapshotStore(database);
var snapshot = new PluginImportSnapshot("repository-review-v1", archive.SourceId, archive.Sha256, archive.Json);
const string recipient = "import-proof"; var operation = Guid.NewGuid();
Check(await store.DescribeAsync(recipient, null, snapshot.ImportId, token) is null, "missing assignment is null, not empty JSON");
await Fails(() => store.ReadAsync(recipient, null, snapshot.ImportId, token), "missing Read fails");
await Fails(() => store.AssignAsync(recipient, Guid.NewGuid(), null, operation, snapshot, token), "global source cannot be assigned to project owner");
await Fails(() => store.AssignAsync("bad-digest-proof", null, null, operation, snapshot with { Sha256 = new string('0', 64) }, token), "input digest mismatch rejected before assignment");
var receipt = await store.AssignAsync(recipient, null, null, operation, snapshot, token);
var receiptBytes = await File.ReadAllBytesAsync(receipt.ReceiptPath);
Check((await store.AssignAsync(recipient, null, null, operation, snapshot, token)) == receipt, "exact operation replay returns existing receipt");
var replayReceiptBytes = await File.ReadAllBytesAsync(receipt.ReceiptPath);
Check(receiptBytes.SequenceEqual(replayReceiptBytes), "replay does not rewrite metadata");
Check(await store.ReadAsync(recipient, null, snapshot.ImportId, token) == snapshot, "immutable UTF-8 JSON/digest/source roundtrip");
Check(await store.DescribeAsync("foreign-proof", null, snapshot.ImportId, token) is null, "foreign caller cannot discover assignment");
await Fails(() => store.ReadAsync("foreign-proof", null, snapshot.ImportId, token), "foreign caller cannot read");
var copied = Path.Combine(store.Root, "copied-proof", snapshot.ImportId); Directory.CreateDirectory(copied);
foreach (var file in Directory.GetFiles(Path.GetDirectoryName(receipt.ReceiptPath)!)) File.Copy(file, Path.Combine(copied, Path.GetFileName(file)));
await Fails(() => store.DescribeAsync("copied-proof", null, snapshot.ImportId, token), "copied foreign header cannot impersonate another recipient");
await Fails(() => store.ReadAsync(recipient, Guid.NewGuid(), snapshot.ImportId, token), "foreign owner cannot read");
await Fails(() => store.AssignAsync(recipient, null, null, Guid.NewGuid(), snapshot, token), "different operation cannot replace assignment");
await Fails(() => store.AssignAsync(recipient, null, null, operation, snapshot with { SourceId = "changed-source" }, token), "changed replay rejected");
foreach (var id in new[] { "../other", "x/y", "x\\y", "x:ads", "..", "UPPER", "trailing\n" })
    await Fails(() => store.ReadAsync(recipient, null, id, token), "unsafe literal rejected: " + id);
var pending = Path.Combine(store.Root, "partial-proof", snapshot.ImportId + ".pending"); Directory.CreateDirectory(pending);
await Fails(() => store.DescribeAsync("partial-proof", null, snapshot.ImportId, token), "partial assignment is explicit failure");
await Fails(() => store.AssignAsync("partial-proof", null, null, operation, snapshot, token), "partial assignment preserved");
var tampered = await store.AssignAsync("tamper-proof", null, null, Guid.NewGuid(), snapshot, token);
var payload = Path.Combine(Path.GetDirectoryName(tampered.ReceiptPath)!, "snapshot.json");
var corrupt = Encoding.UTF8.GetBytes(snapshot.Json); corrupt[0] ^= 1; await File.WriteAllBytesAsync(payload, corrupt);
await Fails(() => store.ReadAsync("tamper-proof", null, snapshot.ImportId, token), "same-size payload tampering rejected");
var metadata = JsonNode.Parse(await File.ReadAllTextAsync(tampered.ReceiptPath))!; metadata["bytes"] = PluginImportSnapshotStore.MaximumBytes + 1;
await File.WriteAllTextAsync(tampered.ReceiptPath, metadata.ToJsonString());
await Fails(() => store.DescribeAsync("tamper-proof", null, snapshot.ImportId, token), "oversized descriptor rejected before payload materialization");
await File.WriteAllTextAsync(tampered.ReceiptPath, new string('x', PluginImportSnapshotStore.MetadataBytes + 1));
await Fails(() => store.DescribeAsync("tamper-proof", null, snapshot.ImportId, token), "oversized metadata rejected before JSON materialization");
var missing = await store.AssignAsync("missing-proof", null, null, Guid.NewGuid(), snapshot, token);
File.Move(Path.Combine(Path.GetDirectoryName(missing.ReceiptPath)!, "snapshot.json"), Path.Combine(root, "preserved-missing-payload.json"));
await Fails(() => store.DescribeAsync("missing-proof", null, snapshot.ImportId, token), "missing payload is failure, not unassigned");
var invalidUtf8 = await store.AssignAsync("utf8-proof", null, null, Guid.NewGuid(), snapshot, token);
var invalidBytes = new byte[] { 0xff };
var invalidHeader = JsonNode.Parse(await File.ReadAllTextAsync(invalidUtf8.ReceiptPath))!;
invalidHeader["bytes"] = 1; invalidHeader["sha256"] = Convert.ToHexString(SHA256.HashData(invalidBytes));
await File.WriteAllBytesAsync(Path.Combine(Path.GetDirectoryName(invalidUtf8.ReceiptPath)!, "snapshot.json"), invalidBytes);
await File.WriteAllTextAsync(invalidUtf8.ReceiptPath, invalidHeader.ToJsonString());
await Fails(() => store.ReadAsync("utf8-proof", null, snapshot.ImportId, token), "invalid UTF-8 rejected even with matching digest and size");
await Reparse();
await ConfiguredAlias();

// Actual collectible private host, startup read before Running, SDK snapshot retained by private worker.
var package = Path.Combine(root, "plugins", recipient); Directory.CreateDirectory(package);
foreach (var file in Directory.GetFiles(Path.Combine(root, "fixture"))) File.Copy(file, Path.Combine(package, Path.GetFileName(file)));
var manifest = new PluginManifest(recipient, "Import proof", "1.0.0", 1, "ImportFixture.dll", [], []) { RuntimeMode = "isolated-v1" };
await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), "{\"projectId\":null,\"projectName\":null}");
var proof = Path.Combine(root, "startup-proof.json");
var services = new ServiceCollection().AddLogging(); services.AddPluginImportSnapshots(database);
services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ImportProof"] = proof }).Build());
var catalog = PluginCatalog.Discover(services, Path.Combine(root, "plugins"), NullLogger.Instance);
await using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
{
    Check(provider.GetService<IPluginImportSnapshots>() is null, "root has no spoofable ambient caller service");
    for (var i = 0; i < 6; i++)
    {
        var weak = StartAndRelease(catalog, manifest, package, provider.GetRequiredService<IServiceScopeFactory>());
        Check(await File.ReadAllTextAsync(proof) == archive.Json, "actual private worker read assigned snapshot during own startup");
        for (var attempt = 0; attempt < 30 && weak.IsAlive; attempt++) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Delay(50); }
        Check(!weak.IsAlive, "private generation collected after retaining SDK snapshot, cycle " + i);
    }
    await using var scope = new IsolatedHostScope(provider.GetRequiredService<IServiceScopeFactory>());
    var bound = new IsolatedPluginImportSnapshots(scope, recipient, package, null);
    await File.WriteAllTextAsync(Path.Combine(package, "disabled"), "owned fixture");
    await Fails(() => bound.ReadAsync(snapshot.ImportId, token), "disabled actual installation cannot read assigned data");
    File.Move(Path.Combine(package, "disabled"), Path.Combine(root, "preserved-disabled-marker"));
    await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = Guid.NewGuid(), projectName = "foreign" }));
    await Fails(() => bound.ReadAsync(snapshot.ImportId, token), "caller wrapper rechecks actual installation ownership");
}
await Cli();
Console.WriteLine("PASS: read-only SQLite extraction, immutable caller-scoped snapshots, bounds/identity/replay/tamper/partial/reparse; own startup and 6 collections; offline CLI admission fixture (positive result/blocker reported above).");
Console.WriteLine("Evidence: " + root);

TodoGraphDbContext Open() => new(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + database).Options);
async Task Reparse()
{
    var target = Path.Combine(root, "link-target"); Directory.CreateDirectory(target);
    var link = Path.Combine(store.Root, "linked-proof");
    if (OperatingSystem.IsWindows())
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = false, ArgumentList = { "/c", "mklink", "/J", link, target } })!;
        await p.WaitForExitAsync(); Check(p.ExitCode == 0, "owned junction fixture created");
    }
    else Directory.CreateSymbolicLink(link, target);
    await Fails(() => store.DescribeAsync("linked-proof", null, snapshot.ImportId, token), "reparse storage rejected");
    Check(!Directory.EnumerateFileSystemEntries(target).Any(), "reparse target untouched");
}

async Task ConfiguredAlias()
{
    var alias = Path.Combine(root, "configured-data-alias");
    if (OperatingSystem.IsWindows())
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = false, ArgumentList = { "/c", "mklink", "/J", alias, Path.GetDirectoryName(database)! } })!;
        await p.WaitForExitAsync(); Check(p.ExitCode == 0, "configured-root junction created in owned fixture");
    }
    else Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(database)!);
    var aliasDatabase = Path.Combine(alias, Path.GetFileName(database));
    var aliased = new PluginImportSnapshotStore(aliasDatabase);
    Check(aliased.Root == store.Root && await aliased.ReadAsync(recipient, null, snapshot.ImportId, token) == snapshot,
        "only the explicitly configured DB-parent alias resolves to canonical durable snapshot storage");
    await using var aliasedDb = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + aliasDatabase).Options);
    var exported = await new LegacyRepositoryReviewMigration(aliasedDb).ExportAsync(token);
    Check(exported.Json == archive.Json && exported.SourceId != archive.SourceId,
        "approved database address follows root junction read-only; SourceId stays bound to configured address");
    await Fails(() => aliased.DescribeAsync("linked-proof", null, snapshot.ImportId, token), "configured-root permission does not allow nested import symlinks");
    await using var configuredServices = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["Plugins:ImportSnapshotsDirectory"] = aliased.Root }).Build()).AddConfiguredPluginImportSnapshots().BuildServiceProvider();
    Check(configuredServices.GetRequiredService<PluginImportSnapshotStore>().Root == store.Root,
        "generic configured registration resolves owned snapshot root without AppHost/default user data");
    await using var missingConfiguration = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
        .AddConfiguredPluginImportSnapshots().BuildServiceProvider();
    await Fails(() => Task.FromResult(missingConfiguration.GetRequiredService<PluginImportSnapshotStore>()), "missing generic configuration does not fall back to user data");
}

async Task Cli()
{
    // Copy build output into an OWNED deployment-shaped fixture: production locks, app stop,
    // installed packages and database are never touched. CLI derives its lock root from its DLL.
    var fixtureRoot = Path.Combine(root, "cli"); var app = Path.Combine(fixtureRoot, "artifacts", "todo-graph"); Directory.CreateDirectory(app);
    var bin = Path.GetFullPath(Path.Combine("src", "AppHost", "bin", "Release", "net10.0"));
    CopyTree(bin, app);
    var cliDb = Path.Combine(fixtureRoot, "data", "legacy.sqlite"); Directory.CreateDirectory(Path.GetDirectoryName(cliDb)!); File.Copy(database, cliDb);
    var op = Guid.NewGuid(); var session = "import-fixture-" + op.ToString("N"); var secret = Guid.NewGuid().ToString("N");
    var transaction = Path.Combine(fixtureRoot, "artifacts", "plugin-installation", op.ToString("N"));
    var staged = Path.Combine(transaction, "package"); Directory.CreateDirectory(staged);
    await File.WriteAllTextAsync(Path.Combine(staged, "plugin.json"), "{\"id\":\"cli-proof\",\"assembly\":\"MUST-NOT-LOAD.dll\"}");
    await File.WriteAllTextAsync(Path.Combine(staged, PluginInstallation.FileName), "{\"projectId\":null,\"projectName\":null}");
    var cliOp = op.ToString("D");
    var denied = await RunCli(false); Check(denied.ExitCode != 0, "CLI denies plain flags without actively held updater admission");
    using var update = Held(Path.Combine(fixtureRoot, "artifacts", "todograph-update.lock"), new { sessionId = session, processId = Environment.ProcessId, hostName = Environment.MachineName, mode = "Exclusive" });
    using var verify = Held(Path.Combine(fixtureRoot, "artifacts", "build-test.lock"), new { sessionId = session, processId = Environment.ProcessId, hostName = Environment.MachineName, mode = "Exclusive" });
    using var admission = Held(Path.Combine(transaction, "import-admission.json"), new { operationId = op, recipient = "cli-proof", ownerProjectId = (Guid?)null,
        source = "repository-review-v1", database = cliDb, packageDirectory = staged, sessionId = session, processId = Environment.ProcessId, applicationStopped = true, secret });
    var other = await RunCli(true, differentDb: true); Check(other.ExitCode != 0, "CLI rejects arbitrary database path");
    try { using var probe = new TcpListener(IPAddress.Loopback, 5207); probe.Start(); probe.Stop(); }
    catch (SocketException)
    {
        Console.WriteLine("BLOCKED positive CLI fixture: port 5207 is occupied. The real application was not stopped; negative CLI/store/startup/collection checks still ran.");
        return;
    }
    var accepted = await RunCli(true); Check(accepted.ExitCode == 0, "CLI prepares under fixture-only updater locks: " + accepted.Error);
    var replay = await RunCli(true); Check(replay.ExitCode == 0 && replay.Output == accepted.Output, "CLI exact replay returns unchanged receipt");
    using var sqlite = new SqliteConnection("Data Source=" + cliDb + ";Mode=ReadOnly"); await sqlite.OpenAsync(); using var query = sqlite.CreateCommand();
    query.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('chats','git_workspace_connections')";
    Check(Convert.ToInt32(await query.ExecuteScalarAsync()) == 0, "CLI does not initialize SessionManagement/GitWorkspaces schemas");
    Check(!File.Exists(Path.Combine(app, "plugins", "MUST-NOT-LOAD.dll")), "CLI succeeds without executable plugin DLL");
    async Task<(int ExitCode, string Output, string Error)> RunCli(bool permitted, bool differentDb = false)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { Path.Combine(app, "TodoGraph.Api.dll"), "plugin-import", "prepare", "--source", "repository-review-v1", "--recipient", "cli-proof", "--operation-id", cliOp }) start.ArgumentList.Add(arg);
        if (differentDb) { start.ArgumentList.Add("--database"); start.ArgumentList.Add(database); }
        start.Environment["TODO_GRAPH_DB"] = cliDb; start.Environment["TODOGRAPH_IMPORT_ADMISSION_SECRET"] = permitted ? secret : "";
        start.Environment["Plugins__ImportSnapshotsDirectory"] = Path.Combine(fixtureRoot, "data", "plugin-imports");
        start.Environment["Plugins__DataDirectory"] = Path.Combine(fixtureRoot, "data", "plugins");
        start.Environment["BOY_SCOUT_UPDATE_SESSION"] = permitted ? session : ""; start.Environment["BOY_SCOUT_VERIFY_SESSION"] = permitted ? session : ""; start.Environment["BOY_SCOUT_UPDATE_MODE"] = "Exclusive";
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        var result = (process.ExitCode, await output, await error);
        await File.AppendAllTextAsync(Path.Combine(fixtureRoot, "cli.log"), result.Item2 + result.Item3); return result;
    }
}
static FileStream Held(string path, object value)
{
    var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    stream.Write(JsonSerializer.SerializeToUtf8Bytes(value)); stream.Flush(true); return stream;
}
static void CopyTree(string from, string to)
{
    foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    foreach (var directory in Directory.GetDirectories(from)) { var child = Path.Combine(to, Path.GetFileName(directory)); Directory.CreateDirectory(child); CopyTree(directory, child); }
}
[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference StartAndRelease(PluginCatalog catalog, PluginManifest manifest, string package, IServiceScopeFactory scopes)
{
    var generation = IsolatedPluginGeneration.Load(catalog, manifest, package, scopes);
    try { generation.StartAsync(manifest, CancellationToken.None).GetAwaiter().GetResult(); generation.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); return generation.Context; }
    finally { generation.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
static async Task Fails(Func<Task> action, string message)
{
    try { await action(); } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException) { Console.WriteLine("PASS " + message); return; }
    throw new Exception("Expected explicit failure: " + message);
}
