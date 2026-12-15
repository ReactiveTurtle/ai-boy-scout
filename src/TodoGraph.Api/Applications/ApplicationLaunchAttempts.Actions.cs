using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

public sealed partial class ApplicationLaunchAttempts
{
    // A separate operation slot, never an extra service or a replacement of its process generation.
    private static string ComponentKey(ApplicationLaunchIntent intent) => intent.Action is null ? intent.Services[0].ComponentName ?? string.Empty
        : "@" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(intent.Services[0].ComponentName!.ToLowerInvariant())))[..63];

    private bool Conflicts(TodoGraph.Infrastructure.Persistence.Entities.ApplicationLaunchAttemptRecord row, ApplicationLaunchIntent incoming)
    {
        var existing = Decode(row.IntentJson);
        if (row.ComponentKey.Length == 0 || incoming.Services[0].ComponentName is null) return true;
        if (!string.Equals(existing.Services[0].ComponentName, incoming.Services[0].ComponentName, StringComparison.OrdinalIgnoreCase)) return false;
        // A build-only operation may coexist ONLY with this runtime's stable managed target.
        return incoming.Action is null || existing.Action is not null || row.State != "Managed" || row.RuntimeId != runtimeId;
    }

    public Task<ApplicationLaunchAttempt> ReserveActionAsync(string pluginId, long bindingRevision, ApplicationLaunchIntent intent,
        Guid operationId, CancellationToken token)
    {
        if (intent.Action is null) throw new ArgumentException("Передайте отдельное действие.");
        return ReserveComponentAsync(pluginId, bindingRevision, intent, operationId, token);
    }

    public async Task<ApplicationLaunchAttempt[]> ReadActionsAsync(Guid projectId, Guid ownerId, string directory, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var active = await AtWorktreeRows(db, projectId, directory, token);
        if (active.Any(row => row.TaskId != ownerId)) throw new InvalidOperationException("У worktree есть попытка другого владельца.");
        // SQLite cannot order a DateTimeOffset expression. Sort only this owner's action history in memory.
        var history = await db.ApplicationLaunchAttempts.AsNoTracking().Where(row => row.ProjectId == projectId && row.TaskId == ownerId &&
            row.ComponentKey.StartsWith("@") && (row.State == "Completed" || row.State == "Cancelled")).ToArrayAsync(token);
        return active.Concat(history.Where(row => WorktreeApplicationAddress.Same(row.WorktreePath, directory)).OrderByDescending(row => row.CreatedAt).Take(128)).Select(View)
            .Where(attempt => attempt.Intent.Action is not null).OrderByDescending(attempt => attempt.CreatedAt)
            .GroupBy(attempt => (attempt.Intent.Action!.Component, attempt.Intent.Action.Id)).Select(group => group.First()).ToArray();
    }

    internal Task<ApplicationLaunchAttempt> CompleteActionAsync(ApplicationLaunchAttemptKey key, ApplicationComponentActionResult result,
        CancellationToken token) => Change(key, ["Reserved", "Closing"], (_, row, intent) =>
        {
            if (intent.Action is null) throw new InvalidOperationException("Попытка не является отдельным действием.");
            row.State = row.ReceivedHandles == 0 ? "Cancelled" : "Completed";
            row.Error = result.Audit();
            return Task.CompletedTask;
        }, token);
}
