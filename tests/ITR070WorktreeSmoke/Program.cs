using System.Diagnostics;
using TodoGraph.Api.Worktrees;

var testRoot = Path.Combine(args.Length > 0 ? args[0] : Path.GetTempPath(), $"todograph-worktree-smoke-{Guid.NewGuid():N}");
var repositoryPath = Path.Combine(testRoot, "service-management");
var worktreesRoot = Path.Combine(testRoot, "service-management-worktrees");
var expectedWorktree = Path.Combine(worktreesRoot, "TRAVELLINE-001");
Directory.CreateDirectory(repositoryPath);

try
{
    await RunGitAsync(repositoryPath, ["init", "--initial-branch=parent-smoke"]);
    await File.WriteAllTextAsync(Path.Combine(repositoryPath, "README.md"), "temporary worktree smoke\n");
    await RunGitAsync(repositoryPath, ["add", "README.md"]);
    await RunGitAsync(repositoryPath, ["-c", "user.name=TodoGraph smoke", "-c", "user.email=smoke@example.invalid", "commit", "-m", "initial"]);

    var worktree = await new GitWorktreeManager().CreateAsync(repositoryPath, "TRAVELLINE-001", "parent-smoke", CancellationToken.None);
    if (Path.GetFullPath(worktree.Path) != Path.GetFullPath(expectedWorktree) || worktree.Branch != "task/TRAVELLINE-001")
        throw new InvalidOperationException("The worktree path or branch name did not follow the configured convention.");
    if (await RunGitAsync(worktree.Path, ["rev-parse", "--abbrev-ref", "HEAD"]) != worktree.Branch)
        throw new InvalidOperationException("The new worktree checked out the wrong branch.");

    var upstream = await TryRunGitAsync(worktree.Path, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"]);
    if (upstream.ExitCode == 0)
        throw new InvalidOperationException("The new task branch unexpectedly has an upstream.");

    var duplicateRejected = false;
    try
    {
        await new GitWorktreeManager().CreateAsync(repositoryPath, "TRAVELLINE-001", "parent-smoke", CancellationToken.None);
    }
    catch (InvalidOperationException)
    {
        duplicateRejected = true;
    }
    if (!duplicateRejected) throw new InvalidOperationException("A duplicate worktree path was not rejected.");

    await RunGitAsync(repositoryPath, ["checkout", "-b", "feature/parent-smoke"]);
    await File.WriteAllTextAsync(Path.Combine(repositoryPath, "README.md"), "feature branch content\n");
    await RunGitAsync(repositoryPath, ["add", "README.md"]);
    await RunGitAsync(repositoryPath, ["-c", "user.name=TodoGraph smoke", "-c", "user.email=smoke@example.invalid", "commit", "-m", "feature"]);
    await RunGitAsync(repositoryPath, ["update-ref", "refs/remotes/origin/main", "parent-smoke"]);

    foreach (var (taskNumber, parentBranch) in new[]
    {
        ("TRAVELLINE-002", "feature/parent-smoke"),
        ("TRAVELLINE-003", "origin/main"),
    })
    {
        var slashWorktree = await new GitWorktreeManager().CreateAsync(repositoryPath, taskNumber, $" {parentBranch} ", CancellationToken.None);
        if (slashWorktree.ParentBranch != parentBranch ||
            await RunGitAsync(slashWorktree.Path, ["rev-parse", "HEAD"]) != await RunGitAsync(repositoryPath, ["rev-parse", parentBranch]))
            throw new InvalidOperationException($"The worktree did not start at the confirmed parent {parentBranch}.");
        if (await RunGitAsync(slashWorktree.Path, ["branch", "--show-current"]) != $"task/{taskNumber}")
            throw new InvalidOperationException("The slash-parent worktree checked out the wrong branch.");
        if ((await TryRunGitAsync(slashWorktree.Path, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"])).ExitCode == 0)
            throw new InvalidOperationException("The slash-parent task branch unexpectedly has an upstream.");
    }

    foreach (var invalidParent in new[] { " ", "feature/missing", "feature/invalid:name" })
    {
        var rejected = false;
        try
        {
            await new GitWorktreeManager().CreateAsync(repositoryPath, "TRAVELLINE-INVALID", invalidParent, CancellationToken.None);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            rejected = true;
        }
        if (!rejected || Directory.Exists(Path.Combine(worktreesRoot, "TRAVELLINE-INVALID")) ||
            (await TryRunGitAsync(repositoryPath, ["show-ref", "--verify", "--quiet", "refs/heads/task/TRAVELLINE-INVALID"])).ExitCode == 0)
            throw new InvalidOperationException($"Invalid parent '{invalidParent}' was not rejected before worktree creation.");
    }

    Console.WriteLine("PASS: worktree conventions, confirmed local/remote parents with slashes, exact parent commits, no upstream, collisions, and invalid-parent rejection.");
}
finally
{
    if (Directory.Exists(worktreesRoot))
    {
        foreach (var directory in Directory.EnumerateDirectories(worktreesRoot))
        {
            var remove = await TryRunGitAsync(repositoryPath, ["worktree", "remove", "--force", directory]);
            if (remove.ExitCode != 0) Console.Error.WriteLine($"Worktree cleanup failed: {remove.Error}");
        }
    }
    if (Directory.Exists(testRoot))
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(testRoot, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(testRoot, recursive: true);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Temporary test directory cleanup failed: {exception.Message}");
        }
    }
}

static async Task<string> RunGitAsync(string directory, IReadOnlyList<string> arguments)
{
    var result = await TryRunGitAsync(directory, arguments);
    if (result.ExitCode != 0) throw new InvalidOperationException($"git {arguments[0]} failed: {result.Error}");
    return result.Output.Trim();
}

static async Task<(int ExitCode, string Output, string Error)> TryRunGitAsync(string directory, IReadOnlyList<string> arguments)
{
    var startInfo = new ProcessStartInfo("git.exe")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
    };
    foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start git.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output, await error);
}
