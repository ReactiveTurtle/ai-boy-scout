using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

/// <summary>Controlled import for existing isolated owner-service regressions, NOT host-policy proof.
/// The real private-host/SQLite/selected-owner proof lives in LaunchProviderRuntimeSmoke.</summary>
internal sealed class OwnMutationImport : IPluginWorktreeMutations
{
    public async Task ExecuteAsync(WorktreeMutationContext expected, Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        var common = await PluginGit.Required(expected.Repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        using var lease = PluginGit.Lease(common); await mutation(token);
    }
}
