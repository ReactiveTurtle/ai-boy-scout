#if EXPORT_WORKTREE_GUARD
using ModuleContracts.Plugins;

/// <summary>Только metadata fixture. Admission pin не должен захватывать mutation guard при Start.</summary>
public sealed class CommandWorktreeGuard : IPluginWorktreeMutationGuard
{
    public string PluginId => "guard-binding-owner";
    public string Contract => IPluginWorktreeMutationGuard.ContractId;
    public Task<IAsyncDisposable> EnterAsync(WorktreeMutationContext context, CancellationToken token) =>
        throw new InvalidOperationException("Pin proof не вызывает native guard: lifetime проверен отдельно.");
}
#endif
