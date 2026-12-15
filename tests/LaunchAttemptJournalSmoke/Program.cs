using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
if (args is ["--installed-schema", var evidence])
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_SESSION"))) throw new Exception("Installed check requires lifecycle then build/test locks; use invoke-update.ps1.");
    var installedDatabase = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
    installedDatabase = string.IsNullOrWhiteSpace(installedDatabase)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db") : Path.GetFullPath(installedDatabase);
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = installedDatabase, Mode = SqliteOpenMode.ReadOnly }.ToString());
    await connection.OpenAsync(token);
    async Task<object?> Read(string sql) { await using var command = connection.CreateCommand(); command.CommandText = sql; return await command.ExecuteScalarAsync(token); }
    Check(Convert.ToInt64(await Read("SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddApplicationLaunchAttempts'")) == 1, "Installed migration not applied");
    var schema = (string?)await Read("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'application_launch_attempts'");
    Check(schema is not null && schema.Contains("CK_application_launch_attempts_State", StringComparison.Ordinal), "Installed journal schema missing state constraint");
    var index = (string?)await Read("SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'UX_application_launch_attempts_ActiveOwner'");
    Check(index is not null && index.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) && index.Contains("WHERE", StringComparison.OrdinalIgnoreCase), "Installed active-owner index missing");
    var identities = new Dictionary<string, string>();
    foreach (var (assembly, source) in new[] { ("TodoGraph.Module.dll", "src/TodoGraph.Api"), ("TodoGraph.Infrastructure.dll", "src/TodoGraph.Infrastructure") })
    {
        string Hash(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
        identities[assembly] = Hash(Path.Combine("artifacts", "todo-graph", assembly));
        Check(identities[assembly] == Hash(Path.Combine(source, "bin", "Release", "net10.0", assembly)), "Installed DLL identity mismatch: " + assembly);
    }
    Directory.CreateDirectory(evidence);
    await File.WriteAllTextAsync(Path.Combine(evidence, "schema-result.json"), JsonSerializer.Serialize(new
        { passed = true, readOnly = true, database = installedDatabase, schema, index, attempts = await Read("SELECT COUNT(*) FROM application_launch_attempts"), identities }, json), token);
    Console.WriteLine("PASS installed read-only schema/migration/API+Infrastructure identity: " + Path.GetFullPath(evidence));
    return;
}
if (args is ["--abandon-dispatch", var childDatabase, var intentFile])
{
    await using var child = Build(childDatabase);
    var store = child.GetRequiredService<ApplicationLaunchAttempts>();
    var childIntent = JsonSerializer.Deserialize<ApplicationLaunchIntent>(await File.ReadAllTextAsync(intentFile, token), json)!;
    var attempt = await store.ReserveAsync("journal-fixture", 1, childIntent, token);
    await store.BeginDispatchAsync(attempt.Key, token);
    // No executor or managed process is involved. Persist the pre-callback boundary then terminate this owner.
    return;
}
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-attempt-journal", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var path = Path.Combine(output, "fixture.db");
var checks = new List<string>();
var project = Project.Create("Durable launch fixture", Path.Combine(output, "project")); Directory.CreateDirectory(project.FullPath);
var other = Project.Create("Other project", Path.Combine(output, "other")); Directory.CreateDirectory(other.FullPath);
var task = NewTask(project, "First task"); var second = NewTask(project, "Independent task"); var foreign = NewTask(other, "Other task");
var profiles = new ApplicationProfileStore(Path.Combine(output, "unused-legacy"));
var saved = profiles.Write(project, new ApplicationProfile([new("api", ".", "throw 'Fixture only; must never execute'", [21081]), new("web", ".", "throw 'Fixture only; must never execute'", [21082])]));
var services = ApplicationLaunchProviderRequests.Capture(project, task, task.WorktreePath!, saved);
var preset = new ApplicationPresetOrigin(Guid.NewGuid(), "Saved preset", 7);
var intent = new ApplicationLaunchIntent(services, preset);
var fingerprint = Fingerprint();
await using (var provider = Build(path))
{
    await using (var scope = provider.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(!db.Database.HasPendingModelChanges(), "Migration model drift");
        var previous = db.Database.GetMigrations().TakeWhile(id => !id.EndsWith("_AddApplicationLaunchAttempts", StringComparison.Ordinal)).Last();
        await db.GetService<IMigrator>().MigrateAsync(previous, token);
        db.Projects.AddRange(project, other);
        db.ProjectApplicationLaunchBindings.AddRange(new() { ProjectId = project.Id, PluginId = "journal-fixture", Revision = 1 },
            new() { ProjectId = other.Id, PluginId = "journal-fixture", Revision = 1 });
        db.ProjectApplicationPanels.Add(new() { ProjectId = project.Id, Revision = 7, DefinitionJson = "{\"launches\":[]}" });
        db.ProjectPluginSettings.Add(new() { ProjectId = other.Id, PluginId = "unrelated-fixture", Enabled = false });
        await db.SaveChangesAsync(token);
        await db.Database.MigrateAsync(token);
        Check(!await db.ApplicationLaunchAttempts.AnyAsync(token), "Upgrade fabricated launch attempts");
        Check((await db.ProjectApplicationPanels.SingleAsync(token)).Revision == 7 && await db.ProjectPluginSettings.AnyAsync(row => !row.Enabled, token), "Upgrade lost metadata");
    }
    var store = provider.GetRequiredService<ApplicationLaunchAttempts>();
    Check(await store.ReadActiveAsync(project.Id, task.Id, token) is null, "New task has an active attempt");
    using (var cancelledToken = new CancellationTokenSource())
    {
        cancelledToken.Cancel();
        try { await store.ReserveAsync("journal-fixture", 1, intent, cancelledToken.Token); throw new Exception("Cancelled reservation accepted"); }
        catch (OperationCanceledException) { }
        Check(await store.ReadActiveAsync(project.Id, task.Id, token) is null, "Pre-cancelled reservation persisted state");
    }
    var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
    {
        try { return await store.ReserveAsync("journal-fixture", 1, intent, token); }
        catch (InvalidOperationException) { return null; }
    }, token)));
    Check(results.Count(row => row is not null) == 1, "Concurrent reservations created duplicate admission");
    var attempt = results.Single(row => row is not null)!;
    Check(attempt is { State: "Reserved", Key.Revision: 1, ReceivedHandles: 0, OwnedByCurrentRuntime: true, RequiresDecision: false }, "Wrong reservation receipt");
    await using (var scope = provider.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var duplicate = await db.ApplicationLaunchAttempts.AsNoTracking().SingleAsync(token);
        duplicate.Id = Guid.NewGuid(); db.ApplicationLaunchAttempts.Add(duplicate);
        try { await db.SaveChangesAsync(token); throw new Exception("SQLite accepted duplicate active owner outside the store"); }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 }) { }
    }
    await Refuses(() => store.BeginDispatchAsync(attempt.Key with { ProjectId = other.Id }, token), "cross-project attempt mutation");
    await Refuses(() => store.BeginDispatchAsync(attempt.Key with { TaskId = second.Id }, token), "cross-task attempt mutation");
    var cancelled = await store.CompleteCleanupAsync(attempt.Key, token);
    Check(cancelled.State == "Cancelled" && await store.ReadActiveAsync(project.Id, task.Id, token) is null, "Pre-dispatch cancellation did not release admission");
    await Refuses(() => store.BeginDispatchAsync(cancelled.Key, token), "cancelled admission");
    checks.Add("upgrade preserves project/binding/panel/preferences; 8 concurrent reservations yield one active owner; tenant/CAS guards; pre-dispatch cancellation");

    attempt = await store.ReserveAsync("journal-fixture", 1, intent, token);
    var transitions = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
    {
        try { return await store.BeginDispatchAsync(attempt.Key, token); } catch (InvalidOperationException) { return null; }
    }, token)));
    Check(transitions.Count(row => row is not null) == 1, "Concurrent dispatch CAS was not exclusive");
    var dispatch = transitions.Single(row => row is not null)!;
    Check(dispatch is { State: "Dispatching", ReceivedHandles: 0 }, "Callback was not marked before effect");
    await Refuses(() => store.CompleteCleanupAsync(dispatch.Key, token), "pretending an in-flight callback is stopped");
    attempt = await store.RecordHandleAsync(dispatch.Key, token);
    Check(attempt is { State: "Starting", ReceivedHandles: 1 }, "First handle receipt lost");
    await Refuses(() => store.RecordHandleAsync(dispatch.Key, token), "repeated handle receipt");
    attempt = await store.BeginDispatchAsync(attempt.Key, token);
    attempt = await store.RecordHandleAsync(attempt.Key, token);
    Check(attempt is { State: "Managed", ReceivedHandles: 2 }, "Final handle receipt not managed");
    await Refuses(() => store.BeginDispatchAsync(attempt.Key, token), "third callback after full composition");
    await Refuses(() => store.CompleteCleanupAsync(attempt.Key, token), "release before known handles cleanup");
    attempt = await store.BeginCleanupAsync(attempt.Key, token);
    Check(attempt.State == "Closing", "Cleanup intent not saved");
    attempt = await store.CompleteCleanupAsync(attempt.Key, token);
    Check(attempt.State == "Completed" && await store.ReadActiveAsync(project.Id, task.Id, token) is null, "Known cleanup did not release admission");
    checks.Add("5 concurrent dispatch CAS operations yield one winner; per-service pre-call/receipt fences; cannot release Dispatching/Managed; explicit known cleanup retains history");

    var mutablePorts = new[] { 22001 }; var mutableComponents = new[] { "api" };
    var mutable = new[] { services[0] with { Ports = mutablePorts, SelectedComponents = mutableComponents } };
    attempt = await store.ReserveAsync("journal-fixture", 1, new(mutable, preset), token);
    mutablePorts[0] = 22002; mutableComponents[0] = "changed"; mutable[0] = mutable[0] with { ServiceName = "changed" };
    var detached = await store.ReadActiveAsync(project.Id, task.Id, token);
    Check(detached!.Intent.Services[0] is { ServiceName: "api", Ports: [22001], SelectedComponents: ["api"] } && detached.Intent.Preset == preset, "Captured snapshot mutated with caller");
    attempt = await store.BeginDispatchAsync(attempt.Key, token);
    attempt = await store.MarkUnknownAsync(attempt.Key, "callback failed without a returned handle", token);
    Check(attempt is { State: "Unknown", RequiresDecision: true, ReceivedHandles: 0 }, "Callback failure lost uncertainty");
    await Refuses(() => store.ReserveAsync("journal-fixture", 1, intent, token), "automatic repeat after unknown callback");
    await Refuses(() => store.CompleteCleanupAsync(attempt.Key, token), "Stop claiming an unknown callback cleaned");
    await Refuses(() => store.BeginDispatchAsync(attempt.Key, token), "retry on existing unknown attempt");
    await Refuses(() => store.RecordHandleAsync(attempt.Key, token), "late receipt silently resolving uncertainty");
    checks.Add("detached immutable saved-service/composition/preset snapshot; Unknown persists and retains admission; ordinary cleanup/new reserve/late receipt cannot authorize retry");

    // A second owner/project is independent even while the first task requires a decision.
    var independentIntent = intent with { Services = ApplicationLaunchProviderRequests.Capture(project, second, second.WorktreePath!, saved) };
    var independent = await store.ReserveAsync("journal-fixture", 1, independentIntent, token);
    await using (var scope = provider.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProjectApplicationLaunchBindings.Where(row => row.ProjectId == project.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Revision, 2L), token);
    await Refuses(() => store.BeginDispatchAsync(independent.Key, token), "binding revision changed before callback");
    independent = await store.CompleteCleanupAsync(independent.Key, token);
    await Refuses(() => store.ReserveAsync("journal-fixture", 1, independentIntent, token), "stale binding on reserve");
    independent = await store.ReserveAsync("journal-fixture", 2, independentIntent, token);
    await SetArchive(provider, second.Id, true);
    await Refuses(() => store.BeginDispatchAsync(independent.Key, token), "task archived before callback");
    await store.CompleteCleanupAsync(independent.Key, token);
    await Refuses(() => store.ReserveAsync("journal-fixture", 2, independentIntent, token), "archived task on reserve");
    await SetArchive(provider, second.Id, false);
    await Refuses(() => store.ReserveAsync("journal-fixture", 1, independentIntent with
        { Services = independentIntent.Services.Select(row => row with { ProjectId = other.Id }).ToArray() }, token), "foreign project owner");
    await Refuses(() => store.ReserveAsync("journal-fixture", 2, independentIntent with
        { Services = independentIntent.Services.Select(row => row with { WorktreePath = project.FullPath }).ToArray() }, token), "main checkout");
    checks.Add("independent owners continue; binding revision and archive rechecked on dispatch; scope/main and stale-reserve refusals");

    // Partial success then failure must not become safe-to-retry merely because the known handles were cleaned.
    independent = await store.ReserveAsync("journal-fixture", 2, independentIntent, token);
    independent = await store.BeginDispatchAsync(independent.Key, token);
    independent = await store.RecordHandleAsync(independent.Key, token);
    independent = await store.BeginDispatchAsync(independent.Key, token);
    independent = await store.MarkUnknownAsync(independent.Key, "second callback uncertain; first handle was cleaned by the caller", token);
    Check(independent.ReceivedHandles == 1 && independent.RequiresDecision, "Partial success progress lost");
    await Refuses(() => store.CompleteCleanupAsync(independent.Key, token), "partial cleanup erasing unknown callback");

    await using (var scope = provider.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(await db.ApplicationLaunchAttempts.CountAsync(token) == 6, "Attempts history was deleted/duplicated");
        var original = (await db.ApplicationLaunchAttempts.AsNoTracking().SingleAsync(row => row.Id == attempt.Key.Id, token)).IntentJson;
        await db.ApplicationLaunchAttempts.Where(row => row.Id == attempt.Key.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IntentJson, "broken"), token);
        await FailsIo(() => store.ReadActiveAsync(project.Id, task.Id, token), "corrupt persisted snapshot");
        await Refuses(() => store.ReserveAsync("journal-fixture", 2, intent, token), "corrupt existing intent counted as no active attempt");
        await db.ApplicationLaunchAttempts.Where(row => row.Id == attempt.Key.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.IntentJson, original), token);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE application_launch_attempts RENAME TO attempts_offline", token);
        try
        {
            await FailsIo(() => store.ReadActiveAsync(project.Id, task.Id, token), "offline read");
            await FailsIo(() => store.BeginDispatchAsync(attempt.Key, token), "offline mutation");
        }
        finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE attempts_offline RENAME TO application_launch_attempts", CancellationToken.None); }
    }
    checks.Add("partial success/unknown retained; history intact; corrupt/offline DB fails closed, without rebuilding missing state");
}

await using (var reopened = Build(path))
{
    var store = reopened.GetRequiredService<ApplicationLaunchAttempts>();
    var unknown = (await store.ReadActiveAsync(project.Id, task.Id, token))!;
    Check(unknown is { State: "Unknown", OwnedByCurrentRuntime: false, RequiresDecision: true } && unknown.Intent.Preset == preset && unknown.Error is not null, "Reopen lost wait/context or fabricated ownership");
    await Refuses(() => store.ReserveAsync("journal-fixture", 2, intent, token), "reopen automatic repeat");
    await Refuses(() => store.CompleteCleanupAsync(unknown.Key, token), "new runtime continuing previous attempt");
    Check(Fingerprint() == fingerprint, "Journal changed launch files");
}
checks.Add("new DI/runtime instance reads saved uncertainty/preset/selection; old handles are not fabricated and old attempt cannot be resumed");

// Separate process ends after durable dispatch marker, before any handle receipt.
var crashIntent = intent with { Services = intent.Services.Select(row => row with { ProjectId = other.Id, OwnerId = foreign.Id, WorktreePath = foreign.WorktreePath! }).ToArray() };
var crashFile = Path.Combine(output, "crash-intent.json"); await File.WriteAllTextAsync(crashFile, JsonSerializer.Serialize(crashIntent, json), token);
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
foreach (var argument in new[] { typeof(Program).Assembly.Location, "--abandon-dispatch", path, crashFile }) start.ArgumentList.Add(argument);
using (var child = Process.Start(start)!)
{
    var stdout = child.StandardOutput.ReadToEndAsync(token); var stderr = child.StandardError.ReadToEndAsync(token);
    await child.WaitForExitAsync(token);
    await File.WriteAllTextAsync(Path.Combine(output, "child.log"), await stdout + await stderr, token);
    Check(child.ExitCode == 0, "Abandoned-dispatch child failed");
}
await using (var recovered = Build(path))
{
    var store = recovered.GetRequiredService<ApplicationLaunchAttempts>();
    var abandoned = (await store.ReadActiveAsync(other.Id, foreign.Id, token))!;
    Check(abandoned is { State: "Dispatching", ReceivedHandles: 0, RequiresDecision: true, OwnedByCurrentRuntime: false }, "Process boundary lost possible callback");
    await Refuses(() => store.ReserveAsync("journal-fixture", 1, crashIntent, token), "process restart replay");
    await Refuses(() => store.RecordHandleAsync(abandoned.Key, token), "new runtime impersonates old callback receipt");
}
checks.Add("actual child process commits Dispatching then exits; reopened SQLite retains uncertain boundary and denies replay/impersonated receipt");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, runtimeConnected = false, packagesInstalled = false, serviceManagementStarted = false }, json), token);
Console.WriteLine("PASS durable launch attempt journal: " + output);

ServiceProvider Build(string database) => new ServiceCollection().AddLogging().AddDbContext<TodoGraphDbContext>(options => options.UseSqlite("Data Source=" + database))
    .AddSingleton<ApplicationLaunchAttempts>().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
ProjectTask NewTask(Project owner, string title)
{
    var created = owner.CreateTask(title, []); var root = Path.Combine(owner.FullPath, created.Id.ToString("N")); Directory.CreateDirectory(root);
    created.SetWorktree(root, "fixture/" + created.Id.ToString("N")); return created;
}
async Task SetArchive(ServiceProvider provider, Guid taskId, bool archived)
{
    await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var owner = await db.Projects.Include(row => row.Tasks).SingleAsync(row => row.Id == project.Id, token);
    if (archived) owner.Tasks.Single(row => row.Id == taskId).Archive(); else owner.Tasks.Single(row => row.Id == taskId).RestoreFromArchive();
    await db.SaveChangesAsync(token);
}
string Fingerprint() => string.Join(";", Directory.GetFiles(Path.Combine(project.FullPath, ".todograph", "launch"), "*", SearchOption.AllDirectories)
    .Order(StringComparer.Ordinal).Select(file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))));
static async Task Refuses<T>(Func<Task<T>> operation, string label)
{ try { _ = await operation(); } catch (InvalidOperationException) { return; } throw new Exception("Accepted " + label); }
static async Task FailsIo<T>(Func<Task<T>> operation, string label)
{ try { _ = await operation(); } catch (IOException) { return; } throw new Exception("Accepted " + label); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
