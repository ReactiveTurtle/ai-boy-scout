using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.GitWorktreesPlugin;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.FirstOrDefault() is "--hold-snapshot" or "--abandon-snapshot")
{
    QueuePersistenceChecks.HoldSnapshot(args[1], args[2], args[3], args[0] == "--abandon-snapshot"); return;
}
var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-queue-persistence", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = output }).Build();
var store = new RemovalQueueStore(configuration);
var request = new Remove(Guid.NewGuid(), Path.Combine(output, "not-a-real-worktree"), null, "fixture");
await store.Change(jobs => { jobs.Add(new(Guid.NewGuid(), output, output, request, "fixture", DateTimeOffset.UtcNow, Message: "0")); return true; }, CancellationToken.None);
var file = Path.Combine(output, "queue.json");
var probe = new List<object>();
// No mutation/Git calls: only plugin-owned state snapshots in this unique fixture.
using (var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
{
    try { await store.Change(jobs => { jobs[0] = jobs[0] with { Message = "1" }; return true; }, CancellationToken.None); probe.Add(new { heldReader = true, passed = true }); }
    catch (Exception error) { probe.Add(new { heldReader = true, passed = false, hresult = error.HResult, error = error.ToString() }); }
}
if (OperatingSystem.IsWindows() && store.Read()[0].Message != "0") throw new Exception("Blocked external reader must preserve the original state; no retry/bypass.");
var failures = new ConcurrentQueue<string>(); var reads = 0; var writes = 0; var delegateCalls = 0;
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var readers = Enumerable.Range(0, 6).Select(worker => Task.Factory.StartNew(() =>
{
    var other = new RemovalQueueStore(configuration);
    try { while (!stop.IsCancellationRequested) { var jobs = other.Read(); if (jobs.Count != 1 || !int.TryParse(jobs[0].Message, out _)) throw new Exception("Reader received incomplete state."); Interlocked.Increment(ref reads); } }
    catch (Exception error) { failures.Enqueue("Reader: " + error); stop.Cancel(); }
}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
var watch = Stopwatch.StartNew();
try
{
    for (var i = 0; i < 500 && !stop.IsCancellationRequested; i++)
    {
        await store.Change(jobs => { Interlocked.Increment(ref delegateCalls); jobs[0] = jobs[0] with { Message = (int.Parse(jobs[0].Message!) + 1).ToString() }; return true; }, stop.Token);
        writes++;
    }
}
catch (Exception error) { failures.Enqueue("Writer: " + error); }
finally { stop.Cancel(); await Task.WhenAll(readers); }
var concurrencyPassed = failures.IsEmpty && writes == 500 && delegateCalls == writes;
var guards = concurrencyPassed ? await QueuePersistenceChecks.Run(store, output, file) : [];
var result = new { passed = concurrencyPassed, output, probe, reads, writes, delegateCalls, elapsedMs = watch.ElapsedMilliseconds, failures = failures.ToArray(), guards, final = store.Read()[0].Message };
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(result));
if (!result.passed) throw new Exception("Persistence-only reproduction failed: " + output);
