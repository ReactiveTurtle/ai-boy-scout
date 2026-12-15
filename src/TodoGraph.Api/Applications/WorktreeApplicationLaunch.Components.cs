using System.Text.Json.Serialization;

namespace TodoGraph.Api.Applications;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartWorktreeComponent(string Directory, string Component, Guid OperationId, string ExpectedProfileVersion, long ExpectedBindingRevision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StopWorktreeComponent(string Directory, string Component, Guid ExpectedInstanceId);
public sealed record WorktreeComponentReceipt(Guid OperationId, string Component, string State, long Revision, string? Error, DateTimeOffset UpdatedAt);

public sealed partial class WorktreeApplicationLaunch
{
    public async Task<WorktreeApplicationView> StartComponentAsync(Guid projectId, StartWorktreeComponent input, CancellationToken token)
    {
        if (input.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Component)) throw new ArgumentException("Передайте компонент и UUID исходной команды.");
        var (project, path, branch, unavailable) = await Address(projectId, input.Directory, token);
        if (unavailable is not null) throw new InvalidOperationException(unavailable);
        WorktreeApplicationAddress.DemandPlain(path);
        var profile = runtime.GetProfile(project);
        if (!profile.IndependentComponents || profile.Version != input.ExpectedProfileVersion)
            throw new InvalidOperationException("Независимый профиль отсутствует или изменился. Перечитайте статус; прежний единый запуск не изменён.");
        var selection = await runtime.ReadLaunchSelectionAsync(projectId, token);
        if (selection.PluginId is null || selection.Revision != input.ExpectedBindingRevision ||
            selection.Providers.SingleOrDefault(provider => provider.PluginId == selection.PluginId) is not { Enabled: true, SupportsIndependentComponents: true })
            throw new InvalidOperationException("Провайдер/версия binding не подтверждают независимый запуск. Запросите штатную настройку или обновление, не запуск через shell.");
        var workspace = await WorkspaceForStart(project, path, branch, token,
            owner => ApplicationLaunchProviderRequests.CaptureComponent(project, owner, path, profile, input.Component, input.ExpectedProfileVersion));
        await runtime.StartComponentAsync(project, workspace, path, input.Component, input.OperationId, input.ExpectedProfileVersion, input.ExpectedBindingRevision, token);
        return await ReadAsync(projectId, path, token);
    }

    public async Task<WorktreeApplicationView> StopComponentAsync(Guid projectId, StopWorktreeComponent input, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var path = WorktreeApplicationAddress.Full(input.Directory);
        var owner = await Owner(project, path, token) ?? throw new InvalidOperationException("У worktree нет управляемого владельца. Чужие процессы не остановлены.");
        await runtime.StopComponentAsync(project, owner, path, input.Component, input.ExpectedInstanceId, token);
        return await ReadAsync(projectId, path, token);
    }

    public async Task<WorktreeComponentReceipt> ReadComponentOperationAsync(Guid projectId, string directory, Guid operationId, CancellationToken token)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Передайте UUID исходной команды.");
        if (await projects.GetByIdAsync(projectId, token) is null) throw new KeyNotFoundException();
        var path = WorktreeApplicationAddress.Full(directory);
        var attempt = await attempts.ReadByIdAsync(projectId, operationId, token) ?? throw new KeyNotFoundException();
        var request = attempt.Intent.Services[0];
        if (attempt.Intent.Action is not null || request.ComponentName is null || !WorktreeApplicationAddress.Same(request.WorktreePath, path)) throw new KeyNotFoundException();
        return new(attempt.Key.Id, request.ComponentName, attempt.State, attempt.Key.Revision, attempt.Error, attempt.UpdatedAt);
    }
}
