namespace ModuleContracts.Applications;

/// <summary>Trusted process backend. Starting a process requires an explicit authorized caller, not just a saved profile.</summary>
public interface IApplicationLaunchEngine
{
    bool Supported { get; }
    Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token);
    /// <summary>Implementation capability only; project/package/worktree availability is checked again at execution.</summary>
    bool SupportsPackageScripts => false;
    /// <summary>Explicit installed-package route. ScriptPath is relative to the host-resolved loaded package,
    /// not a repository/source directory. Requires separate user admission, an owned or declared dependency engine capability and owned handle cleanup.
    /// Older engines fail closed; never fall back to StartAsync or a caller-created shell.</summary>
    Task<IManagedApplicationProcess> StartPackageScriptAsync(string pluginId, ApplicationProcessRequest request, CancellationToken token) =>
        Task.FromException<IManagedApplicationProcess>(new NotSupportedException("Установленный движок не поддерживает скрипты пакета. Требуется отдельно согласованное обновление движка запуска; fallback к shell или проектному скрипту запрещён."));
}
