using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Worktrees;

public sealed class PluginProjectContext(IProjectRepository projects, IProcessRunRepository runs, TodoGraphDbContext db) : IPluginProjectContext
{
    public async Task<string> RepositoryAsync(Guid projectId, CancellationToken token) =>
        (await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException()).FullPath;
    public async Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        foreach (var task in project.Tasks.Where(task => task.WorktreePath is { } path && Same(path, directory)))
            if (Active(await runs.GetForProjectTaskAsync(task.Id, token))) throw new InvalidOperationException("В worktree есть активный запуск задачи. Сначала завершите/остановите его штатно.");
        var scope = RepositoryWorkspaceService.Scope(project.FullPath, directory);
        var workspace = await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Scope == scope, token);
        if (workspace is not null && Active(await runs.GetForWorkContextAsync(workspace.Id, token))) throw new InvalidOperationException("В worktree есть активный процесс. Сначала завершите/остановите его штатно.");
    }
    private static bool Active(ProcessRun? run) => run is { Status: not (ProcessRunStatus.Completed or ProcessRunStatus.Stopped or ProcessRunStatus.Superseded) };
    private static bool Same(string a, string b) => RepositoryWorkspaceService.Address(a).Equals(RepositoryWorkspaceService.Address(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
