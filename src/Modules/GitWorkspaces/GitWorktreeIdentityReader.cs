using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitWorktreeIdentityReader : IGitWorktreeIdentityReader
{
    public async Task<GitWorktreeIdentity> ReadAsync(string repositoryPath, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory) ||
            string.IsNullOrWhiteSpace(repositoryPath) || !Path.IsPathFullyQualified(repositoryPath) || !Directory.Exists(repositoryPath))
            return Unavailable("Каталог worktree недоступен или задан не абсолютным путём.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var ct = deadline.Token;
            var path = GitRegistryInventory.NormalizePath(directory);
            var repository = GitRegistryInventory.NormalizePath(repositoryPath);
            // Fixed-size independent reads: no scan of files/branches and no status/fetch gate.
            var projectRead = Location(repository, ct); var worktreeRead = Location(path, ct);
            await Task.WhenAll(projectRead, worktreeRead);
            var project = await projectRead; var worktree = await worktreeRead;
            if (GitRegistryInventory.PathKey(project.Root) != GitRegistryInventory.PathKey(repository) ||
                GitRegistryInventory.PathKey(worktree.Root) != GitRegistryInventory.PathKey(path) || project.Common != worktree.Common)
                return Unavailable("Каталог не является корнем worktree указанного репозитория.");
            var trees = await GitRegistryInventory.ReadWorktreesAsync(repository, ct);
            var tree = trees.SingleOrDefault(item => item.Key == GitRegistryInventory.PathKey(path));
            if (tree is null || !tree.Exists || tree.IsMainWorktree || tree.Prunable)
                return Unavailable("Выберите существующий зарегистрированный linked worktree этого проекта, не основную копию.");
            var headRead = GitStatusReader.GitAsync(path, ["rev-parse", "--verify", "HEAD"], ct);
            var branchRead = GitStatusReader.GitAsync(path, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct);
            var finalProject = Location(repository, ct); var finalWorktree = Location(path, ct);
            await Task.WhenAll((Task)headRead, branchRead, finalProject, finalWorktree);
            var head = await headRead; var branch = await branchRead;
            if (head.ExitCode != 0 || branch.ExitCode is not (0 or 1))
                return Unavailable("Не удалось подтвердить HEAD и ветку worktree.");
            if (head.Output != tree.Head || (branch.ExitCode == 0 ? branch.Output : null) != tree.Branch)
                return Unavailable("Ветка или HEAD worktree изменились во время проверки. Перечитайте состояние.");
            if (!Same(project, await finalProject) || !Same(worktree, await finalWorktree))
                return Unavailable("Принадлежность worktree изменилась во время проверки. Перечитайте состояние.");
            return new("Ready", null, path, tree.Branch, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Unavailable("Проверка принадлежности worktree не завершилась вовремя. Новый запуск не разрешён; перечитайте состояние."); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Unavailable("Не удалось подтвердить принадлежность worktree этому репозиторию. Проверьте каталог и доступ к Git."); }
    }

    private static bool Same((string Root, string Common) left, (string Root, string Common) right) =>
        GitRegistryInventory.PathKey(left.Root) == GitRegistryInventory.PathKey(right.Root) && left.Common == right.Common;

    private static async Task<(string Root, string Common)> Location(string path, CancellationToken token)
    {
        var result = await GitStatusReader.GitAsync(path, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir"], token);
        if (result.ExitCode != 0) throw new InvalidOperationException("Git identity недоступна.");
        var fields = result.Output.Split('\n');
        if (fields.Length == 2)
            return (GitRegistryInventory.NormalizePath(fields[0].TrimEnd('\r')), GitRegistryInventory.PathKey(GitRegistryInventory.NormalizePath(fields[1].TrimEnd('\r'))));
        // Paths may contain newlines. Never guess the boundary between identities.
        var root = await GitStatusReader.GitAsync(path, ["rev-parse", "--show-toplevel"], token);
        var common = await GitStatusReader.GitAsync(path, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        if (root.ExitCode != 0 || common.ExitCode != 0) throw new InvalidOperationException("Git identity недоступна.");
        return (GitRegistryInventory.NormalizePath(root.Output), GitRegistryInventory.PathKey(GitRegistryInventory.NormalizePath(common.Output)));
    }

    private static GitWorktreeIdentity Unavailable(string message) => new("Unavailable", message, null, null, DateTimeOffset.UtcNow);
}
