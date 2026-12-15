using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class LineSourceParentChecks
{
    // HTTP exercises the real dynamically loaded plugin, not a copied implementation.
    public sealed class Probe(IGitParentDiffReader full, IGitParentMetadataReader metadata) : IGitParentDiffReader, IGitParentMetadataReader
    {
        public int FullCalls, MetadataCalls;
        public Func<GitDiffSnapshot, GitDiffSnapshot>? ChangeSnapshot;
        public Func<GitParentMetadataSnapshot, GitParentMetadataSnapshot>? ChangeMetadata;
        public Func<Task>? BeforeMetadata;
        public void Reset()
        { FullCalls = MetadataCalls = 0; ChangeSnapshot = null; ChangeMetadata = null; BeforeMetadata = null; }
        public async Task<GitDiffSnapshot> ReadParentChangesAsync(string repositoryPath, string directory, CancellationToken token)
        {
            if (++FullCalls > 1) throw new Exception("Line sources attempted a second full Parent patch");
            var value = await full.ReadParentChangesAsync(repositoryPath, directory, token);
            return ChangeSnapshot?.Invoke(value) ?? value;
        }
        public async Task<GitParentMetadataSnapshot> ReadAsync(string repositoryPath, string directory, CancellationToken token)
        {
            MetadataCalls++;
            if (BeforeMetadata is not null) await BeforeMetadata();
            var value = await metadata.ReadAsync(repositoryPath, directory, token);
            return ChangeMetadata?.Invoke(value) ?? value;
        }
    }

    public static async Task RunAsync(string output, string root, string directory, Guid projectId, HttpClient http, IServiceProvider services, CancellationToken token)
    {
        var probe = services.GetRequiredService<Probe>();
        var original = await File.ReadAllTextAsync(Path.Combine(directory, "file.txt"), token);
        // The root fixture was written with LF; checkout may use CRLF via user Git config.
        // Old is the immutable blob, New is the actual working-file byte stream.
        var baseText = await File.ReadAllTextAsync(Path.Combine(root, "file.txt"), token);
        var blob = await Git(directory, "rev-parse", "main:file.txt");
        await Git(directory, "mv", "file.txt", "renamed.txt");
        await Git(directory, "commit", "-m", "owned rename fixture");
        var before = await Fingerprint();
        foreach (var side in new[] { "Old", "New" })
        {
            probe.Reset();
            var result = await Source(side);
            Check(result.GetProperty("state").GetString() == "Ready" && result.GetProperty("originalBase").GetString() == baseText &&
                result.GetProperty("currentText").GetString() == (side == "New" ? original : baseText) && result.GetProperty("currentPath").GetString() == (side == "New" ? "renamed.txt" : "file.txt"),
                side + " uses the same base/text and correct rename side: " + result.GetRawText());
            Check(probe.FullCalls == 1 && probe.MetadataCalls == 1, "Exactly one full Parent and one metadata check per request");
        }
        foreach (var change in new Func<GitParentMetadataSnapshot, GitParentMetadataSnapshot>[] {
            value => value with { State = "ChangedDuringRead" }, value => value with { State = "MissingParent" },
            value => value with { HeadCommit = new string('f', 40) }, value => value with { ParentRef = "refs/heads/other" },
            value => value with { ParentTip = new string('f', 40) }, value => value with { HeadCommit = null }, value => value with { ParentTip = null } })
        {
            probe.Reset(); probe.ChangeMetadata = change;
            Check((await Source("New")).GetProperty("state").GetString() == "Unknown", "Unavailable/changed HEAD/ref/tip cannot confirm line evidence");
            Check(probe.FullCalls == 1 && probe.MetadataCalls == 1, "Negative history check must not generate another patch");
        }
        probe.Reset(); probe.ChangeSnapshot = value => value with { BaseCommit = new string('f', 40) };
        Check((await Source("New")).GetProperty("state").GetString() == "Unknown", "Unchanged HEAD/tip do not bypass merge-base validation");
        probe.Reset(); probe.ChangeSnapshot = value => value with { BaseCommit = null };
        Check((await Source("New")).GetProperty("state").GetString() == "Unknown", "Missing baseline is not confirmed");
        probe.Reset(); probe.ChangeSnapshot = value => value with { State = "Unavailable" };
        Check((await Source("New")).GetProperty("state").GetString() == "Unknown" && probe.MetadataCalls == 0, "Unavailable first snapshot stays Unknown");
        Check(await Fingerprint() == before, "All positive/negative line reads preserve HEAD/index/refs/config/content");

        probe.Reset(); probe.BeforeMetadata = () => Git(root, "branch", "-m", "main", "renamed-parent");
        try { Check((await Source("New")).GetProperty("state").GetString() == "Unknown", "Actual parent disappearance between reads does not fall back"); }
        finally { await Git(root, "branch", "-m", "renamed-parent", "main"); }
        Check(await Fingerprint() == before, "Fixture parent restored without content/index changes");
        probe.Reset();
        using (var disabled = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-changes/enabled", new { enabled = false }, token))
            Check(disabled.IsSuccessStatusCode, "Disable fixture plugin");
        using (var denied = await http.PostAsJsonAsync(Endpoint(), Request("New"), token))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && probe.FullCalls == 0 && probe.MetadataCalls == 0, "Disabled plugin cannot read evidence");
        using (var enabled = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-changes/enabled", new { enabled = true }, token))
            Check(enabled.IsSuccessStatusCode, "Re-enable fixture plugin");
        Check((await Source("New")).GetProperty("state").GetString() == "Ready", "Explicit re-enable recovers the same evidence");
        await File.WriteAllTextAsync(Path.Combine(output, "line-source-parent-result.json"), JsonSerializer.Serialize(new { passed = true,
            oneFullParent = true, metadataRevalidation = true, renameOldNew = true, baseMismatchUnknown = true, changedHistoryUnknown = true,
            actualMissingParentUnknown = true, disabledGuard = true, immutableReads = true }), token);
        Console.WriteLine("PASS Parent line sources: one full patch, metadata+merge-base revalidation, Old/New rename, changed/missing identity/base Unknown, disable/re-enable, immutable Git; " + output);

        string Endpoint() => $"/api/plugins/git-changes/projects/{projectId}/line-sources";
        object Request(string side) => new { directory, comparison = "Parent", path = "renamed.txt", oldPath = "file.txt", side, originalBaseBlob = blob };
        async Task<JsonElement> Source(string side)
        { using var response = await http.PostAsJsonAsync(Endpoint(), Request(side), token); var body = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, body); return JsonSerializer.Deserialize<JsonElement>(body); }
        async Task<string> Fingerprint() => string.Join('\0', await Git(directory, "rev-parse", "HEAD"), await Git(root, "for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"),
            await Git(root, "config", "--local", "--list"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(await Git(directory, "rev-parse", "--absolute-git-dir"), "index"), token)),
            await File.ReadAllTextAsync(Path.Combine(directory, "renamed.txt"), token));
        async Task<string> Git(string cwd, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "--no-optional-locks" }.Concat(args)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
