using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public interface IProcessRepository
{
    Task AddAsync(Process process, CancellationToken cancellationToken);
    Task<IReadOnlyList<Process>> ListAsync(CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid processId, CancellationToken cancellationToken);
    Task<Process?> GetByIdAsync(Guid processId, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task SaveDefinitionAsync(Process process, string origin, string summary, string? sessionId, CancellationToken cancellationToken);
    Task ValidateDefinitionIdsAsync(Guid processId, ProcessDefinition definition, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProcessVersionDto>> ListVersionsAsync(Guid processId, CancellationToken cancellationToken);
    Task<ProcessVersionDocumentDto?> GetVersionAsync(Guid processId, int revision, CancellationToken cancellationToken);
}
