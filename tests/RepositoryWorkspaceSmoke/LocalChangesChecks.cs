using System.Diagnostics;
using ModuleContracts.GitWorkspaces;

internal static class LocalChangesChecks
{
    public static async Task RunAsync(string output, IGitWorktreeReader reader, CancellationToken token)
    {
        var root = Path.Combine(output, "local-changes"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main");
        await Git(root, "config", "user.name", "Local changes fixture");
        await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "both.txt"), "base\n", token);
        await File.WriteAllTextAsync(Path.Combine(root, "deleted.txt"), "delete base\n", token);
        await File.WriteAllTextAsync(Path.Combine(root, "rename.txt"), "rename base\n", token);
        await Git(root, "add", ".");
        // Before the first commit --cached must compare against the empty tree, without writing one.
        var unbornStaged = await Read("Staged");
        Check(unbornStaged.Files.Count == 3 && unbornStaged.Files.All(x => x.Status == "Added"), "Unborn staged additions");
        Check((await Read("Unstaged")).Files.Count == 0, "Unborn clean working files");
        await Git(root, "commit", "-m", "base");
        await File.WriteAllTextAsync(Path.Combine(root, "both.txt"), "index\n", token);
        await Git(root, "add", "both.txt");
        await File.WriteAllTextAsync(Path.Combine(root, "both.txt"), "working\n", token);
        await Git(root, "rm", "deleted.txt");
        await File.WriteAllTextAsync(Path.Combine(root, "deleted.txt"), "recreated\n", token);
        await Git(root, "mv", "rename.txt", "renamed.txt");
        await File.WriteAllTextAsync(Path.Combine(root, "new.txt"), "untracked\n", token);
        var head = await Git(root, "rev-parse", "HEAD");
        var index = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
        var staged = await Read("Staged"); var unstaged = await Read("Unstaged");
        var sf = staged.Files.Single(x => x.Path == "both.txt"); var uf = unstaged.Files.Single(x => x.Path == "both.txt");
        Check(sf.Patch!.Contains("-base\n") && sf.Patch.Contains("+index\n") && !sf.Patch.Contains("working"), "HEAD to index only");
        Check(uf.Patch!.Contains("-index\n") && uf.Patch.Contains("+working\n") && !uf.Patch.Contains("-base\n"), "Index to files only");
        Check(sf.Version?.Kind == "ContentFingerprint" && uf.Version?.Kind == "ContentFingerprint" && sf.Version != uf.Version, "Comparison-scoped versions");
        Check(staged.Files.Single(x => x.Path == "deleted.txt").Status == "Deleted", "Staged deletion retained");
        Check(unstaged.Files.Single(x => x.Path == "deleted.txt") is { Source: "Untracked", Status: "Added" } recreated && recreated.Patch!.Contains("+recreated"), "Unstaged recreation independent of deletion");
        Check(staged.Files.Single(x => x.Path == "renamed.txt") is { Status: "Renamed", OldPath: "rename.txt" }, "Staged rename");
        Check(!staged.Files.Any(x => x.Path == "new.txt") && unstaged.Files.Single(x => x.Path == "new.txt").Source == "Untracked", "Untracked only unstaged");
        await File.WriteAllTextAsync(Path.Combine(root, "both.txt"), "working v2\n", token);
        Check((await Read("Staged")).Files.Single(x => x.Path == "both.txt").Version == sf.Version, "Staged version ignores working file edits");
        Check((await Read("Unstaged")).Files.Single(x => x.Path == "both.txt").Version != uf.Version, "Unstaged version tracks working content");
        var finalIndex = await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token);
        Check(index.SequenceEqual(finalIndex), "Reads preserve index bytes");
        Check(head == await Git(root, "rev-parse", "HEAD"), "Reads preserve HEAD");
        Check(await File.ReadAllTextAsync(Path.Combine(root, "both.txt"), token) == "working v2\n", "Reads preserve files");
        Console.WriteLine("PASS: native staged/unstaged, unborn HEAD, both views, untracked recreation, rename, version isolation and immutable Git/files.");

        async Task<GitDiffSnapshot> Read(string comparison)
        {
            var result = await reader.ReadChangesAsync(root, root, comparison, token);
            Check(result.State == "Ready" && result.Comparison == comparison && result.OriginFetchedAt is null, $"{comparison}: {result.State} {result.Message}");
            return result;
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<string> Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim();
    }
}
