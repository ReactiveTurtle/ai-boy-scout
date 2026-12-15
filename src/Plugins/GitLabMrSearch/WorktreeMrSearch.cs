using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class WorktreeMrSearch(IPluginProjectContext projects, IGitWorktreeSummaryReader summaries,
    GitLabConnection connection, GitLabReader reader, IPluginProjectSettings settings)
{
    public Task<MrSearchView> FindAsync(Guid projectId, string directory, CancellationToken token) =>
        FindCoreAsync<GitObservation>(projectId, directory, async (path, ct) =>
        {
            var state = await PluginGit.Observe(projects, summaries, projectId, path, ct);
            var branch = state.Branch is { } reference && reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? reference[11..] : state.Branch;
            return new(state.Directory, branch, state.Token, state);
        }, token, TimeSpan.FromSeconds(90));

    internal Task<MrSearchView> FindTagAsync(Guid projectId, string repository, string directory, string branch,
        Func<CancellationToken, Task> demandRepository, CancellationToken token) =>
        FindCoreAsync<MrTagWorktree>(projectId, directory, async (path, ct) =>
        {
            var state = await MrTagWorktree.ReadAsync(repository, path, branch, ct);
            await demandRepository(ct);
            return new(state.Directory, state.Branch, PluginGit.Digest(state.Directory + "\0" + state.Head + "\0" + state.Branch), state);
        }, token);

    private sealed record Observation<T>(string Directory, string? Branch, string Token, T Identity);

    private async Task<MrSearchView> FindCoreAsync<T>(Guid projectId, string directory,
        Func<string, CancellationToken, Task<Observation<T>>> observe, CancellationToken token, TimeSpan? searchTimeout = null)
    {
        var callerToken = token;
        // The tag worker already owns the deadline for the whole refresh.
        using var budget = searchTimeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        if (searchTimeout is { } timeout) budget!.CancelAfter(timeout);
        try
        {
            token = budget?.Token ?? token;
            var state = await observe(directory, token);
            if (state.Branch is null) throw new InvalidOperationException("В Detached HEAD поиск MR невозможен. Переключитесь на именованную ветку или укажите URL вручную.");
            var branch = state.Branch;
            var access = await connection.CaptureAsync(projectId, token);
            if (access.Server is null) throw new InvalidOperationException("Сначала настройте подключение GitLab проекта.");
            var paths = await GitLabRemotes.RemoteProjects(state.Directory, access, token);
            var found = new List<MrCandidate>();
            foreach (var path in paths)
            {
                await DemandEnabled(projectId, token);
                found.AddRange(await reader.FindBranchAsync(access, path, branch, token));
            }
            var after = await observe(state.Directory, token);
            if (state != after || !(await GitLabRemotes.RemoteProjects(state.Directory, access, token)).SequenceEqual(paths))
                throw new InvalidOperationException("Worktree, ветка или remote изменились во время поиска. Перечитайте состояние и повторите поиск.");
            await connection.DemandRevisionAsync(projectId, access.Revision, token); await DemandEnabled(projectId, token);
            return new(state.Directory, branch, state.Token, access.Revision, paths, found.DistinctBy(item => item.Url)
                .OrderBy(item => item.State == "opened" ? 0 : item.State == "locked" ? 1 : 2).ThenByDescending(item => item.Iid).ToArray(),
                paths.Length == 0 ? "Нет подходящего remote настроенного сервера GitLab. Настройте remote в Git и повторите поиск либо укажите URL MR вручную." : null);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new InvalidOperationException("Истекло ожидание поиска GitLab. Поиск можно повторить после восстановления доступа; ручной URL сохранён."); }
    }

    private async Task DemandEnabled(Guid projectId, CancellationToken token)
    {
        if ((await settings.DisabledAsync(projectId, token)).Contains("gitlab-mr-search"))
            throw new InvalidOperationException("Плагин GitLab отключён для проекта. Поиск не применяется; проверьте настройки плагинов проекта.");
    }

}
