using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Projects;

public interface IProjectRepository
{
    Task AddAsync(Project project, CancellationToken cancellationToken);
    Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken cancellationToken);
    Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid projectId, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    async Task<IProcessWorkContext?> GetWorkContextAsync(Guid projectId, Guid ownerId, CancellationToken token) =>
        (await GetByIdAsync(projectId, token))?.Tasks.SingleOrDefault(task => task.Id == ownerId);
    async Task<IReadOnlyList<Guid>> ListWorkContextIdsAsync(Guid projectId, CancellationToken token) =>
        (await ListTasksAsync(projectId, token))?.Where(task => !task.IsArchived).Select(task => task.Id).ToArray() ?? [];
}
