namespace ModuleContracts.Applications;

/// <summary>Trusted project policy over the common launch engine, not a second instance registry.
/// Host consumers use IApplicationLaunchProviders for guarded dispatch and separately check saved binding/profile/preset admission.
/// Register one ordinary (unkeyed) provider per package; PluginId must equal the registering package's manifest ID.</summary>
public interface IApplicationLaunchProvider
{
    string PluginId { get; }
    /// <summary>Opt-in single-component scripts. Older providers remain whole-launch only.</summary>
    bool SupportsIndependentComponents => false;
    /// <summary>Declared finite component actions. Empty means unsupported; discovery never grants execution permission.</summary>
    IReadOnlyList<ApplicationComponentAction> ComponentActions => Array.Empty<ApplicationComponentAction>();
    Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token);
    /// <summary>Start only the declared action's owned process, not the component. The caller owns durable admission,
    /// monitors the actual exit result and disposes the handle on every path. Never fall back to component Start.</summary>
    Task<IManagedApplicationProcess> StartActionAsync(ApplicationComponentActionRequest request, CancellationToken token) =>
        Task.FromException<IManagedApplicationProcess>(new NotSupportedException("Провайдер не поддерживает отдельные действия компонентов. Требуется совместимое обновление, без fallback к Start."));
    /// <summary>Read exact abandoned-launch evidence without starting/stopping applications. Unsupported is explicit; never fall back to Start.</summary>
    Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(ApplicationServiceLaunchRequest request, CancellationToken token) =>
        Task.FromResult(new ApplicationLaunchRecoveryCheck(false, "unsupported", "Провайдер не поддерживает проверку потерянной попытки. Требуется отдельная доработка пакета."));
}
