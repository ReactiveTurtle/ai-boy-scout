namespace ModuleContracts.Plugins;

/// <summary>Caller-generation-bound host import for actual awaited mutation, never enqueue.
/// Host validates the expected context and chooses the mandatory owner. This is not consent,
/// a journal or permission to replay. No native guard/release or owner selection is exposed.
/// Use the supplied callback token for nested work; cancellation does not release protection
/// until callback/finally and async cleanup actually finish. Missing admission refuses execution.</summary>
public interface IPluginWorktreeMutations
{
    Task ExecuteAsync(WorktreeMutationContext expected, Func<CancellationToken, Task> mutation, CancellationToken token);
}
