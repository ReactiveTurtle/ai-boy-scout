using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.GitWorktreesPlugin;
using TodoGraph.PluginSupport;

internal static class QueuePersistenceChecks
{
    // Test the private cross-process protocol without adding a public product API.
    private static string Name(string directory)
    {
        var file = Path.Combine(Path.GetFullPath(directory), "queue.json");
        return (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.GitWorktrees.Queue." + PluginGit.Digest(OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file);
    }
    public static void HoldSnapshot(string directory, string ready, string release, bool abandon)
    {
        using var mutex = new Mutex(false, Name(directory));
        if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new Exception("Child snapshot wait failed.");
        using var reader = new FileStream(Path.Combine(directory, "queue.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        File.WriteAllText(ready, "Snapshot reader holds mutex and file.");
        if (abandon) Environment.Exit(0); // Real process death closes reader/abandons ownership.
        var watch = Stopwatch.StartNew();
        while (!File.Exists(release) && watch.Elapsed < TimeSpan.FromSeconds(15)) Thread.Sleep(10);
        reader.Dispose(); mutex.ReleaseMutex();
        if (!File.Exists(release)) throw new Exception("Child release was not delivered.");
    }
    private static Process Start(string mode, string directory, string ready, string release)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var argument in new[] { mode, directory, ready, release }) start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }
    private static async Task Ready(Process child, string ready)
    {
        var watch = Stopwatch.StartNew();
        while (!File.Exists(ready) && !child.HasExited && watch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
        Check(File.Exists(ready), "Child failed before snapshot acquired.");
    }
    public static async Task<List<string>> Run(RemovalQueueStore store, string output, string file)
    {
        var checks = new List<string>();
        var ready = Path.Combine(output, "reader-ready"); var release = Path.Combine(output, "reader-release");
        using (var child = Start("--hold-snapshot", output, ready, release))
        {
            await Ready(child, ready);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var write = Task.Run(async () => { entered.SetResult(); await store.Change(jobs => { jobs[0] = jobs[0] with { Message = "501" }; return true; }, CancellationToken.None); });
            await entered.Task;
            var read = Task.Run(store.Read);
            try { await Task.Delay(150); Check(!read.IsCompleted && !write.IsCompleted, "Read/publish did not wait for other process snapshot."); }
            finally { await File.WriteAllTextAsync(release, "release only this owned child reader"); }
            await child.WaitForExitAsync(); Check(child.ExitCode == 0, "Child reader exit failed.");
            await write; await read; Check(store.Read()[0].Message == "501", "Cross-process publication lost state.");
        }
        checks.Add("Real process shared snapshot serializes both Read and publish, no callback retry");
        using (var parentHandle = new Mutex(false, Name(output)))
        using (var child = Start("--abandon-snapshot", output, Path.Combine(output, "abandoned-ready"), release))
        {
            await child.WaitForExitAsync(); Check(child.ExitCode == 0, "Abandonment fixture failed.");
            Check(store.Read()[0].Message == "501", "OS-abandoned snapshot mutex did not recover.");
        }
        checks.Add("Real process death abandons mutex without deadlock; snapshot still validated");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WorktreeRemovalQueue:DataDirectory"] = output }).Build();
        var other = new RemovalQueueStore(configuration); var callbacks = 0;
        await Task.WhenAll(Enumerable.Range(0, 2).Select(worker => Task.Run(async () =>
        {
            for (var i = 0; i < 30; i++) await (worker == 0 ? store : other).Change(jobs => { Interlocked.Increment(ref callbacks); jobs[0] = jobs[0] with { Message = (int.Parse(jobs[0].Message!) + 1).ToString() }; return true; }, CancellationToken.None);
        })));
        Check(callbacks == 60 && store.Read()[0].Message == "561", "Writer lease lost updates or repeated callback.");
        checks.Add("Two store instances/writers: 60 exact callbacks and no lost updates");
        var original = await File.ReadAllBytesAsync(file);
        foreach (var invalid in new[] { "{broken", new string(' ', 8 * 1024 * 1024 + 1) })
        {
            await File.WriteAllTextAsync(file, invalid);
            try
            {
                Rejects<IOException>(() => store.Read());
                var calls = 0;
                await Rejects<IOException>(async () => { await store.Change(jobs => { calls++; return true; }, CancellationToken.None); });
                Check(calls == 0 && await File.ReadAllTextAsync(file) == invalid, "Invalid snapshot changed or callback ran.");
            }
            finally { await File.WriteAllBytesAsync(file, original); }
        }
        checks.Add("Corrupt/oversized JSON fails closed before callback and preserves bytes");
        if (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(file); File.SetAttributes(file, attributes | FileAttributes.ReadOnly);
            try
            {
                await Rejects<UnauthorizedAccessException>(async () => { await store.Change(jobs => { jobs[0] = jobs[0] with { Message = "must not commit" }; return true; }, CancellationToken.None); });
                Check((await File.ReadAllBytesAsync(file)).SequenceEqual(original), "Readonly state replaced.");
            }
            finally { File.SetAttributes(file, attributes); }
            checks.Add("Readonly refusal remains explicit; no attribute/ACL bypass in product");
        }
        Check(!Directory.EnumerateFiles(output, "*.tmp").Any(), "Failed publication leaked temporary state.");
        await File.WriteAllTextAsync(file, "{broken");
        try
        {
            using var parentHandle = new Mutex(false, Name(output));
            using var child = Start("--abandon-snapshot", output, Path.Combine(output, "abandoned-corrupt-ready"), release);
            await child.WaitForExitAsync(); Check(child.ExitCode == 0, "Corrupt abandonment fixture failed.");
            Rejects<IOException>(() => store.Read());
        }
        finally { await File.WriteAllBytesAsync(file, original); }
        checks.Add("Abandoned ownership never blesses corrupt bytes; temp cleanup preserved");
        return checks;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Rejects<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static async Task Rejects<T>(Func<Task> action) where T : Exception
    { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
