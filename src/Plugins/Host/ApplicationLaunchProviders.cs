using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal sealed class ApplicationLaunchProviders(PluginCatalog catalog, IServiceScopeFactory scopes,
    LaunchProviderRegistration[] registrations) : IApplicationLaunchProviders
{
    public async Task<IReadOnlyList<ApplicationLaunchProviderInfo>> ReadAsync(Guid projectId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        var state = await catalog.ProjectCatalog(projectId, scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>(), token);
        var result = new List<ApplicationLaunchProviderInfo>();
        foreach (var group in registrations.Where(item => catalog.Allows(item.Manifest.Id, projectId)).GroupBy(item => item.Manifest.Id))
        {
            var entry = group.First();
            var error = Unavailable(entry, group.Count(), state);
            var components = false;
            IReadOnlyList<ApplicationComponentAction> actions = [];
            if (error is null)
            {
                try
                {
                    var provider = Resolve(scope.ServiceProvider, entry);
                    components = provider.SupportsIndependentComponents;
                    actions = ApplicationComponentActionContracts.Snapshot(provider.ComponentActions);
                    if (actions.Count > 0 && !components) throw new InvalidOperationException("Действия требуют opt-in независимых компонентов.");
                }
                catch (Exception exception) when (exception is not OperationCanceledException) { error = "Не удалось подтвердить провайдера: " + exception.Message; }
            }
            var manifest = catalog.CurrentManifest(entry.Manifest.Id);
            result.Add(new(entry.Manifest.Id, manifest.Name, manifest.Version, error is null, error)
                { SupportsIndependentComponents = error is null && components, ComponentActions = error is null ? actions : [],
                    LaunchPresentation = error is null ? ApplicationLaunchPresentationContracts.Snapshot(manifest) : [] });
        }
        token.ThrowIfCancellationRequested();
        return result.AsReadOnly();
    }

    public Task<IManagedApplicationProcess> StartAsync(string pluginId, ApplicationServiceLaunchRequest request, CancellationToken token) =>
        DispatchAsync(pluginId, request, null, token);

    public Task<IManagedApplicationProcess> StartActionAsync(string pluginId, ApplicationComponentActionRequest request, CancellationToken token)
    {
        var captured = ApplicationComponentActionContracts.Capture(request);
        return DispatchAsync(pluginId, captured.Service, captured, token);
    }

    private async Task<IManagedApplicationProcess> DispatchAsync(string pluginId, ApplicationServiceLaunchRequest request,
        ApplicationComponentActionRequest? action, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(pluginId) || !catalog.Allows(pluginId, request.ProjectId))
            throw Refused(pluginId, "Пакет не установлен для этого проекта.");
        var entries = registrations.Where(item => item.Manifest.Id == pluginId).ToArray();
        if (entries.Length != 1) throw Refused(pluginId, entries.Length == 0
            ? "Загруженный launch-провайдер отсутствует." : "Зарегистрировано несколько launch-провайдеров одного пакета.");
        var entry = entries[0];
        var scope = scopes.CreateAsyncScope();
        IManagedApplicationProcess? process = null;
        try
        {
            var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
            var state = await catalog.ProjectCatalog(request.ProjectId, settings, token);
            if (Unavailable(entry, entries.Length, state) is { } error) throw Refused(pluginId, error);
            var provider = Resolve(scope.ServiceProvider, entry);
            // Activation/identity code may change settings. Re-read at the callback admission boundary.
            state = await catalog.ProjectCatalog(request.ProjectId, settings, token);
            if (Unavailable(entry, entries.Length, state) is { } changed) throw Refused(pluginId, changed);
            if (request.ComponentName is { } component && (!provider.SupportsIndependentComponents ||
                component != request.ServiceName || request.SelectedComponents is not { Count: 1 } || request.SelectedComponents[0] != component))
                throw Refused(pluginId, "Провайдер не поддерживает адресный запуск этого компонента. Единый запуск не является обходом.");
            token.ThrowIfCancellationRequested();
            if (action is not null) ApplicationComponentActionContracts.Demand(provider, action);
            process = (action is null ? await provider.StartAsync(request, token) : await provider.StartActionAsync(action, token))
                ?? throw Refused(pluginId, "Провайдер не вернул управляемый процесс.");
            token.ThrowIfCancellationRequested();
            return new ScopedLaunchProcess(process, scope);
        }
        catch
        {
            try { process?.Dispose(); }
            finally { await scope.DisposeAsync(); }
            throw;
        }
    }

    private string? Unavailable(LaunchProviderRegistration entry, int count, ProjectPluginCatalog state) =>
        count != 1 ? "Зарегистрировано несколько launch-провайдеров одного пакета." : entry.Error ??
        (state.Plugins.SingleOrDefault(item => item.Id == entry.Manifest.Id) is not { Enabled: true }
            ? state.Plugins.SingleOrDefault(item => item.Id == entry.Manifest.Id)?.Reason ?? "Пакет недоступен для проекта."
            : !catalog.HasLaunchEngineCapability(catalog.CurrentManifest(entry.Manifest.Id), state)
                ? "Нет доступного собственного движка запуска или объявленной зависимости на пакет с engine capability." : null);

    public async Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(string pluginId, ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        if (!catalog.Allows(pluginId, request.ProjectId)) throw Refused(pluginId, "Пакет не принадлежит проекту.");
        var entries = registrations.Where(item => item.Manifest.Id == pluginId).ToArray();
        if (entries.Length != 1) throw Refused(pluginId, "Не подтверждён единственный провайдер.");
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
        var provider = Resolve(scope.ServiceProvider, entries[0]);
        var state = await catalog.ProjectCatalog(request.ProjectId, settings, token);
        if (Unavailable(entries[0], 1, state) is { } reason) throw Refused(pluginId, reason);
        return await provider.CheckRecoveryAsync(request, token);
    }

    private static IApplicationLaunchProvider Resolve(IServiceProvider services, LaunchProviderRegistration entry)
    {
        var provider = services.GetRequiredKeyedService<IApplicationLaunchProvider>(entry.Key);
        if (!string.Equals(provider.PluginId, entry.Manifest.Id, StringComparison.Ordinal))
            throw Refused(entry.Manifest.Id, "PluginId провайдера не совпадает с пакетом, зарегистрировавшим capability.");
        return provider;
    }

    private static InvalidOperationException Refused(string? id, string reason) =>
        new($"Плагин запуска «{id}» недоступен: {reason} Прежний запуск не является обходом.");
}
