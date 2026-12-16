using TodoGraph.Application.Projects;
using ModuleContracts.Applications;

namespace TodoGraph.Api.Applications;

public sealed class ApplicationRestartAdmission(IServiceScopeFactory scopes, TaskApplicationRuntime runtime) : IPluginRestartApplicationAdmission
{
    public async Task<IDisposable> EnterAsync(Guid operationId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var projects = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().ListAsync(token);
        token.ThrowIfCancellationRequested();
        return runtime.BeginRestartMaintenance(operationId, projects.Select(project => project.Id).ToArray());
    }
}
