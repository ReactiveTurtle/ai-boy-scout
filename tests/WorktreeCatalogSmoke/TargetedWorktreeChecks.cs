using System.Text.Json;
using ModuleContracts.GitWorkspaces;

internal static class TargetedWorktreeChecks
{
    public static async Task RunAsync(string output, IGitWorktreeSummaryReader reader, GitWorktreeListing listing,
        string dirty, string clean, string detached, string missing, CancellationToken token)
    {
        var trace = Path.Combine(output, "targeted-git-trace.jsonl");
        var previous = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        GitWorktreeListEntry observed;
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
            observed = await reader.ReadWorktreeAsync(listing.RepositoryPath, dirty, token);
        }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", previous); }
        var events = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        var statuses = events.Where(e => e.GetProperty("event").GetString() == "cmd_name" && e.GetProperty("name").GetString() == "status").ToArray();
        Check(statuses.Length == 1, "Targeted read must launch exactly one status, never statuses for adjacent worktrees");
        var sid = statuses[0].GetProperty("sid").GetString();
        var starts = events.Where(e => e.GetProperty("event").GetString() == "start").Select(e =>
            e.GetProperty("argv").EnumerateArray().Select(x => x.GetString()).ToArray()).ToArray();
        Check(starts.Count(argv => argv.Contains("--show-toplevel") && argv.Contains("--git-common-dir")) == 1,
            "Summary identity must read both root/common in exactly one Git process");
        Check(starts.Count(argv => argv.Contains("--show-toplevel")) == 2,
            "Targeted summary must resolve repository root once and selected worktree identity once");
        Check(events.Any(e => e.GetProperty("event").GetString() == "def_repo" && e.GetProperty("sid").GetString() == sid &&
            Same(e.GetProperty("worktree").GetString()!, dirty)), "The only status must belong to the selected worktree");
        Equivalent(listing.Worktrees.Single(row => Same(row.Path, dirty)), observed);
        foreach (var path in new[] { clean, detached, missing, listing.RepositoryPath })
            Equivalent(listing.Worktrees.Single(row => Same(row.Path, path)), await reader.ReadWorktreeAsync(listing.RepositoryPath, path, token));
        Equivalent(observed, await reader.ReadWorktreeAsync(listing.RepositoryPath, dirty + Path.DirectorySeparatorChar, token));
        if (OperatingSystem.IsWindows()) Equivalent(observed, await reader.ReadWorktreeAsync(listing.RepositoryPath, dirty.ToUpperInvariant(), token));

        // Compatibility path for an existing SDK implementation that only implements the catalogue API.
        IGitWorktreeSummaryReader legacy = new ExistingReader(listing);
        Equivalent(observed, await legacy.ReadWorktreeAsync(listing.RepositoryPath, dirty, token));
        foreach (var invalid in new[] { "relative/path", Path.Combine(dirty, "nested"), Path.Combine(output, "not-registered") })
        {
            try { await reader.ReadWorktreeAsync(listing.RepositoryPath, invalid, token); throw new Exception("Accepted invalid worktree: " + invalid); }
            catch (ArgumentException) { }
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await reader.ReadWorktreeAsync(listing.RepositoryPath, dirty, cancelled.Token); throw new Exception("Cancelled targeted observer completed"); }
        catch (OperationCanceledException) { }
        using var departing = new CancellationTokenSource();
        var interrupted = reader.ReadWorktreeAsync(listing.RepositoryPath, dirty, departing.Token);
        var survivor = reader.ReadWorktreeAsync(listing.RepositoryPath, clean, token);
        departing.Cancel();
        try { await interrupted; throw new Exception("Running targeted observation ignored cancellation"); }
        catch (OperationCanceledException) { }
        Equivalent(listing.Worktrees.Single(row => Same(row.Path, clean)), await survivor);
        await File.WriteAllTextAsync(Path.Combine(output, "targeted-result.json"), JsonSerializer.Serialize(new {
            passed = true, statusProcesses = statuses.Length, selected = dirty, sameAsCatalogue = true,
            legacyCompatible = true, invalidAddressesRejected = true, cancellation = true }), token);
        Console.WriteLine("PASS targeted worktree observation: one selected status, catalogue-equivalent data, compatibility, invalid addresses, cancellation.");
    }

    private static void Equivalent(GitWorktreeListEntry expected, GitWorktreeListEntry actual) =>
        Check(expected with { Summary = expected.Summary with { ObservedAt = actual.Summary.ObservedAt } } == actual,
            "Targeted observation differs from the full catalogue: " + actual.Path);
    private static bool Same(string a, string b) => Path.GetFullPath(a).Equals(Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class ExistingReader(GitWorktreeListing listing) : IGitWorktreeSummaryReader
    {
        public Task<GitWorktreeListing> ReadAsync(string repositoryPath, CancellationToken token) => Task.FromResult(listing);
    }
}
