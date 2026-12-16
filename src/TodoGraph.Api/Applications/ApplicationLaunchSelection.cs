using System.Text.Json.Serialization;
using ModuleContracts.Applications;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationLaunchSelection(string? PluginId, long Revision,
    IReadOnlyList<ApplicationLaunchProviderInfo> Providers, string? ChangeDisabledReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveApplicationLaunchSelection(string PluginId, long ExpectedRevision, bool Confirmed);

public sealed partial class TaskApplicationRuntime
{
    public async Task<ApplicationLaunchSelection> ReadLaunchSelectionAsync(Guid projectId, CancellationToken token)
    {
        // Catalog reads never mutate a binding, install a package or call its launch callback.
        var catalog = providers is null ? [] : await providers.ReadAsync(projectId, token);
        lock (gate)
        {
            var binding = (launchBindings ?? throw new IOException("Хранилище привязок запуска недоступно.")).Read(projectId);
            string? reason = null;
            try { EnsureProjectStopped(projectId); }
            catch (ApplicationInstancesRunningException) { reason = "Есть работающий экземпляр или выполняющаяся попытка запуска. Сначала остановите приложение соответствующей задачи."; }
            catch (InvalidOperationException error) { reason = error.Message; }
            reason ??= ApplicationLaunchBindings.GuardChangeReason(binding);
            return new(binding.PluginId, binding.Revision, catalog, reason);
        }
    }

    public async Task<ApplicationLaunchSelection> SaveLaunchSelectionAsync(TodoGraph.Domain.Projects.Project project,
        SaveApplicationLaunchSelection request, CancellationToken token)
    {
        if (!request.Confirmed || !ApplicationLaunchBindings.ValidId(request.PluginId))
            throw new ArgumentException("Подтвердите выбор конкретного провайдера для проекта и всех его worktree.");
        var available = providers is null ? null : (await providers.ReadAsync(project.Id, token)).SingleOrDefault(item => item.PluginId == request.PluginId);
        if (available is not { Enabled: true })
            throw new InvalidOperationException(available?.Reason ?? "Доступный провайдер запуска не зарегистрирован для этого проекта. Проверьте подключение пакета; привязка не изменена.");
        token.ThrowIfCancellationRequested();
        // The common runtime serializes this write with both native and provider admission.
        ApplicationLaunchBinding saved;
        try { saved = BindLaunchProvider(project, request.PluginId, request.ExpectedRevision); }
        catch (System.Data.Common.DbException error) { throw new IOException("Сохранение привязки не подтверждено. Восстановите доступ к хранилищу и перечитайте привязку перед повтором.", error); }
        // Return the exact receipt, not a later second write/read whose failure could hide success.
        return new(saved.PluginId, saved.Revision, [available], null);
    }
}
