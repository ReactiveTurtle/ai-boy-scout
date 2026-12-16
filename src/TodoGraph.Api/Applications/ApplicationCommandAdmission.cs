using System.Text.Json;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Applications;

/// <summary>Host-owned checks around the short dispatch of an independent application command.
/// The returned lease coordinates existing project configuration and repository mutations,
/// not application lifetime. No native launch receipts or process handles are created.</summary>
public sealed class ApplicationCommandAdmission(IProjectRepository projects, TodoGraphDbContext db,
    IGitWorktreeIdentityReader git, IPluginProjectContext context, TaskApplicationRuntime runtime) : IApplicationCommandAdmission
{
    public async Task<IDisposable> EnterAsync(Guid projectId, string pluginId, JsonElement input, CancellationToken token)
        => await EnterAsync(projectId, pluginId, input, null, token);

    public async Task<IDisposable> EnterAsync(Guid projectId, string pluginId, JsonElement input, string? worktreeGuardContract, CancellationToken token)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var requestId) || requestId == Guid.Empty ||
            !input.TryGetProperty("directory", out var path) || path.ValueKind != JsonValueKind.String ||
            !input.TryGetProperty("expectedProfileVersion", out var version) || version.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(version.GetString()) ||
            !input.TryGetProperty("expectedBindingRevision", out var revision) || revision.ValueKind != JsonValueKind.Number || !revision.TryGetInt64(out var bindingRevision) || bindingRevision < 1)
            throw new ArgumentException("Host admission требует исходный UUID, directory и ожидаемые версии профиля/привязки.");
        var directory = path.GetString()!;
        if (directory.Length > 4096 || !Path.IsPathFullyQualified(directory) || directory.Any(char.IsControl))
            throw new ArgumentException("Передайте абсолютный linked worktree.");
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException("Проект недоступен.");
        var repository = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.FullPath));
        if (WorktreeApplicationAddress.Same(repository, directory)) throw new ArgumentException("Основная копия не является worktree запуска.");
        PluginGit.DemandPlain(repository); PluginGit.DemandPlain(directory);
        var common = await PluginGit.Required(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        FileStream? repositoryLease = PluginGit.Lease(common);
        IDisposable? dispatch = null;
        try
        {
            var identity = await git.ReadAsync(repository, directory, token);
            if (identity.State != "Ready" || identity.Directory is null || !WorktreeApplicationAddress.Same(identity.Directory, directory))
                throw new InvalidOperationException(identity.Message ?? "Linked worktree не подтверждён.");
            var workspaceScope = RepositoryWorkspaceService.Scope(repository, directory);
            if (await db.RepositoryWorkspaces.AsNoTracking().AnyAsync(row => row.ProjectId == projectId && row.Scope == workspaceScope && row.IsArchived, token))
                throw new InvalidOperationException("Контекст worktree архивирован. Восстановите его штатным действием; команда не передана.");
            await context.DemandIdleAsync(projectId, directory, token);
            dispatch = runtime.BeginCommandDispatch(project, requestId, pluginId, version.GetString()!, bindingRevision, worktreeGuardContract, token);
            var currentRoot = await db.Projects.AsNoTracking().Where(row => row.Id == projectId).Select(row => row.FullPath).SingleOrDefaultAsync(token);
            if (currentRoot is null || !WorktreeApplicationAddress.Same(currentRoot, repository))
                throw new InvalidOperationException("Корень проекта изменился до передачи команды. Перечитайте контекст.");
            token.ThrowIfCancellationRequested();
            var lease = new DispatchLease(dispatch, repositoryLease);
            dispatch = null; repositoryLease = null;
            return lease;
        }
        catch (Exception error) when (error is IOException or DbException)
        {
            throw new InvalidOperationException("Host admission не подтверждён; callback не вызван. Сохраните исходный UUID и восстановите доступ к binding/репозиторию. " + error.Message);
        }
        finally { try { dispatch?.Dispose(); } finally { repositoryLease?.Dispose(); } }
    }

    private sealed class DispatchLease(IDisposable dispatch, IDisposable repository) : IDisposable
    {
        private IDisposable? heldDispatch = dispatch;
        private IDisposable? heldRepository = repository;
        public void Dispose()
        {
            try { Interlocked.Exchange(ref heldDispatch, null)?.Dispose(); }
            finally { Interlocked.Exchange(ref heldRepository, null)?.Dispose(); }
        }
    }
}
