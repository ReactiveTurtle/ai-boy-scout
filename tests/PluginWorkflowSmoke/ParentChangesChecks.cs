using System.Diagnostics;
using ModuleContracts.GitWorkspaces;

internal static class ParentChangesChecks
{
    public static async Task RunAsync(string output, IGitParentDiffReader reader, IGitWorktreeReader local, CancellationToken token)
    {
        var root = Path.Combine(output, "parent-comparison"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main");
        await Git(root, "config", "user.name", "Parent diff fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await Write("changed.txt", "base\n"); await Write("gone.txt", "gone base\n"); await Write("rename.txt", "rename base\n");
        await Git(root, "add", "."); await Git(root, "commit", "-m", "common"); var common = await Git(root, "rev-parse", "HEAD");
        var first = await reader.ReadParentChangesAsync(root, root, token);
        Check(first.State == "UnknownParent" && first.HeadCommit == common && first.BaseCommit is null, "Root branch has no parent evidence; no fallback");
        Check((await local.ReadChangesAsync(root, root, "Unstaged", token)).State == "Ready", "Root commit still supports local groups");
        await Git(root, "checkout", "--no-track", "-b", "feature", "main");
        await Write("earlier-only.txt", "earlier feature work must be included\n"); await Write("changed.txt", "branch before last\n");
        await Git(root, "add", "."); await Git(root, "commit", "-m", "earlier feature changes"); var previous = await Git(root, "rev-parse", "HEAD");
        await Write("committed.txt", "last commit work\n"); await Write("changed.txt", "last commit\n");
        await Git(root, "add", "."); await Git(root, "commit", "-m", "latest feature changes"); var featureHead = await Git(root, "rev-parse", "HEAD");
        await Git(root, "checkout", "main"); await Write("parent-only.txt", "do not count parent advancement\n"); await Write("changed.txt", "parent tip\n");
        await Git(root, "add", "."); await Git(root, "commit", "-m", "parent advanced independently"); var parentHead = await Git(root, "rev-parse", "HEAD");
        await Git(root, "checkout", "feature"); await Write("changed.txt", "index\n"); await Git(root, "add", "changed.txt"); await Write("changed.txt", "working\n");
        await Git(root, "rm", "gone.txt"); await Write("gone.txt", "recreated\n"); await Git(root, "mv", "rename.txt", "renamed.txt");
        await Write("new.txt", "new untracked\n"); await Write("ignored.txt", "ignored output\n"); await File.WriteAllTextAsync(Path.Combine(root, ".git/info/exclude"), "ignored.txt\n", token);
        await Git(root, "update-ref", "refs/remotes/origin/main", common);
        await Git(root, "update-ref", "refs/remotes/origin/feature", featureHead);
        var detached = Path.Combine(output, "parent-detached"); await Git(root, "worktree", "add", "--detach", detached, featureHead);
        var tree = await Git(root, "rev-parse", featureHead + "^{tree}");
        var merge = await Git(root, "commit-tree", tree, "-p", previous, "-p", parentHead, "-m", "first parent fixture");
        var merged = Path.Combine(output, "parent-merge"); await Git(root, "worktree", "add", "--detach", merged, merge);
        var before = await Fingerprint();
        var result = await reader.ReadParentChangesAsync(root, root, token);
        Check(result.State == "Ready" && result.Comparison == "Parent" && result.BaseRef == "refs/heads/main" && result.BaseCommit == common && result.HeadCommit == featureHead && result.ParentTip == parentHead && result.ParentDetection == "ReflogCreation" && result.OriginFetchedAt is null, "Parent is detected from branch creation, with pinned merge-base/tip/HEAD evidence: " + result.State + " " + result.Message);
        var changed = result.Files.Single(file => file.Path == "changed.txt");
        Check(changed.Patch!.Contains("-base\n") && changed.Patch.Contains("+working\n") && !changed.Patch.Contains("parent tip") && !changed.Patch.Contains("+index\n"), "Working content is relative to branch fork, not HEAD^1 or parent's current tip");
        Check(result.Files.Any(file => file.Path == "committed.txt") && result.Files.Any(file => file.Path == "new.txt") && result.Files.Any(file => file.Path == "earlier-only.txt") && !result.Files.Any(file => file.Path is "ignored.txt" or "parent-only.txt"), "All branch commits and current changes included; parent-only/ignored excluded");
        Check(result.Files.Single(file => file.Path == "gone.txt").Patch!.Contains("+recreated"), "Staged deletion plus untracked recreation is one total change");
        Check(result.Files.Single(file => file.Path == "renamed.txt").OldPath == "rename.txt", "Parent preserves rename");
        var unstaged = await local.ReadChangesAsync(root, root, "Unstaged", token); var staged = await local.ReadChangesAsync(root, root, "Staged", token);
        Check(changed.Version != unstaged.Files.Single(file => file.Path == "changed.txt").Version && changed.Version != staged.Files.Single(file => file.Path == "changed.txt").Version, "Parent versions do not alias Staged/Unstaged");
        var detachedResult = await reader.ReadParentChangesAsync(root, detached, token);
        Check(detachedResult.State == "NoBranch" && detachedResult.HeadCommit == featureHead, "Detached HEAD has no branch provenance, must not invent parent");
        var mergeResult = await reader.ReadParentChangesAsync(root, merged, token);
        Check(mergeResult.State == "NoBranch", "Detached merge does not imply first-parent branch");
        Check(before == await Fingerprint(), "Parent reads preserve HEAD/index/refs/config/worktrees and files");
        var unborn = Path.Combine(output, "parent-unborn"); Directory.CreateDirectory(unborn); await Git(unborn, "init", "--initial-branch=main");
        Check((await reader.ReadParentChangesAsync(unborn, unborn, token)).State == "NoHead", "Unborn HEAD is explicit");
        var shallow = Path.Combine(output, "parent-shallow"); Directory.CreateDirectory(shallow); await Git(shallow, "init", "--initial-branch=main");
        await Git(shallow, "fetch", "--depth=1", "--no-tags", root, "feature"); await Git(shallow, "checkout", "--detach", "FETCH_HEAD");
        var shallowBoundary = await File.ReadAllTextAsync(Path.Combine(shallow, ".git/shallow"), token);
        Check((await reader.ReadParentChangesAsync(shallow, shallow, token)).State == "NoBranch", "Detached shallow history cannot imply a parent; reader never fetches");
        Check(shallowBoundary == await File.ReadAllTextAsync(Path.Combine(shallow, ".git/shallow"), token), "Reading must not fetch/unshallow history");
        await HistoryScenarios(output, reader, token);
        Console.WriteLine("PASS history-detected parent branch: entire branch+working/index/new/recreated/rename, parent advancement excluded, reflog creation/rebase/SHA, cascades, graph fallback, ambiguity and missing history explicit, immutable native Git.");

        Task Write(string path, string text) => File.WriteAllTextAsync(Path.Combine(root, path), text, token);
        async Task<string> Fingerprint() => string.Join('\0', await Git(root, "rev-parse", "HEAD"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token)),
            await Git(root, "for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"), await Git(root, "config", "--local", "--list"), await Git(root, "worktree", "list", "--porcelain"),
            await File.ReadAllTextAsync(Path.Combine(root, "changed.txt"), token), await File.ReadAllTextAsync(Path.Combine(root, "gone.txt"), token));
    }

    private static async Task HistoryScenarios(string output, IGitParentDiffReader reader, CancellationToken token)
    {
        var root = Path.Combine(output, "history-parent"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=trunk"); await Git(root, "config", "user.name", "History fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        async Task<string> Commit(string path, string text)
        {
            await File.WriteAllTextAsync(Path.Combine(root, path), text, token); await Git(root, "add", "."); await Git(root, "commit", "-m", path); return await Git(root, "rev-parse", "HEAD");
        }
        async Task<GitDiffSnapshot> Read() => await reader.ReadParentChangesAsync(root, root, token);
        var initial = await Commit("base.txt", "base\n");
        await Git(root, "checkout", "--no-track", "-b", "parent", "trunk"); var parentHead = await Commit("parent.txt", "parent\n");
        await Git(root, "checkout", "--no-track", "-b", "child", "parent"); await Commit("child.txt", "first\n"); await Commit("second.txt", "second\n");
        var cascade = await Read(); Check(cascade.State == "Ready" && cascade.BaseRef == "refs/heads/parent" && cascade.BaseCommit == parentHead && cascade.Files.Count == 2, "Cascaded child compares only its own branch, not trunk/main or HEAD^1");
        await Git(root, "checkout", "--no-track", "-b", "new-parent", "trunk"); var newParentHead = await Commit("new-parent.txt", "new parent\n");
        await Git(root, "checkout", "child"); await Git(root, "rebase", "--onto", "new-parent", "parent");
        var rebased = await Read(); Check(rebased.State == "Ready" && rebased.BaseRef == "refs/heads/new-parent" && rebased.BaseCommit == newParentHead && rebased.ParentDetection == "ReflogRebase" && rebased.Files.Count == 2, "Latest rebase supersedes creation parent: " + rebased.State + " " + rebased.Message);
        // Move parent forward: only its reflog still points at the rebase target.
        await Git(root, "checkout", "new-parent"); await Commit("advance.txt", "do not count\n"); await Git(root, "checkout", "child");
        var historical = await Read(); Check(historical.State == "Ready" && historical.BaseRef == "refs/heads/new-parent" && historical.BaseCommit == newParentHead && historical.ParentDetection == "ReflogRebase", "Rebase target is associated through historical ref values, not only current tips");
        await Git(root, "reflog", "expire", "--expire=all", "--expire-unreachable=all", "refs/heads/child");
        var graph = await Read(); Check(graph.State == "Ready" && graph.BaseRef == "refs/heads/new-parent" && graph.BaseCommit == newParentHead && graph.ParentDetection == "CommitGraph", "Without branch reflog, unique closest graph base resolves parent");
        await Git(root, "branch", "--no-track", "sibling", newParentHead);
        await Git(root, "update-ref", "refs/remotes/origin/child", initial); // Own remote branch is never the parent, even when stale.
        var ambiguous = await Read(); Check(ambiguous.State == "AmbiguousParent" && ambiguous.BaseRef is null && ambiguous.Files.Count == 0 && ambiguous.ParentCandidates.Count == 2, "Two branches at nearest fork remain ambiguous, not name/order/main heuristics");
        await Git(root, "branch", "-D", "sibling"); // Isolated fixture only.
        var currentParent = await Git(root, "rev-parse", "new-parent"); await Git(root, "update-ref", "refs/remotes/origin/new-parent", currentParent);
        var alias = await Read(); Check(alias.State == "Ready" && alias.BaseRef == "refs/heads/new-parent", "Exact local/remote aliases collapse with explicit local ref evidence");
        await Git(root, "update-ref", "refs/remotes/origin/new-parent", newParentHead);
        Check((await Read()).State == "AmbiguousParent", "Divergent local/remote tips are not aliased silently");
        // Source names are read as data, never interpreted as arbitrary revision expressions.
        await Git(root, "checkout", "--no-track", "-b", "from-sha", currentParent); await Commit("sha.txt", "sha\n");
        var sha = await Read(); Check(sha.State == "Ready" && sha.BaseRef == "refs/heads/new-parent" && sha.ParentDetection == "ReflogCreation", "SHA creation resolves unique exact ref, without tracking");
        await Git(root, "checkout", "--no-track", "-b", "vanishing-child", "parent"); await Commit("vanish.txt", "v\n");
        await Git(root, "branch", "-D", "parent");
        Check((await Read()).State == "MissingParent", "Deleted named parent is explicit, not silently replaced by graph/main");
        var shallow = Path.Combine(output, "history-shallow"); Directory.CreateDirectory(shallow); await Git(shallow, "init", "--initial-branch=trunk");
        await Git(shallow, "fetch", "--depth=1", "--no-tags", root, "new-parent"); await Git(shallow, "checkout", "--no-track", "-b", "feature", "FETCH_HEAD");
        Check((await reader.ReadParentChangesAsync(shallow, shallow, token)).State != "Ready", "Shallow branch without parent refs remains unavailable, no automatic fetch");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<string> Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; process.StandardInput.Close(); var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(string.Join(' ', args) + ": " + await stderr); return (await stdout).Trim();
    }
}
