using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
var operation = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"); const string id = "transaction-proof";
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
if (args is ["--lock-child", var lockRoot, var kind, var pluginId, var gate])
{
    var session = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")!;
    void Waiting(WorkspaceQueueWait wait) => Console.WriteLine("WAIT:" + JsonSerializer.Serialize(wait));
    using var local = kind == "plugin" ? await WorkspaceQueueLease.AcquireAsync(Path.Combine(lockRoot, "artifacts/plugin-update-locks", pluginId + ".lock"), session, "Owned C# fixture " + gate, false, Waiting, token) : null;
    using var admission = await WorkspaceQueueLease.AcquireAsync(Path.Combine(lockRoot, "artifacts/todograph-update.lock"), session, "Owned C# fixture " + gate, kind == "plugin", Waiting, token);
    using var globalLatch = new FileStream(Path.Combine(lockRoot, "independent-global"), FileMode.OpenOrCreate, FileAccess.ReadWrite, kind == "plugin" ? FileShare.ReadWrite : FileShare.None);
    using var localLatch = kind == "plugin" ? new FileStream(Path.Combine(lockRoot, "independent-" + pluginId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
    await File.WriteAllTextAsync(Path.Combine(lockRoot, gate + ".entered"), "owned fixture", token);
    while (!File.Exists(Path.Combine(lockRoot, gate + ".release"))) await Task.Delay(25, token);
    return;
}
if (args is ["--child", var childRoot, var childPhase])
{
    var transaction = Prepare(childRoot);
    // Model the last old-worker write AFTER code preflight but BEFORE host quiesces the plugin.
    await File.WriteAllTextAsync(Path.Combine(transaction.Installed, "state/user.txt"), "last worker write", token);
    transaction.CaptureQuiescedData();
    if (childPhase != "ready") transaction.MovePrevious();
    if (childPhase is "published" or "execution" or "completed") transaction.Publish();
    if (childPhase is "execution" or "completed") transaction.MarkExecutionPossible();
    if (childPhase == "completed") transaction.Complete();
    Console.WriteLine("FIXTURE-READY"); await Task.Delay(Timeout.Infinite, token); return;
}
var root = Path.GetFullPath(Path.Combine("artifacts/scoped-plugin-transaction", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
var cases = new List<string>();
foreach (var phase in new[] { "ready", "previous", "published", "execution", "completed" })
{
    var fixture = Fixture("killed-" + phase);
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { typeof(Program).Assembly.Location, "--child", fixture, phase }) start.ArgumentList.Add(argument);
    using var child = Process.Start(start)!;
    var error = child.StandardError.ReadToEndAsync(token);
    try
    {
        var ready = await child.StandardOutput.ReadLineAsync(token);
        if (ready != "FIXTURE-READY") throw new Exception("Child did not reach its durable phase: " + ready + " " + await error);
    }
    finally { if (!child.HasExited) child.Kill(entireProcessTree: true); await child.WaitForExitAsync(token); }
    var reopened = Open(fixture);
    if (phase is "execution" or "completed")
    {
        Refuses(reopened.RestoreBeforeExecution, "external data");
        Check(File.ReadAllText(Path.Combine(reopened.Installed, "plugin.json")).Contains("1.1.0"), "Post-execution refusal changed the new code");
    }
    else
    {
        reopened.RestoreBeforeExecution();
        var restored = Open(fixture); restored.RestoreBeforeExecution();
        Check(restored.Journal.Phase == PluginUpdatePhase.Restored, "Recovery did not persist its terminal state");
        Check(File.ReadAllText(Path.Combine(restored.Installed, "state/user.txt")) == "last worker write", "Recovery lost the final worker write");
        Check(File.ReadAllText(Path.Combine(restored.Installed, "plugin.json")).Contains("1.0.0"), "Recovery failed to restore original code");
        Check(Directory.Exists(Path.Combine(restored.Installed, "state/empty")), "Empty runtime directory was lost");
    }
    cases.Add("real child killed after " + phase);
}

// Simulate the small rename -> next-journal-write crash window: the persisted intent lags the actual filesystem.
foreach (var window in new[] { "MovePreviousIntent", "MoveNextIntent", "RestoreIntent" })
{
    var fixture = Fixture("lagging-" + window); var transaction = Prepare(fixture); transaction.CaptureQuiescedData(); transaction.MovePrevious();
    if (window != "MovePreviousIntent") transaction.Publish();
    if (window == "RestoreIntent") Directory.Move(transaction.Installed, transaction.Replaced);
    var journal = JsonNode.Parse(File.ReadAllText(transaction.JournalPath))!; journal["phase"] = window;
    File.WriteAllText(transaction.JournalPath, journal.ToJsonString());
    var reopened = Open(fixture); reopened.RestoreBeforeExecution();
    Check(File.ReadAllText(Path.Combine(reopened.Installed, "state/user.txt")) == "initial data", "Intent-window recovery lost state");
    cases.Add("simulated lagging journal after " + window);
}

var success = Fixture("successful");
await File.WriteAllTextAsync(Path.Combine(success, "plugins", id, "disabled"), "Explicit fixture disable", token);
var published = Prepare(success); var exactBinding = File.ReadAllBytes(Path.Combine(published.Installed, PluginInstallation.FileName));
await File.WriteAllTextAsync(Path.Combine(published.Installed, "state/user.txt"), "newest durable data", token);
published.CaptureQuiescedData(); published.MovePrevious(); published.Publish(); published.MarkExecutionPossible();
await File.WriteAllTextAsync(Path.Combine(published.Installed, "state/user.txt"), "new DLL durable data", token);
published.Complete();
Check(File.ReadAllText(Path.Combine(published.Installed, "disabled")) == "Explicit fixture disable" &&
    File.ReadAllBytes(Path.Combine(published.Installed, PluginInstallation.FileName)).SequenceEqual(exactBinding), "Host metadata bytes changed");
Check(!File.Exists(Path.Combine(published.Installed, "obsolete.txt")), "Removed managed code survived");
Refuses(published.RestoreBeforeExecution, "external data");
Refuses(() => Prepare(success), "managed file differs");
cases.Add("successful publication, exact ownership/disabled, durable writes, obsolete code removed");

var replay = Fixture("replay"); var original = Prepare(replay);
Refuses(() => Prepare(replay), "already exists");
original.CaptureQuiescedData(); var stale = Open(replay); original.MovePrevious(); original.Publish(); original.MarkExecutionPossible();
Refuses(stale.RestoreBeforeExecution, "Journal changed");
cases.Add("same operation never repeats, stale recovery cannot bypass execution intent");

var atomic = Fixture("atomic-journal-reader"); var atomicTransaction = Prepare(atomic);
using (var openedVersion = new FileStream(atomicTransaction.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
{
    atomicTransaction.CaptureQuiescedData();
    using var priorJournal = JsonDocument.Parse(openedVersion);
    Check(priorJournal.RootElement.GetProperty("phase").GetString() == "Prepared" && Open(atomic).Journal.Phase == PluginUpdatePhase.Ready,
        "Atomic journal publication changed an opened version or blocked the publisher");
}
cases.Add("opened immutable journal version coexists with atomic publication of the next phase");

foreach (var test in new[] { "managed", "new-stage", "baseline-stage", "binding", "collision", "startup", "version", "ready-stale", "restore-data", "store", "identity" })
{
    var fixture = Fixture("refused-" + test); var installed = Path.Combine(fixture, "plugins", id);
    if (test == "startup")
    {
        var file = Path.Combine(fixture, "next/plugin.json"); var json = JsonNode.Parse(File.ReadAllText(file))!; json["runtimeMode"] = "startup"; File.WriteAllText(file, json.ToJsonString());
        Refuses(() => Prepare(fixture), "isolated-v1");
    }
    else if (test == "version") Refuses(() => PluginPackageTransaction.Prepare(Path.Combine(fixture, "plugins"), Path.Combine(fixture, "transactions"), operation, id, "0.9.0", Path.Combine(fixture, "previous"), Path.Combine(fixture, "next")), "expected original");
    else if (test == "store") Refuses(() => PluginPackageTransaction.Prepare(Path.Combine(fixture, "plugins"), Path.Combine(installed, "bad-store"), operation, id, "1.0.0", Path.Combine(fixture, "previous"), Path.Combine(fixture, "next")), "outside the plugin catalog");
    else
    {
        if (test == "collision") { Directory.CreateDirectory(Path.Combine(fixture, "next/state")); File.WriteAllText(Path.Combine(fixture, "next/state/user.txt"), "collision"); }
        var transaction = Prepare(fixture);
        if (test == "managed") File.WriteAllText(Path.Combine(installed, "fixture.dll"), "modified existing code");
        if (test == "new-stage") File.WriteAllText(Path.Combine(transaction.Next, "fixture.dll"), "modified staged code");
        if (test == "baseline-stage") File.WriteAllText(Path.Combine(transaction.Previous, "fixture.dll"), "modified baseline");
        if (test == "binding") File.WriteAllText(Path.Combine(installed, "disabled"), "independent explicit disable");
        if (test == "identity")
        {
            var json = JsonNode.Parse(File.ReadAllText(transaction.JournalPath))!; json["catalog"] = Path.Combine(fixture, "another-installation"); File.WriteAllText(transaction.JournalPath, json.ToJsonString());
            Refuses(() => Open(fixture), "journal identity");
        }
        else if (test == "ready-stale")
        {
            transaction.CaptureQuiescedData(); File.WriteAllText(Path.Combine(installed, "state/user.txt"), "unexpected late writer");
            Refuses(transaction.MovePrevious, "fingerprint changed");
            Check(!Directory.Exists(transaction.Backup), "Stale quiesced data was moved despite refusal");
        }
        else if (test == "restore-data")
        {
            transaction.CaptureQuiescedData(); transaction.MovePrevious(); transaction.Publish();
            File.WriteAllText(Path.Combine(transaction.Installed, "state/user.txt"), "independent new data");
            Refuses(transaction.RestoreBeforeExecution, "fingerprint changed");
            Check(File.ReadAllText(Path.Combine(transaction.Installed, "state/user.txt")) == "independent new data", "Refused restore lost data");
        }
        else Refuses(transaction.CaptureQuiescedData, test == "managed" ? "managed file differs" : test == "binding" ? "Ownership/disabled" : test == "collision" ? "collides" : "fingerprint changed");
    }
    cases.Add("refused " + test);
}
if (OperatingSystem.IsWindows())
{
    var fixture = Fixture("junction"); var transaction = Prepare(fixture); var link = Path.Combine(transaction.Installed, "linked");
    var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { "/c", "mklink", "/J", link, Path.Combine(fixture, "previous") }) start.ArgumentList.Add(argument);
    using var command = Process.Start(start)!; await command.WaitForExitAsync(token); Check(command.ExitCode == 0, "Fixture junction could not be created");
    Refuses(transaction.CaptureQuiescedData, "Reparse"); cases.Add("junction data escape refused");
}
var restartRecoveryCases = RestartRecoveryChecks.Run(root);
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, cases, restartRecoveryCases,
    scope = "Filesystem transaction only; fake DLL bytes are never loaded. No runtime/IPC/startup/production installation claim." }, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS scoped durable package transaction: " + cases.Count + " cases. " + root);

PluginPackageTransaction Prepare(string directory) => PluginPackageTransaction.Prepare(Path.Combine(directory, "plugins"), Path.Combine(directory, "transactions"), operation, id, "1.0.0", Path.Combine(directory, "previous"), Path.Combine(directory, "next"));
PluginPackageTransaction Open(string directory) => PluginPackageTransaction.Open(Path.Combine(directory, "plugins"), Path.Combine(directory, "transactions"), id, operation);
string Fixture(string name)
{
    var directory = Path.Combine(root, name); var previous = Path.Combine(directory, "previous"); var next = Path.Combine(directory, "next");
    Package(previous, "1.0.0"); Package(next, "1.1.0"); File.WriteAllText(Path.Combine(previous, "obsolete.txt"), "old managed code");
    var installed = Path.Combine(directory, "plugins", id); Directory.CreateDirectory(installed);
    foreach (var file in Directory.EnumerateFiles(previous)) File.Copy(file, Path.Combine(installed, Path.GetFileName(file)));
    Directory.CreateDirectory(Path.Combine(installed, "state/empty")); File.WriteAllText(Path.Combine(installed, "state/user.txt"), "initial data");
    File.WriteAllText(Path.Combine(installed, PluginInstallation.FileName), "{\"projectId\":\"11111111-1111-1111-1111-111111111111\",\"projectName\":\"Fixture owner\"}\n");
    return directory;
}
static void Package(string directory, string version)
{
    Directory.CreateDirectory(directory);
    File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new { id = "transaction-proof", name = "Owned fixture", version, apiVersion = 1, assembly = "fixture.dll", runtimeMode = "isolated-v1", contributions = Array.Empty<object>() }));
    File.WriteAllText(Path.Combine(directory, "fixture.dll"), "NEVER EXECUTE. Owned fixture bytes " + version);
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Refuses(Action action, string expected)
{
    try { action(); } catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
    { Check(error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), "Unexpected refusal: " + error.Message + "; expected " + expected); return; }
    throw new Exception("Unsafe action was accepted; expected " + expected);
}
