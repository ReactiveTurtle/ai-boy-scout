namespace ModuleContracts.Plugins;

/// <summary>Экспорт владельца ресурсов worktree, не разрешение на изменение или запуск.</summary>
/// <remarks>Не импортируется потребителями. Host удерживает возвращённый scope до завершения
/// своей операции и cleanup. Dispose снимает только защиту, никогда не отправляет Stop.</remarks>
public interface IPluginWorktreeMutationGuard
{
    const string ContractId = "worktree-mutation-guard-v1";
    string PluginId { get; }
    /// <summary>Точный versioned контракт worktree-mutation-guard-v1.</summary>
    string Contract { get; }
    /// <summary>Исключает новые операции владельца до освобождения scope самим host.
    /// Ошибка/pending/Unknown не являются простоем. Отмена Acquisition не отменяет приложения.</summary>
    Task<IAsyncDisposable> EnterAsync(WorktreeMutationContext context, CancellationToken token);
}
