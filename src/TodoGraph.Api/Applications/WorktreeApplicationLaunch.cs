using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.Development;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartWorktreeApplication(string Directory, string ExpectedProfileVersion, long ExpectedBindingRevision, string[]? Components);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StopWorktreeApplication(string Directory, Guid ExpectedInstanceId);
public sealed record WorktreeApplicationService(string Name, string State, int? Pid, int[] ProcessIds, int? ExitCode,
    string? Error, ApplicationPortStatus[] Ports, string[] Output)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? StartedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? InstanceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? LastOperationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanStart { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanStop { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? StartDisabledReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? StopDisabledReason { get; init; }
    public ApplicationComponentActionView[] Actions { get; init; } = [];
}
public sealed record WorktreeApplicationView(string Directory, string? Branch, Guid? OwnerId, Guid? InstanceId, string? ProviderId,
    long BindingRevision, string ProfileVersion, ApplicationLaunchComponent[]? Components, string[]? SelectedComponents,
    bool Supported, bool CanStart, bool CanStop, string? StartDisabledReason, WorktreeApplicationService[] Services, DateTimeOffset ObservedAt)
{
    public IReadOnlyList<ModuleContracts.Applications.ApplicationLaunchPresentationEntry> LaunchPresentation { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndependentComponents { get; init; }
}

/// <summary>Host authority at a real Git directory, not a synthetic task/process and not another launch registry.</summary>
public sealed partial class WorktreeApplicationLaunch(IProjectRepository projects, TodoGraphDbContext db, IGitWorktreeIdentityReader git,
    DevelopmentWorktreeGate contextGate, TaskApplicationRuntime runtime, ApplicationLaunchAttempts attempts)
{
    public async Task<WorktreeApplicationView> ReadAsync(Guid projectId, string directory, CancellationToken token)
    {
        var (project, path, branch, unavailable) = await Address(projectId, directory, token);
        var owner = await Owner(project, path, token);
        var status = owner is null ? runtime.GetProfile(project).IndependentComponents
            ? await runtime.GetComponentApplicationAsync(project, null, path, token) : runtime.PreviewWorktree(project, path)
            : await runtime.GetApplicationAsync(project, owner, path, token);
        var selection = await runtime.ReadLaunchSelectionAsync(project.Id, token);
        var current = runtime.ActiveAtWorktree(project.Id, path);
        var reason = unavailable ?? status.StartDisabledReason;
        if (selection.PluginId is null) reason = "Выберите провайдера запуска в настройках проекта. Это общий выбор для всех worktree, не установка и не Start.";
        return new(path, branch, owner?.Id, current?.InstanceId, selection.PluginId, selection.Revision,
            status.Profile.Version, status.Profile.StartComponents, status.SelectedComponents, status.Supported,
            status.CanStart && reason is null, status.CanStop && current is not null, reason,
            status.Services.Select(service => new WorktreeApplicationService(service.Name, service.State, service.Pid, service.ProcessIds,
                service.ExitCode, service.Error, service.Ports, service.Output)
                { StartedAt = service.StartedAt, InstanceId = service.InstanceId, LastOperationId = service.LastOperationId, CanStart = unavailable is null && service.CanStart, CanStop = service.CanStop,
                    StartDisabledReason = unavailable ?? service.StartDisabledReason, StopDisabledReason = service.StopDisabledReason,
                    Actions = service.Actions.Select(action => unavailable is null ? action : action with { CanRun = false, DisabledReason = unavailable }).ToArray() }).ToArray(), status.ObservedAt)
        { IndependentComponents = status.IndependentComponents, LaunchPresentation = status.LaunchPresentation };
    }

    public async Task<WorktreeApplicationView> StartAsync(Guid projectId, StartWorktreeApplication input, CancellationToken token)
    {
        var (project, path, branch, unavailable) = await Address(projectId, input.Directory, token);
        if (unavailable is not null) throw new InvalidOperationException(unavailable);
        WorktreeApplicationAddress.DemandPlain(path);
        var selection = await runtime.ReadLaunchSelectionAsync(projectId, token);
        if (selection.PluginId is null || selection.Revision != input.ExpectedBindingRevision)
            throw new InvalidOperationException("Выбор провайдера отсутствует или изменился. Перечитайте настройки проекта; установка/выбор не выполняются автоматически.");
        var profile = runtime.GetProfile(project);
        if (string.IsNullOrWhiteSpace(input.ExpectedProfileVersion) || profile.Version != input.ExpectedProfileVersion)
            throw new InvalidOperationException("Профиль запуска изменился. Перечитайте статус worktree перед Start.");
        ApplicationProfileStore.Validate(profile);
        _ = ApplicationStartComposition.Resolve(profile, input.Components);
        var workspace = await WorkspaceForStart(project, path, branch, token);
        await runtime.StartApplicationAsync(project, workspace, path, input.Components, input.ExpectedProfileVersion, token: token,
            expectedBindingRevision: input.ExpectedBindingRevision);
        return await ReadAsync(projectId, path, token);
    }

    private async Task<RepositoryWorkspace> WorkspaceForStart(Project project, string path, string? branch, CancellationToken token,
        Action<RepositoryWorkspace>? validate = null)
    {
        RepositoryWorkspace workspace;
        using (contextGate.TryEnter(path) ?? throw new InvalidOperationException("Контекст worktree занят. Дождитесь завершения текущего действия и перечитайте статус."))
        {
            var scope = RepositoryWorkspaceService.Scope(project.FullPath, path);
            workspace = await db.RepositoryWorkspaces.SingleOrDefaultAsync(item => item.ProjectId == project.Id && item.Scope == scope, token)
                ?? RepositoryWorkspace.Create(project.Id, project.FullPath, path, scope, branch);
            if (workspace.IsArchived) throw new InvalidOperationException("Контекст worktree архивирован. Восстановите именно его штатным действием; архивная задача не нужна.");
            var active = runtime.ActiveAtWorktree(project.Id, path);
            var saved = await attempts.ReadAtWorktreeAsync(project.Id, path, token);
            if (active is { } live && live.OwnerId != workspace.Id || saved is not null && saved.Key.TaskId != workspace.Id)
                throw new InvalidOperationException("В worktree уже есть экземпляр или сохранённая попытка. Откройте его статус/Stop; другой owner не даёт права повторить запуск.");
            validate?.Invoke(workspace);
            if (db.Entry(workspace).State == EntityState.Detached)
            {
                // Only explicit Start enrolls a logical workspace and its existing
                // policy settings. No ProjectTask/process/native session is created.
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await RepositoryWorkspaceEnrollment.AddAsync(db, workspace, token);
                await transaction.CommitAsync(token);
            }
        }
        return workspace;
    }

    public async Task<WorktreeApplicationView> StopAsync(Guid projectId, StopWorktreeApplication input, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var path = WorktreeApplicationAddress.Full(input.Directory);
        var owner = await Owner(project, path, token) ?? throw new InvalidOperationException("В этом worktree нет управляемого владельца. Чужие процессы не остановлены.");
        // A changed/removed Git directory cannot revoke cleanup of an exact known
        // process. Stop still requires the same project/path/owner/instance handle.
        if (input.ExpectedInstanceId == Guid.Empty) throw new ArgumentException("Перечитайте точный экземпляр перед Stop.");
        await runtime.StopAtWorktreeAsync(project, owner, path, input.ExpectedInstanceId, token);
        return await ReadAsync(projectId, path, token);
    }

    private async Task<IProcessWorkContext?> Owner(Project project, string path, CancellationToken token)
    {
        var active = runtime.ActiveAtWorktree(project.Id, path);
        var saved = await attempts.ReadAtWorktreeAsync(project.Id, path, token);
        var id = active?.OwnerId ?? saved?.Key.TaskId;
        if (id is { } known)
            return await projects.GetWorkContextAsync(project.Id, known, token)
                ?? throw new InvalidOperationException("Сохранённый владелец запуска недоступен. Восстановите исходный контекст и сверьте квитанцию; новый запуск не разрешён.");
        var scope = RepositoryWorkspaceService.Scope(project.FullPath, path);
        return await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == project.Id && item.Scope == scope, token);
    }

    private async Task<(Project Project, string Path, string? Branch, string? Unavailable)> Address(Guid projectId, string directory, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var path = WorktreeApplicationAddress.Full(directory);
        if (WorktreeApplicationAddress.Same(project.FullPath, path)) throw new ArgumentException("Откройте зарегистрированный linked worktree, не основную копию проекта.");
        var state = await git.ReadAsync(project.FullPath, path, token);
        return (project, path, state.Branch, state.State == "Ready" ? null : state.Message ?? "Worktree недоступен или не зарегистрирован в этом проекте.");
    }
}
