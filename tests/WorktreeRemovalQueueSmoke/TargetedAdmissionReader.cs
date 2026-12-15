using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal sealed class TargetedAdmissionReader(IGitWorktreeSummaryReader inner) : IGitWorktreeSummaryReader
{
    internal static int FullReads;
    internal static int TargetedReads;
    public Task<GitWorktreeListing> ReadAsync(string root, CancellationToken token)
    { Interlocked.Increment(ref FullReads); throw new InvalidOperationException("Admission must not read all sibling worktrees."); }
    public Task<GitWorktreeListEntry> ReadWorktreeAsync(string root, string directory, CancellationToken token)
    { Interlocked.Increment(ref TargetedReads); return inner.ReadWorktreeAsync(root, directory, token); }
    internal static void Add(IServiceCollection services)
    {
        var original = services.Last(item => item.ServiceType == typeof(IGitWorktreeSummaryReader));
        services.Remove(original);
        services.AddSingleton<IGitWorktreeSummaryReader>(provider => new TargetedAdmissionReader(
            (IGitWorktreeSummaryReader)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!)));
    }
}
