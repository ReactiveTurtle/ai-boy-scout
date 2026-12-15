using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class LaunchIdentityChecks
{
    internal static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/launch-worktree-identity", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "repository"); var directory = Path.Combine(output, "worktree с пробелами"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Identity fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "baseline\n", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
        await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/identity", directory, "main");
        await File.AppendAllTextAsync(Path.Combine(directory, "user.txt"), "user change\n", token);
        var common = Path.Combine(root, ".git"); var gitDir = await Git(directory, "rev-parse", "--absolute-git-dir");
        var index = await File.ReadAllBytesAsync(Path.Combine(gitDir, "index"), token);
        var config = await File.ReadAllBytesAsync(Path.Combine(common, "config"), token);
        var contents = await File.ReadAllTextAsync(Path.Combine(directory, "user.txt"), token);
        using var services = new ServiceCollection().AddGitWorkspaces().BuildServiceProvider();
        var reader = services.GetRequiredService<IGitWorktreeIdentityReader>();
        // Hold the SAME gate as a slow full status/fetch. Identity must not wait or enter it.
        var status = services.GetRequiredService<IGitStatusReader>();
        var gates = (ConcurrentDictionary<string, SemaphoreSlim>)status.GetType().GetField("gates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(status)!;
        var gate = gates.GetOrAdd(common, _ => new(1, 1)); await gate.WaitAsync(token);
        var trace = Path.Combine(output, "identity-trace.jsonl"); var oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        GitWorktreeIdentity observed;
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
            observed = await reader.ReadAsync(root, directory, token).WaitAsync(TimeSpan.FromSeconds(8), token);
        }
        finally { gate.Release(); Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace); }
        Check(observed.State == "Ready" && observed.Branch == "feature/identity" && observed.Directory == directory, "Registered dirty worktree rejected or wrong identity");
        var events = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line));
        Check(!events.Any(e => e.GetProperty("event").GetString() == "cmd_name" && e.GetProperty("name").GetString() is "status" or "diff" or "fetch"), "Identity scanned files or fetched origin");
        var afterIndex = await File.ReadAllBytesAsync(Path.Combine(gitDir, "index"), token);
        var afterConfig = await File.ReadAllBytesAsync(Path.Combine(common, "config"), token);
        Check(index.SequenceEqual(afterIndex) && config.SequenceEqual(afterConfig) &&
            contents == await File.ReadAllTextAsync(Path.Combine(directory, "user.txt"), token), "Identity changed user data/index/tracking");
        var detached = Path.Combine(output, "detached"); await Git(root, "worktree", "add", "--detach", detached, "HEAD");
        var detachedRead = await reader.ReadAsync(root, detached, token); Check(detachedRead.State == "Ready" && detachedRead.Branch is null, "Detached identity guessed a branch");
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        foreach (var invalid in new[] { root, Path.Combine(directory, "nested"), Path.Combine(output, "missing"), "relative" })
            Check((await reader.ReadAsync(root, invalid, token)).State != "Ready", "Invalid path accepted: " + invalid);
        Directory.Move(directory, directory + "-saved"); Directory.CreateDirectory(directory); await Git(directory, "init", "--initial-branch=foreign");
        Check((await reader.ReadAsync(root, directory, token)).State != "Ready", "Registry observation authorized replaced foreign repository");
        Directory.Move(directory, directory + "-foreign"); Directory.CreateDirectory(directory);
        Check((await reader.ReadAsync(root, directory, token)).State != "Ready", "Registered path fell through to enclosing Git root");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await reader.ReadAsync(root, detached, cancelled.Token); throw new Exception("Cancelled identity accepted"); } catch (OperationCanceledException) { }
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, statusGateHeld = true, noStatusDiffFetch = true, userDataPreserved = true,
            checks = new[] { "dirty/Unicode/spaces", "detached", "main/nested/missing/relative", "replaced common/root", "cancellation" }, observed }), token);
        Console.WriteLine("PASS fresh worktree identity, guards, no status/fetch/gate or writes: " + output);

        async Task<string> Git(string path, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); return (await stdout).TrimEnd('\r', '\n');
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
