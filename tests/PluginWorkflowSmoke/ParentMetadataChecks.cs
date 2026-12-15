using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class ParentMetadataChecks
{
    public sealed class NoFullParentReader : IGitParentDiffReader
    {
        public int Calls;
        public Task<GitDiffSnapshot> ReadParentChangesAsync(string repositoryPath, string directory, CancellationToken token)
        { Interlocked.Increment(ref Calls); throw new Exception("Counts attempted to generate full Parent Diff"); }
    }

    public static async Task RunAsync(string output, string root, string directory, Guid projectId, HttpClient http, IServiceProvider services, CancellationToken token)
    {
        var metadata = services.GetRequiredService<IGitParentMetadataReader>();
        var local = services.GetRequiredService<IGitWorktreeReader>();
        // Exercise all existing creation/rebase/graph/missing/ambiguous/shallow fixtures with both readers.
        await ParentChangesChecks.RunAsync(output, new ComparingReader((IGitParentDiffReader)local, metadata), local, token);
        var endpoint = $"/api/plugins/git-commit/projects/{projectId}/push-counts?directory=" + Uri.EscapeDataString(directory);
        var initial = await Counts(); Expect(initial, 0, 0);
        await File.WriteAllTextAsync(Path.Combine(root, "parent-only.txt"), "parent\n", token); await Git(root, "add", "parent-only.txt"); await Git(root, "commit", "-m", "owned parent advancement");
        for (var i = 1; i <= 2; i++)
        { await File.WriteAllTextAsync(Path.Combine(directory, "branch.txt"), $"branch{i}\n", token); await Git(directory, "add", "branch.txt"); await Git(directory, "commit", "-m", "owned branch advancement " + i); }
        await File.AppendAllTextAsync(Path.Combine(directory, "file.txt"), "dirty working file\n", token);
        var full = await ((IGitParentDiffReader)local).ReadParentChangesAsync(root, directory, token);
        var identity = await metadata.ReadAsync(root, directory, token); Match(full, identity);
        Expect(await Counts(), 1, 2);

        // A file-viewer limit must not force unrelated commit-history counters to disappear.
        var large = Path.Combine(directory, "many-new-files"); Directory.CreateDirectory(large);
        for (var i = 0; i < 501; i++) await File.WriteAllTextAsync(Path.Combine(large, $"new-{i:D3}.txt"), "new\n", token);
        Check((await ((IGitParentDiffReader)local).ReadParentChangesAsync(root, directory, token)).State == "TooManyFiles", "Fixture must exceed the actual Parent viewer file limit");
        var before = await Fingerprint();
        var trace = Path.Combine(output, "counts-metadata-trace.jsonl"); var priorTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/')); Expect(await Counts(), 1, 2); }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", priorTrace); }
        var starts = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .Where(item => item.GetProperty("event").GetString() == "start").ToArray();
        Check(starts.Length > 0 && !starts.Any(item => item.GetProperty("argv").EnumerateArray().Any(arg => arg.GetString() is "--patch" or "--raw" or "--no-index" or "--unified=3" or "--others")),
            "Counts generated a file inventory/patch instead of reading history metadata");
        Check(before == await Fingerprint(), "Metadata/counts changed HEAD/index/config/refs/working files");
        Check(services.GetRequiredService<NoFullParentReader>().Calls == 0, "HTTP counts called the full Parent reader");

        await Git(directory, "checkout", "--detach");
        var detached = await Counts(); Check(detached.GetProperty("unavailable").ValueKind == JsonValueKind.String && detached.GetProperty("parentCommits").ValueKind == JsonValueKind.Null && detached.GetProperty("branchCommits").ValueKind == JsonValueKind.Null, "Detached parent must not be represented as zero");
        await Git(directory, "checkout", "feature/fixture");
        await Git(root, "branch", "-m", "renamed-parent");
        Check((await Counts()).GetProperty("unavailable").ValueKind == JsonValueKind.String, "Missing named parent silently fell back to another ref");
        await Git(root, "branch", "-m", "main"); Expect(await Counts(), 1, 2);
        using (var disabled = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-commit/enabled", new { enabled = false }, token)) Check(disabled.IsSuccessStatusCode, "Disable fixture plugin");
        using (var denied = await http.GetAsync(endpoint, token)) Check(denied.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin exposed counts");
        using (var enabled = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-commit/enabled", new { enabled = true }, token)) Check(enabled.IsSuccessStatusCode, "Re-enable fixture plugin");
        foreach (var invalid in new[] { "relative/path", Path.Combine(directory, "nested"), Path.Combine(output, "absent") })
            Check((await metadata.ReadAsync(root, invalid, token)).State != "Ready", "Invalid worktree produced parent identity");
        using (var cancelled = new CancellationTokenSource())
        { cancelled.Cancel(); try { await metadata.ReadAsync(root, directory, cancelled.Token); throw new Exception("Ignored cancellation"); } catch (OperationCanceledException) { } }
        await File.WriteAllTextAsync(Path.Combine(output, "parent-metadata-result.json"), JsonSerializer.Serialize(new { passed = true,
            sameDetector = true, noFullParentCalls = true, noPatchInTrace = true, countsDespiteTooManyFiles = true,
            parentCommits = 1, branchCommits = 2, immutableReads = true, unavailableNotZero = true, disabledGuard = true }), token);
        Console.WriteLine("PASS parent metadata/counts: matching full Parent history scenarios, no patch/full-reader calls, >500 dirty files, direction, detached/missing, cancellation, disabled guard and immutable Git; " + output);

        async Task<JsonElement> Counts() { using var response = await http.GetAsync(endpoint, token); var body = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, body); return JsonSerializer.Deserialize<JsonElement>(body); }
        async Task<string> Fingerprint() => string.Join('\0', await Git(directory, "rev-parse", "HEAD"), await Git(root, "for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"),
            await Git(root, "config", "--local", "--list"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(await Git(directory, "rev-parse", "--absolute-git-dir"), "index"), token)),
            await File.ReadAllTextAsync(Path.Combine(directory, "file.txt"), token), await File.ReadAllTextAsync(Path.Combine(large, "new-500.txt"), token));
    }

    private sealed class ComparingReader(IGitParentDiffReader diff, IGitParentMetadataReader metadata) : IGitParentDiffReader
    {
        public async Task<GitDiffSnapshot> ReadParentChangesAsync(string repositoryPath, string directory, CancellationToken token)
        { var snapshot = await diff.ReadParentChangesAsync(repositoryPath, directory, token); Match(snapshot, await metadata.ReadAsync(repositoryPath, directory, token)); return snapshot; }
    }
    private static void Match(GitDiffSnapshot diff, GitParentMetadataSnapshot metadata)
    {
        Check(diff.State == metadata.State, "Parent metadata disagrees with full Parent: " + diff.State + "/" + metadata.State);
        if (diff.State == "Ready") Check(diff.BaseRef == metadata.ParentRef && diff.ParentTip == metadata.ParentTip && diff.HeadCommit == metadata.HeadCommit, "Parent metadata refers to a different history snapshot");
    }
    private static void Expect(JsonElement value, long parent, long branch) => Check(value.GetProperty("unavailable").ValueKind == JsonValueKind.Null &&
        value.GetProperty("parentRef").GetString() == "refs/heads/main" && value.GetProperty("parentCommits").GetInt64() == parent && value.GetProperty("branchCommits").GetInt64() == branch, "Wrong parent/branch counters");
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "--no-optional-locks" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await errors); return (await output).Trim();
    }
}
