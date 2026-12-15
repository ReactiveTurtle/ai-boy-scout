using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfProjectRepository(TodoGraphDbContext context) : IProjectRepository
{
    public async Task<IProcessWorkContext?> GetWorkContextAsync(Guid projectId, Guid ownerId, CancellationToken token) =>
        (IProcessWorkContext?)await context.RepositoryWorkspaces.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Id == ownerId, token)
        ?? (await GetByIdAsync(projectId, token))?.Tasks.SingleOrDefault(task => task.Id == ownerId);

    public async Task<IReadOnlyList<Guid>> ListWorkContextIdsAsync(Guid projectId, CancellationToken token) =>
        (await context.RepositoryWorkspaces.AsNoTracking().Where(x => x.ProjectId == projectId && !x.IsArchived).Select(x => x.Id).ToArrayAsync(token))
        .Concat((await ListTasksAsync(projectId, token))?.Where(x => !x.IsArchived).Select(x => x.Id) ?? []).ToArray();
    public async Task AddAsync(Project project, CancellationToken cancellationToken)
    {
        context.Projects.Add(project);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken) =>
        await context.Projects.AsNoTracking().OrderBy(project => project.Name).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken cancellationToken) =>
        (await context.Database.SqlQueryRaw<string>("""
            SELECT FullPath AS Value FROM projects
            UNION
            SELECT WorktreePath AS Value FROM project_tasks WHERE WorktreePath IS NOT NULL
            UNION
            SELECT WorktreePath AS Value FROM repository_workspaces
            UNION
            SELECT Content AS Value FROM process_artifacts WHERE Kind = 'WorkingDirectory'
            """)
            .ToArrayAsync(cancellationToken))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Projects
            .Include(project => project.Tasks)
            .ThenInclude(task => task.Images)
            .SingleOrDefaultAsync(project => project.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await context.Projects.AsNoTracking()
            .Include(item => item.Tasks)
            .ThenInclude(task => task.Images)
            .SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken);
        return project?.Tasks.ToArray();
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        var created = context.ChangeTracker.Entries<Project>().SelectMany(project => project.Entity.Tasks
            .Where(task => context.Entry(task).State == EntityState.Added).Select(task => (ProjectId: project.Entity.Id, TaskId: task.Id))).ToArray();
        await using var transaction = created.Length > 0 && context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
        await context.SaveChangesAsync(cancellationToken);
        await TodoGraph.Infrastructure.RuleReviews.RuleReviewRuntime.EnrollNewTasksAsync(context, created, cancellationToken);
        if (created.Length > 0) await context.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }
}
