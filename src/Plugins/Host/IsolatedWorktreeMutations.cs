using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal sealed class IsolatedWorktreeMutations(IsolatedHostScope scope, string pluginId, Guid generationId) : IPluginWorktreeMutations
{
    public async Task ExecuteAsync(WorktreeMutationContext expected, Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        try { await scope.Resolve<IsolatedPluginRuntime>().ExecuteConsumerWorktreeMutationAsync(pluginId, generationId, expected, mutation, token); }
        finally { mutation = null!; }
    }
}
