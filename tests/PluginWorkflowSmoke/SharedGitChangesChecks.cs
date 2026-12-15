using System.Diagnostics;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Api.Worktrees;

internal static class SharedGitChangesChecks
{
    public static async Task RunAsync(string output, CancellationToken token)
    {
        var root = Path.Combine(output, "shared-read-repository"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Read fixture"); await Git(root, "config", "user.email", "read@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "value=0\n", token);
        await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
        var directory = Path.Combine(output, "shared-read-tree"); var other = Path.Combine(output, "other-read-tree");
        await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/read", directory, "main");
        await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/other", other, "main");
        await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value=1\n", token); await Git(directory, "add", "file.txt");
        await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value=2\n", token);
        await File.WriteAllTextAsync(Path.Combine(other, "file.txt"), "value=other\n", token);
        await using var native = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
        var reader = new CountingReader(native.GetRequiredService<IGitWorktreeReader>());
        var summaries = new ControlledSummaries(native.GetRequiredService<IGitWorktreeSummaryReader>());
        var project = Guid.NewGuid(); var projects = new Dictionary<Guid, string> { [project] = root, [Guid.Empty] = root };
        var services = new ServiceCollection().AddSingleton<IGitWorktreeReader>(reader).AddSingleton<IGitWorktreeSummaryReader>(summaries)
            .AddScoped<IPluginProjectContext>(_ => new Projects(projects)).AddSingleton<IPluginGitChangesReader, PluginGitChangesReader>();
        await using var provider = services.BuildServiceProvider(); var shared = provider.GetRequiredService<IPluginGitChangesReader>();
        var head = await Git(directory, "rev-parse", "HEAD"); var gitDir = await Git(directory, "rev-parse", "--absolute-git-dir");
        var index = await File.ReadAllBytesAsync(Path.Combine(gitDir, "index"), token);
        var config = await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token);
        var baselineStaged = await native.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(root, directory, "Staged", token);
        var baselineUnstaged = await native.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(root, directory, "Unstaged", token);

        var prepare = summaries.HoldNext(); using var departing = new CancellationTokenSource();
        var first = shared.ReadAsync(project, directory, departing.Token); await prepare.Entered.Task.WaitAsync(token);
        var second = shared.ReadAsync(project, directory, token);
        departing.Cancel(); await Cancelled(first); prepare.Release.TrySetResult(); var snapshot = await second;
        Check(reader.Reads == 2, "Concurrent observers did not share exactly one pair of local groups");
        Equivalent(snapshot.Staged, baselineStaged); Equivalent(snapshot.Unstaged, baselineUnstaged);
        var again = await shared.ReadAsync(project, directory, token);
        Check(reader.Reads == 4 && !ReferenceEquals(snapshot, again), "Completed snapshots were cached");

        // First read is sealed after Observe. A later request must prepare a different snapshot;
        // completion of the older read must not evict the newer preparation window.
        var content = reader.HoldNextStaged(); var old = shared.ReadAsync(project, directory, token);
        await content.Entered.Task.WaitAsync(token); var newerPrepare = summaries.HoldNext();
        var newer = shared.ReadAsync(project, directory, token); await newerPrepare.Entered.Task.WaitAsync(token);
        content.Release.TrySetResult(); await old;
        var joinNewer = shared.ReadAsync(project, directory, token); newerPrepare.Release.TrySetResult();
        var newerResults = await Task.WhenAll(newer, joinNewer);
        Check(ReferenceEquals(newerResults[0], newerResults[1]) && reader.Reads == 8, "Late requests reused content, or an older completion evicted a newer read");

        var beforeIsolation = reader.Reads; prepare = summaries.HoldNext();
        var projectA = shared.ReadAsync(project, directory, token); await prepare.Entered.Task.WaitAsync(token);
        var projectB = await shared.ReadAsync(Guid.Empty, directory, token);
        Check(!projectA.IsCompleted, "Different projects shared preparation"); prepare.Release.TrySetResult(); await projectA;
        var otherSnapshot = await shared.ReadAsync(project, other, token);
        Check(reader.Reads == beforeIsolation + 6 && otherSnapshot.Unstaged.Files.Single().Patch!.Contains("value=other", StringComparison.Ordinal), "Worktree/project isolation failed");

        prepare = summaries.HoldNext(fail: true); var failed = shared.ReadAsync(project, directory, token);
        await prepare.Entered.Task.WaitAsync(token); var failedObserver = shared.ReadAsync(project, directory, token);
        prepare.Release.TrySetResult(); await Rejected(failed); await Rejected(failedObserver);
        await shared.ReadAsync(project, directory, token); // Failure is not retained as a result.
        using (var cancelled = new CancellationTokenSource())
        { cancelled.Cancel(); var count = reader.Reads; await Cancelled(shared.ReadAsync(project, directory, cancelled.Token)); Check(count == reader.Reads, "Cancelled request started a read"); }
        foreach (var invalid in new[] { "relative/path", Path.Combine(directory, "nested"), Path.Combine(output, "not-registered") })
        { try { await shared.ReadAsync(project, invalid, token); throw new Exception("Invalid address accepted"); } catch (ArgumentException) { } }

        var finalIndex = await File.ReadAllBytesAsync(Path.Combine(gitDir, "index"), token);
        Check(index.SequenceEqual(finalIndex) && head == await Git(directory, "rev-parse", "HEAD") && config == await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token), "Read-only capture changed Git/index/config");

        // Mutations in this owned fixture must invalidate an in-flight observation and a later GET must be fresh.
        content = reader.HoldNextStaged(); var beforeMutation = shared.ReadAsync(project, directory, token);
        await content.Entered.Task.WaitAsync(token);
        await File.WriteAllTextAsync(Path.Combine(directory, "file.txt"), "value=3\n", token); await Git(directory, "add", "file.txt");
        var afterMutation = await shared.ReadAsync(project, directory, token);
        content.Release.TrySetResult(); await Rejected(beforeMutation);
        Check(afterMutation.Token != snapshot.Token && afterMutation.Staged.Files.Single().Patch!.Contains("value=3", StringComparison.Ordinal), "A later GET reused a pre-mutation index snapshot");
        content = reader.HoldNextStaged(); var beforeHeadChange = shared.ReadAsync(project, directory, token);
        await content.Entered.Task.WaitAsync(token); await Git(directory, "commit", "-m", "owned fixture HEAD change");
        content.Release.TrySetResult(); await Rejected(beforeHeadChange);
        var afterHeadChange = await shared.ReadAsync(project, directory, token);
        Check(afterHeadChange.Head != snapshot.Head && afterHeadChange.Staged.Files.Count == 0, "HEAD change was not refreshed");
        await File.WriteAllTextAsync(Path.Combine(output, "shared-read-result.json"), JsonSerializer.Serialize(new { passed = true,
            sharedPair = true, cancellationIsolated = true, lateJoinFresh = true, noCompletedCache = true,
            projectAndDirectoryIsolated = true, failureRetry = true, indexAndHeadChangesRejected = true }), token);
        Console.WriteLine("PASS shared GET local groups: one pair, scoped lifetime/cancellation, late join/newer-flight isolation, no result cache, project/directory, failure/retry, immutable reads and index/HEAD refresh; " + output);
    }

    private static void Equivalent(GitDiffSnapshot actual, GitDiffSnapshot expected) => Check(actual.Version == expected.Version &&
        JsonSerializer.Serialize(actual.Files) == JsonSerializer.Serialize(expected.Files), "Shared read changed versions/content");
    private static async Task Cancelled(Task task) { try { await task; } catch (OperationCanceledException) { return; } throw new Exception("Expected cancellation"); }
    private static async Task Rejected(Task task) { try { await task; } catch (InvalidOperationException) { return; } throw new Exception("Expected a stale/failed observation to be rejected"); }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task<string> Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "--no-optional-locks" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await error); return (await output).Trim();
    }
    private sealed class Pause(bool fail = false)
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task Wait(CancellationToken token) { Entered.TrySetResult(); await Release.Task.WaitAsync(token); if (fail) throw new InvalidOperationException("Owned fixture read failure"); }
    }
    private sealed class Projects(Dictionary<Guid, string> roots) : IPluginProjectContext, IDisposable
    {
        private bool disposed;
        public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) { ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested(); return Task.FromResult(roots[projectId]); }
        public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => throw new Exception("GET must not request mutation admission");
        public void Dispose() => disposed = true;
    }
    private sealed class ControlledSummaries(IGitWorktreeSummaryReader inner) : IGitWorktreeSummaryReader
    {
        private Pause? next;
        public Pause HoldNext(bool fail = false) { var pause = new Pause(fail); Check(Interlocked.CompareExchange(ref next, pause, null) is null, "Summary pause already armed"); return pause; }
        public Task<GitWorktreeListing> ReadAsync(string repositoryPath, CancellationToken token) => throw new Exception("GET must not scan neighbouring worktrees");
        public async Task<GitWorktreeListEntry> ReadWorktreeAsync(string repositoryPath, string directory, CancellationToken token)
        { var pause = Interlocked.Exchange(ref next, null); if (pause is not null) await pause.Wait(token); return await inner.ReadWorktreeAsync(repositoryPath, directory, token); }
    }
    private sealed class CountingReader(IGitWorktreeReader inner) : IGitWorktreeReader
    {
        private Pause? staged; public int Reads;
        public Pause HoldNextStaged() { var pause = new Pause(); Check(Interlocked.CompareExchange(ref staged, pause, null) is null, "Content pause already armed"); return pause; }
        public async Task<GitDiffSnapshot> ReadChangesAsync(string repositoryPath, string directory, string comparison, CancellationToken token)
        {
            Interlocked.Increment(ref Reads); var result = await inner.ReadChangesAsync(repositoryPath, directory, comparison, token);
            var pause = comparison == "Staged" ? Interlocked.Exchange(ref staged, null) : null; if (pause is not null) await pause.Wait(token); return result;
        }
        public Task<GitStatusSnapshot> ReadStatusAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) => inner.ReadStatusAsync(repositoryPath, directory, baseBranch, fetchOrigin, token);
        public Task<GitDiffSnapshot> ReadDiffAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token) => inner.ReadDiffAsync(repositoryPath, directory, baseBranch, fetchOrigin, token);
    }
}
