using ModuleContracts.Plugins;

internal sealed class ObservationProjects(Guid projectId, string repository) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == projectId
        ? Task.FromResult(repository) : throw new KeyNotFoundException("Own fixture project only.");
    public Task DemandIdleAsync(Guid id, string directory, CancellationToken token) => Task.CompletedTask;
}
