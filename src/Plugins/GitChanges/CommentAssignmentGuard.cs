using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.GitChangesPlugin;

/// <summary>Export metadata is read before private hosted services start. Resolve the
/// workflow only inside the existing guarded private call scope, never at metadata
/// discovery or through a retained root scope. Readiness/authority checks stay intact.</summary>
public sealed class CommentAssignmentGuard(IServiceProvider services) : IPluginAssignmentGuard
{
    public string PluginId => "git-changes";
    public string Contract => CommentWorkflow.AssignmentContract;
    public Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token) =>
        services.GetRequiredService<CommentWorkflow>().ValidateAsync(projectId, request, beforeSubmission, token);
}
