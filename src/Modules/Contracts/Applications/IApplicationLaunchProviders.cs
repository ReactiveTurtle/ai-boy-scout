namespace ModuleContracts.Applications;

/// <summary>Host-owned discovery and guarded dispatch of loaded provider registrations, not launch admission or an instance registry.</summary>
public interface IApplicationLaunchProviders
{
    /// <summary>Actual running managed registrations OR declared command-only owners allowed in this project; reading does not start an application.
    /// A missing/offline selected ID is not an instruction to clear a binding or fall back to legacy.</summary>
    Task<IReadOnlyList<ApplicationLaunchProviderInfo>> ReadAsync(Guid projectId, CancellationToken token);

    /// <summary>Checks registration identity, ownership and effective dependencies immediately before one provider callback.
    /// Command-only owners are not dispatched here: use their declared caller-bound command API, never a fake engine/handle.
    /// The caller still owns saved binding/profile/preset fences, admission and idempotency. Do not automatically retry an uncertain call.
    /// Dispose the returned handle to clean up its process and provider scope, even after the package becomes unavailable.</summary>
    Task<IManagedApplicationProcess> StartAsync(string pluginId, ApplicationServiceLaunchRequest request, CancellationToken token);
    /// <summary>Guarded finite action dispatch. A fresh declaration/contract, caller-owned durable receipt and explicit
    /// user action are required. The returned action handle never authorizes restarting the target or its siblings.</summary>
    Task<IManagedApplicationProcess> StartActionAsync(string pluginId, ApplicationComponentActionRequest request, CancellationToken token) =>
        Task.FromException<IManagedApplicationProcess>(new NotSupportedException("Host не поддерживает отдельные действия компонентов. Обновите host штатно; fallback запрещён."));
    /// <summary>Guarded read-only project evidence for an abandoned attempt. This does not authorize closing journal admission.</summary>
    Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(string pluginId, ApplicationServiceLaunchRequest request, CancellationToken token) =>
        Task.FromResult(new ApplicationLaunchRecoveryCheck(false, "unsupported", "Host не поддерживает проверку восстановления. Обновите приложение штатно."));
}
