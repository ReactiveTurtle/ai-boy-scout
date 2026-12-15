using System.Diagnostics;

namespace TodoGraph.Api.Worktrees;

public sealed class GitWorktreeManager : IGitWorktreeManager
{
    public async Task<GitWorktreeDetails> CreateAsync(
        string repositoryPath,
        string taskNumber,
        string parentBranch,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var normalizedTaskNumber = RequiredTaskNumber(taskNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentBranch);
        var normalizedParentBranch = parentBranch.Trim();

        var repositoryRoot = Path.GetFullPath(await RunGitAsync(repositoryPath, ["rev-parse", "--show-toplevel"], cancellationToken));
        var branchName = $"task/{normalizedTaskNumber}";
        await RunGitAsync(repositoryRoot, ["check-ref-format", "--branch", branchName], cancellationToken);
        await RunGitAsync(repositoryRoot,
            ["rev-parse", "--verify", "--end-of-options", $"{normalizedParentBranch}^{{commit}}"],
            cancellationToken);

        var repositoryName = Path.GetFileName(repositoryRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var worktreesDirectory = Path.Combine(Path.GetDirectoryName(repositoryRoot)!, $"{repositoryName}-worktrees");
        var worktreePath = Path.GetFullPath(Path.Combine(worktreesDirectory, normalizedTaskNumber));
        if (Directory.Exists(worktreePath) || File.Exists(worktreePath))
            throw new InvalidOperationException($"Путь worktree уже существует: {worktreePath}");
        if (await GitRefExistsAsync(repositoryRoot, $"refs/heads/{branchName}", cancellationToken))
            throw new InvalidOperationException($"Ветка {branchName} уже существует; worktree не создан.");

        Directory.CreateDirectory(worktreesDirectory);
        await RunGitAsync(
            repositoryRoot,
            ["-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", branchName, "--", worktreePath, normalizedParentBranch],
            cancellationToken);

        return new GitWorktreeDetails(worktreePath, branchName, normalizedParentBranch);
    }

    private static async Task<string> RunGitAsync(string workingDirectory, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = StartGit(workingDirectory, arguments);
        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
        await WaitForExitAsync(process, cancellationToken);
        var output = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {arguments[0]} failed: {error.Trim()}");
        return output.Trim();
    }

    private static async Task<bool> GitRefExistsAsync(string workingDirectory, string reference, CancellationToken cancellationToken)
    {
        using var process = StartGit(workingDirectory, ["show-ref", "--verify", "--quiet", reference]);
        await WaitForExitAsync(process, cancellationToken);
        return process.ExitCode == 0;
    }

    private static async Task WaitForExitAsync(Process process, CancellationToken cancellationToken)
    {
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static Process StartGit(string workingDirectory, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git.exe",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("The git process could not be started.");
        }
        return process;
    }

    private static string RequiredTaskNumber(string? taskNumber)
    {
        var normalized = taskNumber?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) || normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("A valid non-empty task number is required.", nameof(taskNumber));
        return normalized;
    }
}
