using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Worktrees;

/// <summary>Host policy for actual awaited mutations. Native lifetime stays with selected owner;
/// consent, exact incarnation/HEAD checks and receipts stay with the consuming plugin.</summary>
public sealed class WorktreeMutationAdmission(IProjectRepository projects, TodoGraphDbContext db,
    IPluginProjectContext context, IGitWorktreeSummaryReader git, TaskApplicationRuntime runtime,
    ApplicationLaunchBindings bindings) : IWorktreeMutationAdmission
{
    public async Task<IWorktreeMutationAdmissionScope> EnterAsync(string consumerId, WorktreeMutationContext expected, CancellationToken token)
    {
        if (!ApplicationLaunchBindings.ValidId(consumerId) || expected.ProjectId == Guid.Empty || expected.RequestId == Guid.Empty)
            throw new ArgumentException("Требуются вызывающий плагин, проект и исходный UUID.");
        var repository = RepositoryWorkspaceService.Address(expected.Repository);
        var directory = RepositoryWorkspaceService.Address(expected.Directory);
        if (PluginGit.Same(repository, directory)) throw new ArgumentException("Основную копию проекта изменять этим действием нельзя.");
        var project = await projects.GetByIdAsync(expected.ProjectId, token) ?? throw new KeyNotFoundException("Проект недоступен.");
        if (!PluginGit.Same(repository, project.FullPath)) throw new InvalidOperationException("Корень проекта изменился после подтверждения операции.");
        PluginGit.DemandPlain(repository); PluginGit.DemandPlain(directory);
        var common = PluginGit.Address(await PluginGit.Required(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        FileStream? repositoryLease = null; IDisposable? projectLease = null;
        try
        {
            repositoryLease = PluginGit.Lease(common);
            var admission = runtime.BeginWorktreeMutation(project, expected.RequestId, token); projectLease = admission.Scope;
            var captured = expected with { Repository = repository, Directory = directory };
            await Revalidate(captured, admission.Binding, common, token);
            var result = new Scope(this, captured, admission.Binding, common, projectLease, repositoryLease);
            projectLease = null; repositoryLease = null; return result;
        }
        catch (Exception error) when (error is IOException or DbException)
        { throw new InvalidOperationException("Защита изменения worktree не подтверждена; callback не вызван. Сохраните исходный UUID и восстановите доступ. " + error.Message); }
        finally { try { projectLease?.Dispose(); } finally { repositoryLease?.Dispose(); } }
    }

    private async Task Revalidate(WorktreeMutationContext expected, ApplicationLaunchBinding binding, string common, CancellationToken token)
    {
        var root = await db.Projects.AsNoTracking().Where(item => item.Id == expected.ProjectId).Select(item => item.FullPath).SingleOrDefaultAsync(token);
        if (root is null || !PluginGit.Same(root, expected.Repository) || bindings.Read(expected.ProjectId) != binding)
            throw new InvalidOperationException("Корень или обязательная привязка изменились; mutation не разрешена для нового контекста.");
        PluginGit.DemandPlain(root); PluginGit.DemandPlain(expected.Directory);
        if (!PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), common))
            throw new InvalidOperationException("Общий Git-каталог изменился после допуска.");
        var row = await git.ReadWorktreeAsync(root, expected.Directory, token);
        if (!PluginGit.Same(row.Path, expected.Directory) || row.IsMainWorktree || row.Locked || string.IsNullOrWhiteSpace(row.Head))
            throw new InvalidOperationException("Не подтверждена дополнительная незаблокированная регистрация worktree.");
        // A registered but missing/unavailable path is NOT permission to delete. The owner
        // repeats mode-specific absence/incarnation/content/HEAD/consent checks in the callback.
        await context.DemandIdleAsync(expected.ProjectId, expected.Directory, token);
        token.ThrowIfCancellationRequested();
    }

    private sealed class Scope(WorktreeMutationAdmission policy, WorktreeMutationContext context, ApplicationLaunchBinding binding,
        string common, IDisposable project, IDisposable repository) : IWorktreeMutationAdmissionScope
    {
        private IDisposable? heldProject = project, heldRepository = repository;
        public WorktreeMutationContext Context => context;
        public string? SelectedOwnerId => binding.PluginId;
        public string? RequiredGuardContract => binding.WorktreeGuardContract;
        public Task RevalidateAsync(CancellationToken token) => policy.Revalidate(context, binding, common, token);
        public ValueTask DisposeAsync()
        {
            try { Interlocked.Exchange(ref heldProject, null)?.Dispose(); }
            finally { Interlocked.Exchange(ref heldRepository, null)?.Dispose(); }
            return ValueTask.CompletedTask;
        }
    }
}
