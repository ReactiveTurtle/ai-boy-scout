namespace ModuleContracts.Plugins;

/// <summary>Plans an explicitly requested NEW branch/worktree from supplied refs and project rules, or asks a clarification.
/// No tools or Git writes: the plugin host validates the JSON and creates through IGitWorkspaceCreator.</summary>
public interface IPluginWorktreePlanningAgent
{
    Task<string> PlanAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token);
}
