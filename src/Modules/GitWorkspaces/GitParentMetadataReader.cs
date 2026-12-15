using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitParentMetadataReader(GitStatusReader status) : IGitParentMetadataReader
{
    public async Task<GitParentMetadataSnapshot> ReadAsync(string repositoryPath, string directory, CancellationToken token)
    {
        var observed = await status.ReadWorktreeAsync(repositoryPath, directory, null, false, token);
        static GitParentMetadataSnapshot Unavailable(string state, string? message) => new(state, message, null, null, null);
        if (observed.State != "Ready") return Unavailable(observed.State, observed.Message);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        try
        {
            var root = observed.WorktreePath!;
            var head = await GitStatusReader.GitAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "HEAD"], ct);
            if (head.ExitCode != 0) return Unavailable("NoHead", "HEAD ещё не существует. Родительская ветка недоступна.");
            var parent = await GitParentBranchDetector.DetectAsync(root, head.Output, ct);
            if (parent.State != "Ready") return Unavailable(parent.State, parent.Message);
            var finalHead = await GitStatusReader.GitAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "HEAD"], ct);
            if (finalHead.ExitCode != 0 || finalHead.Output != head.Output || !await GitParentBranchDetector.StillCurrentAsync(root, parent, ct))
                return Unavailable("ChangedDuringRead", "Ветка, родитель или история изменились. Перечитайте счётчики.");
            return new("Ready", null, parent.Reference, parent.Tip, head.Output);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Unavailable("Unavailable", "Определение родителя не завершилось за 30 секунд."); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        { return Unavailable("Unavailable", "Не удалось прочитать локальную историю родителя. Проверьте Git и повторите чтение."); }
    }
}
