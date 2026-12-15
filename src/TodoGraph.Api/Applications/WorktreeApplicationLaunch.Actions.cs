namespace TodoGraph.Api.Applications;

public sealed partial class WorktreeApplicationLaunch
{
    public async Task<ApplicationComponentActionOperation> RunComponentActionAsync(Guid projectId, RunWorktreeComponentAction input, CancellationToken token)
    {
        if (input.OperationId == Guid.Empty) throw new ArgumentException("Передайте UUID исходного действия.");
        var (project, path, branch, unavailable) = await Address(projectId, input.Directory, token);
        if (unavailable is not null) throw new InvalidOperationException(unavailable);
        WorktreeApplicationAddress.DemandPlain(path);
        var profile = runtime.GetProfile(project);
        if (!profile.IndependentComponents || profile.Version != input.ExpectedProfileVersion) throw new InvalidOperationException("Независимый профиль отсутствует или изменился; перечитайте статус.");
        var selection = await runtime.ReadLaunchSelectionAsync(projectId, token);
        if (selection.PluginId is null || selection.Revision != input.ExpectedBindingRevision ||
            !selection.Providers.Any(provider => provider.PluginId == selection.PluginId && provider.Enabled && provider.ComponentActions.Any(action =>
                action.Component == input.Component && action.Id == input.ActionId && action.Contract == input.ExpectedContract)))
            throw new InvalidOperationException("Действие или его contract не подтверждены провайдером. Запросите настройку или совместимое обновление; Start не выполняется.");
        var workspace = await WorkspaceForStart(project, path, branch, token,
            owner => ApplicationLaunchProviderRequests.CaptureComponent(project, owner, path, profile, input.Component, input.ExpectedProfileVersion));
        return await runtime.RunComponentActionAsync(project, workspace, path, input, token);
    }

    private async Task<ApplicationLaunchAttempt> ResolveComponentAction(Guid projectId, string directory, Guid operationId, CancellationToken token)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Передайте UUID исходного действия.");
        if (await projects.GetByIdAsync(projectId, token) is null) throw new KeyNotFoundException();
        var attempt = await attempts.ReadByIdAsync(projectId, operationId, token) ?? throw new KeyNotFoundException();
        if (attempt.Intent.Action is null || !WorktreeApplicationAddress.Same(attempt.Intent.Services[0].WorktreePath, directory)) throw new KeyNotFoundException();
        return attempt;
    }

    public async Task<ApplicationComponentActionOperation> ReadComponentActionAsync(Guid projectId, string directory, Guid operationId, CancellationToken token) =>
        runtime.ReadComponentActionOperation(await ResolveComponentAction(projectId, directory, operationId, token));

    public async Task<ApplicationComponentActionOperation> CancelComponentActionAsync(Guid projectId, CancelWorktreeComponentAction input, CancellationToken token) =>
        await runtime.CancelComponentActionAsync(await ResolveComponentAction(projectId, input.Directory, input.OperationId, token), token);
}
