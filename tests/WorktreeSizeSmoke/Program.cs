using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--cadence-storage"]) { await SizeCadenceChecks.RunAsync(); await SnapshotStorageChecks.RunAsync(); return; }
var filesystem = new WorktreeSizeReader();
if (args is ["--profile", var catalogFile, var profileOutput])
{
    var inventory = JsonNode.Parse(await File.ReadAllTextAsync(catalogFile))!["snapshot"]!;
    var paths = inventory["worktrees"]!.AsArray().Select(row => row!["path"]!.GetValue<string>()).ToArray();
    var rows = new JsonArray(); var all = System.Diagnostics.Stopwatch.StartNew();
    foreach (var tree in inventory["worktrees"]!.AsArray())
    {
        var path = tree!["path"]!.GetValue<string>(); var elapsed = System.Diagnostics.Stopwatch.StartNew();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var row = new JsonObject { ["path"] = path };
        var prefix = Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
        var nestedPaths = paths.Where(candidate => candidate.Length > path.Length && candidate.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToArray();
        try { var measured = await filesystem.ReadAsync(path, deadline.Token, nestedPaths); row["bytes"] = measured.Bytes; row["skippedLinks"] = measured.SkippedLinks; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        { row["error"] = error.GetType().Name + ": " + error.Message; }
        row["milliseconds"] = elapsed.Elapsed.TotalMilliseconds; rows.Add(row);
        Console.WriteLine(row.ToJsonString());
    }
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(profileOutput))!);
    await File.WriteAllTextAsync(profileOutput, new JsonObject { ["milliseconds"] = all.Elapsed.TotalMilliseconds, ["rows"] = rows }.ToJsonString());
    return;
}
var output = Path.GetFullPath(Path.Combine("artifacts/worktree-size/native", Guid.NewGuid().ToString("N")));
var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = budget.Token;
var plain = Path.Combine(root, "file"); await File.WriteAllBytesAsync(plain, new byte[123], token);
foreach (var folder in new[] { "node_modules", "bin", "obj", ".hidden" })
{ Directory.CreateDirectory(Path.Combine(root, folder)); await File.WriteAllBytesAsync(Path.Combine(root, folder, "ignored"), new byte[100], token); }
if (OperatingSystem.IsWindows()) File.SetAttributes(Path.Combine(root, ".hidden", "ignored"), FileAttributes.Hidden | FileAttributes.System);
Directory.CreateDirectory(Path.Combine(root, ".git")); await File.WriteAllBytesAsync(Path.Combine(root, ".git", "history"), new byte[8192], token);
var empty = Path.Combine(output, "empty"); Directory.CreateDirectory(empty);
var outside = Path.Combine(output, "outside"); Directory.CreateDirectory(outside); await File.WriteAllBytesAsync(Path.Combine(outside, "large"), new byte[4096], token);
// Directory junction creation does not require the symlink privilege on Windows.
if (OperatingSystem.IsWindows())
{
    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
    { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "/c", "mklink", "/J", Path.Combine(root, "external-link"), outside } })!;
    await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Junction fixture creation failed");
}
else Directory.CreateSymbolicLink(Path.Combine(root, "external-link"), outside);
var size = await filesystem.ReadAsync(root, token);
Check(size.Bytes == 523 && size.SkippedLinks == 1, "Ignored/hidden files, .git exclusion or junction boundary incorrect");
using (var locked = new FileStream(plain, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    Check((await filesystem.ReadAsync(root, token)).Bytes == 523, "Size scan tried reading locked file contents");
Check((await filesystem.ReadAsync(empty, token)).Bytes == 0, "Measured empty folder is not zero");
var linked = Path.Combine(output, "linked"); Directory.CreateDirectory(linked);
await File.WriteAllTextAsync(Path.Combine(linked, ".git"), "gitdir: ../repository/.git/worktrees/linked\n", token);
await File.WriteAllBytesAsync(Path.Combine(linked, "actual"), new byte[51], token);
Check((await filesystem.ReadAsync(linked, token)).Bytes == 51, "Linked .git file included");
try { await filesystem.ReadAsync(Path.Combine(root, "external-link"), token); throw new Exception("Root link accepted"); }
catch (InvalidOperationException) { }
try { await filesystem.ReadAsync(Path.Combine(output, "missing"), token); throw new Exception("Missing directory fabricated zero"); }
catch (DirectoryNotFoundException) { }
using (var cancelled = new CancellationTokenSource())
{ cancelled.Cancel(); try { await filesystem.ReadAsync(root, cancelled.Token); throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { } }

var nested = Path.Combine(root, "embedded-tree"); Directory.CreateDirectory(nested);
await File.WriteAllBytesAsync(Path.Combine(nested, "owned"), new byte[131], token);
Check((await filesystem.ReadAsync(root, token, [nested])).Bytes == 523, "Nested registered root counted twice");
Check((await filesystem.ReadAsync(root, token)).Bytes == 654, "Ordinary nested directories incorrectly excluded");
var project = Guid.NewGuid(); var reader = new Reader(root, linked, nested); var scans = new GatedSizes(); var availability = new Availability();
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
    ["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "data"), ["BackgroundReadCache:IntervalSeconds"] = "2", ["WorktreeSizes:IntervalSeconds"] = "2" }).Build();
await using var provider = new ServiceCollection().AddSingleton<IPluginProjectAvailability>(availability)
    .AddSingleton<IPluginProjectContext>(new Projects(root)).AddSingleton<IGitWorktreeSummaryReader>(reader).AddSingleton<WorktreeSizeReader>(scans).BuildServiceProvider();
var scopes = provider.GetRequiredService<IServiceScopeFactory>();
JsonObject Observe(WorktreeCatalog cache, string part = "sizes", bool refresh = false) => cache.Observe(project, root, "", part, refresh);
JsonObject Row(WorktreeCatalog cache, string path) => Observe(cache)["snapshot"]!["worktrees"]!.AsArray().OfType<JsonObject>().Single(row => row["path"]!.GetValue<string>() == path);
async Task Until(Func<bool> test, string message) { var end = DateTime.UtcNow.AddSeconds(15); while (!test()) { if (DateTime.UtcNow > end) throw new Exception(message); await Task.Delay(30, token); } }
using (var cache = new WorktreeCatalog(scopes, config))
{
    Check(!Observe(cache)["loaded"]!.GetValue<bool>(), "Initial fabricated sizes");
    Observe(cache, "catalog"); await cache.StartAsync(token);
    await scans.FirstStarted.Task.WaitAsync(token);
    await Until(() => Observe(cache, "catalog")["loaded"]!.GetValue<bool>(), "Catalog blocked by sizes lane");
    Check(Observe(cache)["loaded"]!.GetValue<bool>() && Row(cache, root)["bytes"] is null && Row(cache, linked)["pending"]!.GetValue<bool>(), "Queue was not published before the first measurement");
    Check(PluginGit.Same(cache.ObserveSizes(project, root)["activePath"]!.GetValue<string>(), root), "Only active folder must be identified");
    var otherProject = Guid.NewGuid();
    cache.ObserveSizes(otherProject, root);
    scans.ReleaseFirst.TrySetResult();
    await scans.SecondStarted.Task.WaitAsync(token);
    Check(Row(cache, root)["bytes"]!.GetValue<long>() == 523, "Wrong persisted root size");
    Check(Row(cache, linked)["bytes"] is null && scans.MaximumActive == 1, "First result did not publish while the next folder waits, or scans overlapped");
    scans.ReleaseSecond.TrySetResult();
    await Until(() => !Row(cache, linked)["pending"]!.GetValue<bool>(), "Sequential queue did not drain");
    await Until(() => Row(cache, nested)["bytes"]?.GetValue<long>() == 131, "Nested registered copy lost its own measurement");
    await Until(() => cache.Observe(otherProject, root, "", "catalog")["loaded"]!.GetValue<bool>(), "Second project inventory did not load");
    Check(reader.Calls == 2, "Sizes performed another full Git-status read instead of using the two projects' owner inventories");
    await Until(() => cache.ObserveSizes(otherProject, root)["snapshot"]?["worktrees"]?[1]?["bytes"] is not null, "Another project's queue was starved");
    Check(scans.MaximumActive == 1, "Concurrent project/API observations bypassed the global single-reader size lane");
    var before = Row(cache, root)["observedAt"]!.ToJsonString();
    await File.WriteAllBytesAsync(plain, new byte[223], token);
    // Let the server update without further Observe/HTTP/page calls.
    await Task.Delay(2500, token);
    await Until(() => Row(cache, root)["bytes"]!.GetValue<long>() == 623, "Closed-screen size did not update");
    var good = Row(cache, root).DeepClone();
    Directory.Move(root, root + "-temporarily-unavailable");
    Observe(cache, refresh: true);
    await Until(() => Row(cache, root)["error"] is not null, "Missing folder failure not reported");
    Check(Row(cache, root)["bytes"]!.ToJsonString() == good["bytes"]!.ToJsonString() && Row(cache, root)["observedAt"]!.ToJsonString() == good["observedAt"]!.ToJsonString(), "Error destroyed last-good size/time");
    Check(Row(cache, linked)["error"] is null && Row(cache, linked)["bytes"]!.GetValue<long>() == 51, "One folder error affected independent sibling size");
    Directory.Move(root + "-temporarily-unavailable", root);
    Observe(cache, refresh: true); await Until(() => Row(cache, root)["error"] is null, "Retry did not recover");
    availability.Enabled = false;
    await Until(() => Observe(cache)["error"]?.GetValue<string>().Contains("отключён") == true, "Disabled sizes worker not paused");
    var disabledTime = Observe(cache)["observedAt"]!.ToJsonString();
    await File.WriteAllBytesAsync(plain, new byte[323], token); await Task.Delay(2300, token);
    Check(Observe(cache)["observedAt"]!.ToJsonString() == disabledTime, "Disabled scan changed timestamp");
    availability.Enabled = true; Observe(cache, refresh: true);
    await Until(() => Row(cache, root)["bytes"]!.GetValue<long>() == 723, "Re-enable did not resume");
    await cache.StopAsync(token);
}
using (var restarted = new WorktreeCatalog(scopes, config))
{
    Check(Observe(restarted)["loaded"]!.GetValue<bool>() && Row(restarted, root)["bytes"]!.GetValue<long>() == 723, "Restart lost successful sizes");
    Check(Observe(restarted)["storageError"] is null, "Catalog and sizes parts conflict in persistence");
    scans.Reset();
    await restarted.StartAsync(token); await scans.FirstStarted.Task.WaitAsync(token);
    restarted.Forget(project, "", "sizes"); scans.ReleaseFirst.TrySetResult(); await Task.Delay(250, token);
    Check(restarted.Watches(project)["items"]!.AsArray().All(row => row!["part"]!.GetValue<string>() != "sizes"), "Forgotten sizes context resurrected by last-good lookup");
    await restarted.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), """{"passed":true,"ignoredAndHidden":true,"gitExcluded":true,"junctionExcluded":true,"cancellation":true,"independentLanes":true,"closedScreen":true,"lastGood":true,"siblingFailureIsolation":true,"disabled":true,"restart":true,"forgetLateRead":true}""", token);
Console.WriteLine("PASS worktree size filesystem/worker: " + output);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class Projects(string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(root);
    public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => Task.CompletedTask;
}
sealed class Availability : IPluginProjectAvailability
{
    public volatile bool Enabled = true;
    public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken token) => Task.FromResult(Enabled);
}
sealed class Reader(string root, string linked, string nested) : IGitWorktreeSummaryReader
{
    public int Calls;
    public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token)
    {
        Interlocked.Increment(ref Calls);
        var now = DateTimeOffset.UtcNow;
        return Task.FromResult(new GitWorktreeListing(root, now, new[] { root, linked, nested }.Select(path => new GitWorktreeListEntry(path, true, null, "main", path == root, false, false,
            new("Ready", null, true, false, 0, false, null, "None", null, null, now, now))).ToArray()));
    }
}
sealed class GatedSizes : WorktreeSizeReader
{
    public TaskCompletionSource FirstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously), SecondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously),
        ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously), ReleaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int calls, active;
    readonly object metrics = new();
    public int MaximumActive;
    public void Reset() { calls = 0; FirstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously); ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously); }
    public override async Task<(long Bytes, long SkippedLinks)> ReadAsync(string directory, CancellationToken token, IReadOnlyList<string>? excludedWorktrees = null)
    {
        var running = Interlocked.Increment(ref active); lock (metrics) MaximumActive = Math.Max(MaximumActive, running);
        try
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1) { FirstStarted.TrySetResult(); await ReleaseFirst.Task.WaitAsync(token); }
            if (call == 2) { SecondStarted.TrySetResult(); await ReleaseSecond.Task.WaitAsync(token); }
            return await base.ReadAsync(directory, token, excludedWorktrees);
        }
        finally { Interlocked.Decrement(ref active); }
    }
}
