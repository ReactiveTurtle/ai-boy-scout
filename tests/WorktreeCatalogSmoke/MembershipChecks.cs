using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Threading.RateLimiting;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class MembershipChecks
{
    internal static async Task RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = budget.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-membership", Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(output, "repository с пробелами"); Directory.CreateDirectory(repository);
        await Git(repository, "init", "--initial-branch=main");
        await Git(repository, "-c", "user.name=Membership fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "baseline");
        var linked = Path.Combine(output, "linked рабочая копия");
        var detached = Path.Combine(output, "detached");
        var missing = Path.Combine(output, "missing");
        await Git(repository, "worktree", "add", "--no-track", "-b", "feature/membership", linked, "HEAD");
        await Git(repository, "worktree", "add", "--detach", detached, "HEAD");
        await Git(repository, "worktree", "add", "--detach", missing, "HEAD");
        Directory.Move(missing, missing + "-saved");
        var foreign = Path.Combine(output, "foreign"); Directory.CreateDirectory(foreign);
        await Git(foreign, "init", "--initial-branch=main");
        var nested = Path.Combine(linked, "nested"); Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(linked, "untracked.txt"), "user data", token);
        var gitdir = (await File.ReadAllTextAsync(Path.Combine(linked, ".git"), token))[8..].TrimEnd('\r', '\n');
        var index = await File.ReadAllBytesAsync(Path.Combine(gitdir, "index"), token);
        var config = await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "config"), token);

        await using var services = new ServiceCollection().AddGitWorkspaces().BuildServiceProvider();
        var reader = services.GetRequiredService<IGitWorktreeMembershipReader>();
        // A controlled lease delays the shared operation, not a fake Git implementation.
        // Real Git remains responsible for every membership result after the lease is released.
        var limiter = (ConcurrencyLimiter)reader.GetType().GetField("limiter", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(reader)!;
        var held = await limiter.AcquireAsync(1, token);
        var trace = Path.Combine(output, "shared-trace.jsonl"); var oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        GitWorktreeMembershipSnapshot first;
        var watch = Stopwatch.StartNew();
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
            var reads = Enumerable.Range(0, 9).Select(_ => reader.ReadAsync(repository, token)).ToArray();
            using var departing = new CancellationTokenSource();
            var cancelled = reader.ReadAsync(repository, departing.Token); departing.Cancel();
            await Cancelled(cancelled);
            Check(reads.All(read => !read.IsCompleted), "Observer bypassed the global limiter");
            held.Dispose();
            var views = await Task.WhenAll(reads); first = views[0];
            Check(views.All(view => ReferenceEquals(view, first)), "Same-repository observations did not share one read");
        }
        finally { held.Dispose(); Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace); }
        watch.Stop();
        Check(first.State == "Ready" && first.ObservedAt is not null && first.Worktrees.Count == 4, "Inventory was incomplete or unavailable: " + first.Message);
        Check(Row(first, repository).State == "MainWorktree" && Row(first, linked).State == "Ready" && Row(first, detached).State == "Ready" &&
            Row(first, missing).State == "Unavailable", "Main, dirty, detached or missing registration was misclassified");
        Check(first.Worktrees.All(row => row.Directory != foreign && row.Directory != nested), "Foreign or nested directory became a member");
        var events = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        var commands = events.Where(item => item.GetProperty("event").GetString() == "cmd_name").Select(item => item.GetProperty("name").GetString()).ToArray();
        Check(commands.SequenceEqual(new[] { "rev-parse", "rev-parse", "worktree" }), "Shared check ran per-worktree Git or unexpected commands: " + string.Join(",", commands));
        Check(!ReferenceEquals(first, await reader.ReadAsync(repository, token)), "A completed membership observation was cached");
        Check((await File.ReadAllBytesAsync(Path.Combine(gitdir, "index"), token)).SequenceEqual(index) &&
            (await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "config"), token)).SequenceEqual(config) &&
            await File.ReadAllTextAsync(Path.Combine(linked, "untracked.txt"), token) == "user data", "Read changed tracking, index or user files");

        // Stale registration alone is insufficient: exercise replaced .git, cross-worktree
        // pointers, an invalid backlink, redirected commondir and oversized metadata.
        var marker = Path.Combine(linked, ".git"); var original = await File.ReadAllTextAsync(marker, token);
        await File.WriteAllTextAsync(marker, "gitdir: " + Path.Combine(foreign, ".git") + "\n", token);
        Check(Row(await reader.ReadAsync(repository, token), linked).State == "Unavailable", "Foreign repository accepted through stale registration");
        var otherMarker = await File.ReadAllTextAsync(Path.Combine(detached, ".git"), token);
        await File.WriteAllTextAsync(marker, otherMarker, token);
        Check(Row(await reader.ReadAsync(repository, token), linked).State == "Unavailable", "Another worktree's admin directory accepted");
        await File.WriteAllTextAsync(marker, original, token);
        var backlink = Path.Combine(gitdir, "gitdir"); var originalBacklink = await File.ReadAllTextAsync(backlink, token);
        await File.WriteAllTextAsync(backlink, Path.Combine(foreign, ".git") + "\n", token);
        var redirected = await reader.ReadAsync(repository, token);
        Check(redirected.State == "Ready" && !redirected.Worktrees.Any(row => row.State == "Ready" &&
            (row.Directory.Equals(linked, StringComparison.OrdinalIgnoreCase) || row.Directory.Equals(foreign, StringComparison.OrdinalIgnoreCase))),
            "Incorrect backlink accepted as either the old or redirected worktree");
        await File.WriteAllTextAsync(backlink, originalBacklink, token);
        var common = Path.Combine(gitdir, "commondir"); var originalCommon = await File.ReadAllTextAsync(common, token);
        await File.WriteAllTextAsync(common, Path.Combine(foreign, ".git") + "\n", token);
        Check(Row(await reader.ReadAsync(repository, token), linked).State == "Unavailable", "Foreign commondir accepted");
        await File.WriteAllTextAsync(common, originalCommon, token);
        await File.WriteAllTextAsync(marker, "gitdir: " + new string('x', 9000), token);
        Check(Row(await reader.ReadAsync(repository, token), linked).State == "Unavailable", "Oversized metadata accepted");
        await File.WriteAllTextAsync(marker, original, token);
        Check(Row(await reader.ReadAsync(repository, token), linked).State == "Ready", "Metadata repair did not recover without restart");
        var linkedRoot = await reader.ReadAsync(linked, token);
        Check(linkedRoot.State == "Ready" && Row(linkedRoot, linked).State == "Ready", "A registered linked repository root was rejected");
        var invalidRoot = await reader.ReadAsync(nested, token);
        Check(invalidRoot.State == "Unavailable" && invalidRoot.ObservedAt is null, "Nested repository root produced a successful observation");
        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel(); await Cancelled(reader.ReadAsync(repository, preCancelled.Token));
        }

        // Saturate one singleton across distinct repositories, keeping all commands behind
        // the same gate. An overflow is explicit Unknown, never an empty Ready result.
        var gate = await limiter.AcquireAsync(1, token);
        var queued = new List<Task<GitWorktreeMembershipSnapshot>>();
        for (var number = 0; number < 16; number++) queued.Add(reader.ReadAsync(Path.Combine(output, "queued-" + number), token));
        var overflow = await reader.ReadAsync(Path.Combine(output, "overflow"), token);
        Check(overflow.State == "Unavailable" && overflow.ObservedAt is null && overflow.Message!.Contains("Очередь"), "Queue overflow was not explicit");
        Check(queued.All(read => !read.IsCompleted) && limiter.GetStatistics()!.CurrentQueuedCount == 16 && limiter.GetStatistics()!.CurrentAvailablePermits == 0,
            "Global active/queued limits were exceeded");
        var shutdown = Stopwatch.StartNew();
        await ((IAsyncDisposable)reader).DisposeAsync(); shutdown.Stop(); gate.Dispose();
        foreach (var read in queued) await Cancelled(read);
        Check(shutdown.Elapsed < TimeSpan.FromSeconds(3), "Shutdown failed to cancel and await queued operations");
        try { await reader.ReadAsync(repository, token); throw new Exception("Disposed reader accepted a new operation"); } catch (ObjectDisposedException) { }

        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, nativeGit = true, coalescedObservers = 9, sharedGitCommands = commands,
            milliseconds = watch.Elapsed.TotalMilliseconds, globalActiveLimit = 1, queueLimit = 16,
            shutdownMilliseconds = shutdown.Elapsed.TotalMilliseconds, noCompletedCache = true,
            dataPreserved = true, metadataGuards = true, realServiceManagementStarted = false, productionInstalled = false,
        }), token);
        Console.WriteLine("PASS shared membership, native Git/metadata guards, coalescing, bounded queue and shutdown: " + output);

        async Task<string> Git(string path, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
                Check(process.ExitCode == 0, await stderr); return (await stdout).TrimEnd('\r', '\n');
            }
            catch { if (!process.HasExited) process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); throw; }
        }
    }

    private static GitWorktreeMembership Row(GitWorktreeMembershipSnapshot snapshot, string path)
    {
        Check(snapshot.State == "Ready", "Repository unavailable: " + snapshot.Message);
        return snapshot.Worktrees.Single(row => row.Directory.Equals(path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }
    private static async Task Cancelled(Task task)
    {
        try { await task; throw new Exception("Cancelled observation returned a result"); } catch (OperationCanceledException) { }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
