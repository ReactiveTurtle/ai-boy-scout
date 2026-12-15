namespace TodoGraph.Api.Workshop;

// AppHost composition seam, deliberately absent from ModuleContracts/plugin DI.
public interface IWorkshopDeploymentAdmission
{
    Task<IDisposable> EnterAsync(long assignmentId, Guid requestId, CancellationToken token);
}

public sealed class WorkshopDeploymentAdmission(Func<long, Guid, CancellationToken, Task<IDisposable>> enter) : IWorkshopDeploymentAdmission
{
    public Task<IDisposable> EnterAsync(long assignmentId, Guid requestId, CancellationToken token) => enter(assignmentId, requestId, token);
}
