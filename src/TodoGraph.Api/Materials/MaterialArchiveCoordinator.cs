using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Materials;

public sealed class MaterialArchiveCoordinator(TaskMaterialsReader reader, TaskMaterialsOpenCode source, MaterialSnapshotStore store, TodoGraphDbContext db)
{
    public async Task<bool> EnsureArchivedAsync(Guid project, Guid task, Guid run, CancellationToken ct)
    {
        var data = await reader.ReadAsync(project, task, false, ct);
        if (data?.CurrentRunId != run || data.CurrentStatus != "Completed") return false;
        if (data.CompletedAt is null)
        {
            // Legacy completion has no reliable timestamp. Start a conservative durable grace period now,
            // rather than inventing an earlier completion from task UpdatedAt or old chat activity.
            var observed = DateTimeOffset.UtcNow;
            await db.ProcessRuns.Where(r => r.Id == run && r.Status == ProcessRunStatus.Completed && r.CompletedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(r => r.CompletedAt, observed)
                    .SetProperty(r => r.CompletionTimeSource, "legacy-completion-observed"), ct);
            return false;
        }
        var settings = await store.SettingsAsync(ct);
        if (DateTimeOffset.UtcNow < data.CompletedAt.Value.AddDays(settings.ArchiveAfterDays)) return false;
        var snapshots = await store.ListAsync(project, task, ct);
        foreach (var snapshot in snapshots.Where(s => s.Automatic && s.RunId == run && s.Profile == "forensic" && s.Status == "complete").Reverse())
            if (await store.VerifyAsync(snapshot, ct)) return true;
        await store.QueueAsync(data, "forensic", true, ct);
        return false;
    }

    public async Task<IReadOnlyList<MaterialSession>?> CleanupSessionsAsync(Guid project, Guid task, Guid run, CancellationToken ct)
    {
        var ready = (await store.ListAsync(project, task, ct)).LastOrDefault(s => s.Automatic && s.RunId == run && s.Status == "complete");
        if (ready is null || !await store.VerifyAsync(ready, ct)) return null;
        var data = await reader.ReadAsync(project, task, false, ct);
        if (data?.CurrentRunId != run || data.CurrentStatus != "Completed") return null;
        if (data.CompletedAt is null || DateTimeOffset.UtcNow < data.CompletedAt.Value.AddDays((await store.SettingsAsync(ct)).ArchiveAfterDays)) return null;
        var savedBytes = await store.ReadFileAsync(ready, "sessions.json", ct);
        var saved = System.Text.Json.JsonSerializer.Deserialize<MaterialCatalog>(savedBytes!, MaterialsJson.Options)!;
        var live = await source.CatalogAsync(data, ct);
        if (live.Gaps.Any(g => g.Status is not ("not-collected" or "missing"))) return null;
        var archived = saved.Sessions.ToDictionary(s => s.SessionId, StringComparer.Ordinal);
        // Missing live sessions are safe on restart after a partial cleanup, not evidence that capture succeeded.
        if (live.Sessions.Where(s => s.Status == "available").Any(s =>
            !archived.TryGetValue(s.SessionId, out var old) ||
            s.Metadata?["time"]?["updated"]?.ToJsonString() != old.Metadata?["time"]?["updated"]?.ToJsonString()))
        {
            await store.SaveAsync(ready with { Status = "outdated", Gaps = ready.Gaps.Append(
                new MaterialGap("cleanup", "changed", "Живые сессии изменились после сохранения; требуется новый снимок.")).ToArray() }, ct);
            return null;
        }
        var active = await source.GetAsync("/api/session/active", ct);
        if (saved.Sessions.Any(s => active["data"]?[s.SessionId] is not null)) return null;
        // Catalog is breadth-first; reverse order removes captured descendants before their parent.
        return saved.Sessions.Reverse().ToArray();
    }
}
