using System.Diagnostics;

var root = Path.Combine(args[0], $"worktree-rebase-{Guid.NewGuid():N}");
var repository = Directory.CreateDirectory(Path.Combine(root, "repository")).FullName;
var worktree = Path.Combine(root, "task-worktree");
const string parent = "feature/confirmed-parent";
const string child = "feature/task-child";
const string taskContent = "Keep the task's own change\n";
try
{
    await Run(repository, "init", "-b", parent);
    await File.WriteAllTextAsync(Path.Combine(repository, "parent.txt"), "Parent version one\n");
    await File.WriteAllTextAsync(Path.Combine(repository, "shared.txt"), "Original shared content\n");
    await Commit(repository, "Initial parent");
    var originalParent = await Run(repository, "rev-parse", parent);
    await Run(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", child, worktree, parent);
    await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), taskContent);
    await Commit(worktree, "Own task change");
    var originalChild = await Run(worktree, "rev-parse", "HEAD");
    Check((await Inspect(worktree, "rev-parse", "--symbolic-full-name", "@{u}")).Code != 0, "Fixture unexpectedly has an upstream.");

    // The same parent branch has advanced normally since the task branch was created.
    await File.WriteAllTextAsync(Path.Combine(repository, "parent.txt"), "Parent version two\n");
    await Commit(repository, "Advance confirmed parent");
    var advancedParent = await Run(repository, "rev-parse", parent);
    Check((await Inspect(worktree, "merge-base", "--is-ancestor", advancedParent, "HEAD")).Code == 1,
        "Fixture did not reproduce the confirmed-parent ancestry mismatch.");
    Check((await Run(worktree, "status", "--porcelain=v2", "--untracked-files=all")).Length == 0, "Task worktree is not clean.");
    Check((await Inspect(repository, "merge-base", "--is-ancestor", originalParent, advancedParent)).Code == 0,
        "Ordinary rebase was selected for a rewritten parent.");
    await Run(worktree, "rebase", advancedParent);
    var firstRebasedChild = await Run(worktree, "rev-parse", "HEAD");
    await Verify(advancedParent, "Parent version two\n");
    Check((await Run(worktree, "-c", "color.ui=false", "range-diff", $"{originalParent}..{originalChild}", $"{advancedParent}..{firstRebasedChild}")).Contains(" = "),
        "Ordinary rebase did not preserve the task patch.");
    Check((await Inspect(worktree, "merge-base", "--is-ancestor", advancedParent, "HEAD")).Code == 0,
        "A prepared worktree would be mistaken for a stale one on the next check.");

    // Rewritten parent: the common ancestor alone is insufficient; use the proven old parent tip.
    await File.WriteAllTextAsync(Path.Combine(repository, "parent.txt"), "Rewritten parent version two\n");
    await Run(repository, "add", "parent.txt");
    await Run(repository, "-c", "user.name=Rebase smoke", "-c", "user.email=rebase-smoke@example.invalid", "commit", "--amend", "-m", "Rewrite confirmed parent");
    var rewrittenParent = await Run(repository, "rev-parse", parent);
    Check(rewrittenParent != advancedParent && (await Inspect(repository, "merge-base", "--is-ancestor", advancedParent, rewrittenParent)).Code == 1,
        "Fixture did not rewrite the parent history.");
    Check((await Inspect(worktree, "merge-base", "--is-ancestor", rewrittenParent, "HEAD")).Code == 1 &&
          (await Inspect(worktree, "merge-base", "--is-ancestor", advancedParent, "HEAD")).Code == 0,
        "The old parent is not a proven ancestor of the child.");
    Check(await Run(repository, "merge-base", "--fork-point", parent, child) == advancedParent,
        "The old parent could not be recovered from the fixture's reflog.");
    await Run(worktree, "rebase", "--onto", rewrittenParent, advancedParent);
    var secondRebasedChild = await Run(worktree, "rev-parse", "HEAD");
    await Verify(rewrittenParent, "Rewritten parent version two\n");
    Check((await Run(worktree, "-c", "color.ui=false", "range-diff", $"{advancedParent}..{firstRebasedChild}", $"{rewrittenParent}..{secondRebasedChild}")).Contains(" = "),
        "Dependent --onto rebase replayed the wrong commits or changed the task patch.");

    // Inspection distinguishes errors from a valid ancestry mismatch and detects user work before rebase.
    Check((await Inspect(worktree, "merge-base", "--is-ancestor", "refs/heads/missing-parent", "HEAD")).Code > 1,
        "An invalid ref was indistinguishable from a valid non-ancestor.");
    await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), "Uncommitted user work\n");
    await File.WriteAllTextAsync(Path.Combine(worktree, "untracked.txt"), "Untracked user work\n");
    var dirty = await Run(worktree, "status", "--porcelain=v2", "--untracked-files=all");
    Check(dirty.Contains("task.txt") && dirty.Contains("untracked.txt") && await Run(worktree, "rev-parse", "HEAD") == secondRebasedChild &&
          await File.ReadAllTextAsync(Path.Combine(worktree, "task.txt")) == "Uncommitted user work\n",
        "Dirty/untracked preconditions were not observable without changing user work.");
    // Restore only this test's own fixture files; no reset/stash is used by the workflow.
    await File.WriteAllTextAsync(Path.Combine(worktree, "task.txt"), taskContent);
    File.Delete(Path.Combine(worktree, "untracked.txt"));

    await File.WriteAllTextAsync(Path.Combine(worktree, "shared.txt"), "Task-side conflicting content\n");
    await Commit(worktree, "Task conflict fixture");
    await File.WriteAllTextAsync(Path.Combine(repository, "shared.txt"), "Parent-side conflicting content\n");
    await Commit(repository, "Parent conflict fixture");
    var conflictingParent = await Run(repository, "rev-parse", parent);
    var conflict = await Inspect(worktree, "rebase", conflictingParent);
    Check(conflict.Code != 0 && (await Run(worktree, "diff", "--name-only", "--diff-filter=U")).Contains("shared.txt") &&
          Directory.Exists(await Run(worktree, "rev-parse", "--git-path", "rebase-merge")) &&
          await Run(repository, "rev-parse", parent) == conflictingParent,
        "A conflicting rebase was not left detectably incomplete or changed the parent ref.");
    Console.WriteLine("PASS: temporary existing worktree rebases onto an advanced confirmed parent; rewritten parent uses a proven old SHA and --onto; parent refs, child branch/path, own patch/content and absent upstream are preserved; ancestry errors, dirty/untracked files and conflicts are distinguishable. No real project branch was rebased.");
}
finally
{
    // Teardown is confined to this test-owned temporary repository, including its deliberate conflict.
    if (Directory.Exists(Path.Combine(repository, ".git")) && Directory.Exists(worktree))
    {
        await Inspect(worktree, "rebase", "--abort");
        await Inspect(repository, "worktree", "remove", "--force", worktree);
    }
    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(root, recursive: true);
}

async Task Verify(string parentSha, string expectedParentContent)
{
    Check((await Inspect(worktree, "merge-base", "--is-ancestor", parentSha, "HEAD")).Code == 0 &&
          await Run(repository, "rev-parse", parent) == parentSha && await Run(worktree, "branch", "--show-current") == child &&
          await Run(worktree, "rev-list", "--count", $"{parentSha}..HEAD") == "1" &&
          (await File.ReadAllTextAsync(Path.Combine(worktree, "task.txt"))).Replace("\r\n", "\n") == taskContent &&
          (await File.ReadAllTextAsync(Path.Combine(worktree, "parent.txt"))).Replace("\r\n", "\n") == expectedParentContent &&
          (await Run(worktree, "status", "--porcelain=v2", "--untracked-files=all")).Length == 0 &&
          (await Inspect(worktree, "rev-parse", "--symbolic-full-name", "@{u}")).Code != 0,
        "Rebase lost ancestry, task work, path/branch identity, clean state or tracking semantics.");
    var worktrees = await Run(repository, "worktree", "list", "--porcelain");
    Check(worktrees.Split('\n').Count(line => line.StartsWith("worktree ")) == 2 && Directory.Exists(worktree),
        "The existing task worktree was replaced by a duplicate or removed.");
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task Commit(string directory, string message)
{
    await Run(directory, "add", ".");
    await Run(directory, "-c", "user.name=Rebase smoke", "-c", "user.email=rebase-smoke@example.invalid", "commit", "-m", message);
}
static async Task<string> Run(string directory, params string[] arguments)
{
    var result = await Inspect(directory, arguments);
    if (result.Code != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {result.Error}");
    return result.Output.Trim();
}
static async Task<(int Code, string Output, string Error)> Inspect(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("core.longpaths=true");
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output, await error);
}
