using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Worktrees;

/// <summary>Mandatory host admission; the session module never trusts a caller's project/directory pair.</summary>
public sealed class UserChatContext(IProjectRepository projects, IPluginProjectAvailability plugins,
    IPluginProjectContext context, IGitWorkspaceRegistry registry, IGitWorktreeSummaryReader summaries,
    IGitWorktreeIdentityReader identities) : IUserChatContext
{
    public async Task<IReadOnlyList<UserChatProject>> ProjectsAsync(string consumer, CancellationToken token)
    {
        var result = new List<UserChatProject>();
        foreach (var project in await projects.ListAsync(token))
        {
            var available = await plugins.EnabledAsync(consumer, project.Id, token);
            result.Add(new(project.Id, project.Name, available, available ? null : "Плагин не подключён/отключён для проекта. Проверьте «Плагины проекта»; обход отключения запрещён."));
        }
        return result;
    }
    public async Task<IReadOnlyList<UserChatDirectory>> DirectoriesAsync(string consumer, Guid projectId, CancellationToken token)
    {
        var repository = await Repository(consumer, projectId, token);
        var snapshot = await registry.ReadAsync(repository, "todograph:user-sessions:" + projectId.ToString("N"), token);
        return snapshot.Resources.Where(item => item.Kind == "Worktree" && item.Exists && !item.Prunable)
            .Select(item => new UserChatDirectory(item.Name, item.Branch)).ToArray();
    }
    public async Task DemandAsync(string consumer, Guid projectId, string directory, CancellationToken token)
    {
        var repository = await Repository(consumer, projectId, token);
        // Admission needs fresh root/registration/access, not file status or branch inventory.
        // Identity is linked-only. Keep the original path for main and legacy admitted cases
        // (e.g. unborn HEAD) that this narrower reader cannot confirm. Never cache admission.
        var identity = Same(repository, directory) ? null : await identities.ReadAsync(repository, directory, token);
        if (identity?.State != "Ready" || string.IsNullOrWhiteSpace(identity.Directory) || !Same(identity.Directory, directory))
        {
            var worktree = await summaries.ReadWorktreeAsync(repository, directory, token);
            if (!worktree.Exists || worktree.Prunable || worktree.Summary.Accessible != true)
                throw new InvalidOperationException("Worktree недоступен. Восстановите каталог/доступ либо отмените запрос и выберите другую рабочую копию.");
        }
        // This action creates an empty chat only; it does not execute tools or mutate Git.
        // Admission of a future prompt is a separate operation, not a reason to stop an existing workflow here.
        if (!await plugins.EnabledAsync(consumer, projectId, token) ||
            !Same(repository, await context.RepositoryAsync(projectId, token)))
            throw new InvalidOperationException("Проект или доступность плагина изменились. Подтвердите настройки и повторите исходный запрос.");
    }
    private async Task<string> Repository(string consumer, Guid project, CancellationToken token)
    {
        if (!await plugins.EnabledAsync(consumer, project, token))
            throw new InvalidOperationException("Плагин недоступен для выбранного проекта. Включите его штатно в настройках проекта; расширения прав не выполняются.");
        return await context.RepositoryAsync(project, token);
    }
    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
