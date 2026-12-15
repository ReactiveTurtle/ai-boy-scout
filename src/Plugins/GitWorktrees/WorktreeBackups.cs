using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record BackupArchiveReference(Guid RemovalId, Guid ArchiveId, string? DeleteCurrentVersion = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateWorktreeArchive(Guid RequestId, string Directory, string? ExpectedHead, string? ExpectedBranch,
    IReadOnlyList<BackupArchiveReference>? ReplaceArchives = null);

public sealed class WorktreeBackupAdmission : IDisposable
{
    private readonly SemaphoreSlim lane = new(1, 1); private int admitted;
    internal async Task<IDisposable> Enter(CancellationToken token)
    {
        if (Interlocked.Increment(ref admitted) > 17) { Interlocked.Decrement(ref admitted); throw new InvalidOperationException("Очередь проверок архивирования заполнена. Повторите после завершения текущих проверок."); }
        try { await lane.WaitAsync(token); return new Lease(this); }
        catch { Interlocked.Decrement(ref admitted); throw; }
    }
    private sealed class Lease(WorktreeBackupAdmission owner) : IDisposable
    { private int disposed; public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; owner.lane.Release(); Interlocked.Decrement(ref owner.admitted); } }
    public void Dispose() => lane.Dispose();
}

// Fast admission only. ZIP/hash/Git bundle work stays in RemovalQueueWorker's one
// owner-wide lane. New ArchiveOnly intent never reinterprets a legacy removal.
public sealed class WorktreeBackups(RemovalQueueStore store, IPluginProjectContext projects, IServiceProvider services)
{
    internal static HashSet<(Guid RemovalId, Guid ArchiveId)> HeldArchives(IReadOnlyList<QueuedRemoval> jobs, bool includeFailed = false) => jobs
        .Where(job => job.Request.ArchiveOnly && (job.State is "Waiting" or "Running" or "Unknown" || includeFailed && job.State == "Failed"))
        .SelectMany(job => job.Request.ReplaceArchives ?? []).Select(file => (file.RemovalId, file.ArchiveId)).ToHashSet();
    internal static bool Protects(IReadOnlyList<QueuedRemoval> jobs, Guid sourceId, Guid archiveId, bool includeFailed = false) => jobs.Any(job =>
        job.Request.ArchiveOnly && (job.State is "Waiting" or "Running" or "Unknown" || includeFailed && job.State == "Failed") &&
        job.Request.ReplaceArchives?.Any(file => file.RemovalId == sourceId && file.ArchiveId == archiveId) == true);
    public async Task<QueuedRemoval> Enqueue(Guid projectId, CreateWorktreeArchive request, CancellationToken token)
    {
        using var admission = await services.GetRequiredService<WorktreeBackupAdmission>().Enter(token);
        if (request.RequestId == Guid.Empty || request.ReplaceArchives?.Count > 20 || request.ReplaceArchives?.Select(file => file.ArchiveId).Distinct().Count() != request.ReplaceArchives?.Count)
            throw new ArgumentException("Нужен уникальный RequestId и не более 20 выбранных ZIP без повторов.");
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", projectId) ||
            (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(projectId, token)).Contains("git-worktrees"))
            throw new InvalidOperationException("Плагин выключен или недоступен. Архивирование не начато.");
        var intent = new Remove(request.RequestId, PluginGit.Address(request.Directory), request.ExpectedHead, request.ExpectedBranch,
            ArchiveOnly: true, ReplaceArchives: request.ReplaceArchives is { Count: > 0 } ? request.ReplaceArchives.ToArray() : null);
        QueuedRemoval Replay(QueuedRemoval saved) => saved.ProjectId == projectId && saved.Request.ArchiveOnly &&
            PluginGit.Same(saved.Request.Directory, intent.Directory) && saved.Request.ExpectedHead == intent.ExpectedHead && saved.Request.ExpectedBranch == intent.ExpectedBranch &&
            (saved.Request.ReplaceArchives ?? []).SequenceEqual(intent.ReplaceArchives ?? []) ? saved : throw new InvalidOperationException("RequestId уже использован с другими аргументами.");
        if (store.Read().SingleOrDefault(job => job.Request.RequestId == request.RequestId) is { } known) return Replay(known);
        var root = PluginGit.Address(await projects.RepositoryAsync(projectId, token));
        var common = PluginGit.Address(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        using var repositoryLease = PluginGit.Lease(common);
        await projects.DemandIdleAsync(projectId, intent.Directory, token);
        var identity = await UnavailableWorktree.Guard(root, common, intent, store.DataDirectory, token);
        if (MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N")), intent.RequestId) is not null)
            throw new InvalidOperationException("RequestId относится к другой квитанции. Новый архив не создаётся.");
        var snapshot = store.Read();
        var sources = (intent.ReplaceArchives ?? []).Select(selected => snapshot.SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == selected.RemovalId) ?? throw new KeyNotFoundException()).Distinct().ToArray();
        var presence = await services.GetRequiredService<ArchiveAvailabilityReader>().Read(sources, token);
        return await store.Change(jobs =>
        {
            if (jobs.SingleOrDefault(job => job.Request.RequestId == request.RequestId) is { } previous) return Replay(previous);
            if (jobs.SelectMany(job => job.Archive?.Archives ?? []).SelectMany(file => file.Commands ?? []).Any(command => command.RequestId == request.RequestId))
                throw new InvalidOperationException("RequestId уже занят действием с архивом.");
            if (jobs.Any(job => PluginGit.Same(job.Request.Directory, intent.Directory) && (job.State is "Waiting" or "Running" or "Unknown" or "AwaitingDelivery" or "AwaitingDecision" or "Deferred" || ArchiveCommands.HasPending(job))))
                throw new InvalidOperationException("Для этого worktree есть незавершённое действие. Продолжите или отмените его в исходной строке; новый архив не создаётся.");
            foreach (var selected in intent.ReplaceArchives ?? [])
            {
                var source = jobs.SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == selected.RemovalId) ?? throw new KeyNotFoundException();
                var file = source.Archive?.Archives.SingleOrDefault(file => file.Id == selected.ArchiveId) ?? throw new KeyNotFoundException();
                if (!PluginGit.Same(source.Repository, root) || !PluginGit.Same(source.Common, common) || !PluginGit.Same(source.Request.Directory, intent.Directory) ||
                    source.Request.ExpectedBranch != intent.ExpectedBranch || !ArchiveCommands.Settled(source, jobs) || ArchiveCommands.HasPending(source, file.Id))
                    throw new InvalidOperationException("Выбранный ZIP не относится к этой копии или ещё занят. Он сохранён.");
                var view = presence.GetValueOrDefault(file.Id);
                if (view?.CanDelete != true || file.FileStamp is null && (selected.DeleteCurrentVersion is null || selected.DeleteCurrentVersion != view.DeleteCurrentVersion) || file.FileStamp is not null && selected.DeleteCurrentVersion is not null)
                    throw new InvalidOperationException("Выбранный ZIP изменился или недоступен. Перечитайте архив; старый файл сохранён.");
            }
            if (jobs.Count >= 1000) throw new InvalidOperationException("Достигнут лимит истории очереди. Сохраните историю перед новой операцией.");
            var created = new QueuedRemoval(projectId, root, common, intent, identity.Identity, DateTimeOffset.UtcNow, Archive: new([]));
            jobs.Add(created); return created;
        }, token);
    }
}
