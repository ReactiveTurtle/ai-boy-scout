using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

public sealed partial class ApplicationLaunchAttempts
{
    public async Task<(ApplicationLaunchAttempt Attempt, ApplicationLaunchRecoveryState? Recovery)[]> ReadRecoveriesAsync(Guid? projectId, string? directory, CancellationToken token, int offset = 0)
    {
        await using var scope = scopes.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.AsNoTracking()
            .Where(row => projectId == null ? row.RecoveryPending : row.ProjectId == projectId && (row.State != "Completed" && row.State != "Cancelled" || row.RecoveryJson != null))
            .OrderBy(row => row.Id).Skip(projectId == null ? offset : 0).Take(projectId == null ? 32 : 257).ToArrayAsync(token);
        if (projectId is not null && rows.Length > 256) throw new IOException("Журнал содержит больше256 записей сверки. Неполный список не выдаётся за полный; нужен отдельный просмотр истории.");
        return rows.Where(row => directory is null || WorktreeApplicationAddress.Same(row.WorktreePath, directory))
            .Select(row => (View(row), DecodeRecovery(row.RecoveryJson))).ToArray();
    }

    internal async Task<(ApplicationLaunchAttempt Attempt, ApplicationLaunchRecoveryState? Recovery)> ReadRecoveryAsync(Guid projectId, Guid id, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == id, token) ?? throw new KeyNotFoundException();
        return (View(row), DecodeRecovery(row.RecoveryJson));
    }

    internal async Task<ApplicationLaunchAttempt> WriteRecoveryAsync(ApplicationLaunchAttemptKey key, Guid? decisionId,
        ApplicationLaunchRecoveryState recovery, bool complete, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var row = await db.ApplicationLaunchAttempts.SingleOrDefaultAsync(row => row.ProjectId == key.ProjectId && row.Id == key.Id && row.TaskId == key.TaskId, token) ?? throw Stale();
        var before = View(row); var previous = DecodeRecovery(row.RecoveryJson);
        if (before.OwnedByCurrentRuntime || row.Revision != key.Revision || row.Revision == long.MaxValue || previous?.DecisionId != decisionId ||
            complete && (row.State is "Completed" or "Cancelled" || recovery.State != "Completed" || previous?.State != "ApplyingDecision" || previous.Choice != "close")) throw Stale();
        row.RecoveryJson = JsonSerializer.Serialize(recovery, Json);
        row.RecoveryPending = recovery.ResolutionPending || recovery.State is "Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "Blocked";
        if (row.RecoveryJson.Length > 32768) throw new InvalidOperationException("Данные сверки превышают лимит.");
        if (complete) row.State = row.ReceivedHandles == 0 ? "Cancelled" : "Completed";
        row.Revision++; row.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(token); await transaction.CommitAsync(token); }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
        return View(row);
    }

    private static ApplicationLaunchRecoveryState? DecodeRecovery(string? json)
    {
        if (json is null) return null;
        try
        {
            var value = JsonSerializer.Deserialize<ApplicationLaunchRecoveryState>(json, Json);
            if (value is null || value.DecisionId == Guid.Empty || !Path.IsPathFullyQualified(value.Repository) || string.IsNullOrWhiteSpace(value.Message) ||
                value.State is not ("Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "Blocked" or "Changed" or "Deferred" or "Cancelled" or "Completed"))
                throw new JsonException();
            return value;
        }
        catch (JsonException error) { throw new IOException("Сохранённая сверка повреждена. Исходная попытка не освобождена.", error); }
    }
}
