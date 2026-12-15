using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.Worktrees;

/// <summary>Preserves the same work-context policy enrollment for all explicit creation paths. Caller owns admission/transaction.</summary>
internal static class RepositoryWorkspaceEnrollment
{
    internal static async Task AddAsync(TodoGraphDbContext db, RepositoryWorkspace workspace, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Создание контекста worktree требует транзакции host.");
        db.RepositoryWorkspaces.Add(workspace);
        await db.SaveChangesAsync(token);
        await RuleReviewRuntime.EnrollNewTasksAsync(db, [(workspace.ProjectId, workspace.Id)], token);
        await db.SaveChangesAsync(token);
    }
}
