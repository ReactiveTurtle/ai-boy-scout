using Microsoft.EntityFrameworkCore;

namespace TodoGraph.Infrastructure.Persistence;

/// <summary>Repository-scoped owner lookup shared by workflow adapters; never manufactures a ProjectTask.</summary>
public static class WorkContextQueries
{
    public static async Task<Guid> ProjectIdAsync(TodoGraphDbContext db, Guid ownerId, CancellationToken token) =>
        await db.RepositoryWorkspaces.AsNoTracking().Where(x => x.Id == ownerId).Select(x => (Guid?)x.ProjectId).SingleOrDefaultAsync(token)
        ?? await db.Projects.AsNoTracking().Where(x => x.Tasks.Any(task => task.Id == ownerId)).Select(x => x.Id).SingleAsync(token);
    public static async Task<bool> OwnsAsync(TodoGraphDbContext db, Guid projectId, Guid ownerId, CancellationToken token, bool includeArchived = false) =>
        await db.RepositoryWorkspaces.AnyAsync(x => x.ProjectId == projectId && x.Id == ownerId && (includeArchived || !x.IsArchived), token) ||
        await db.Projects.AnyAsync(x => x.Id == projectId && x.Tasks.Any(task => task.Id == ownerId && (includeArchived || !task.IsArchived)), token);
}
