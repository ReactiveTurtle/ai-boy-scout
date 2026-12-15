using ModuleContracts.Plugins;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record ArchiveAvailability(string State, string Message, DateTimeOffset? ObservedAt,
    bool CanRestore, bool CanDelete, string? RestoreDisabledReason, string? DeleteDisabledReason, string? DeleteCurrentVersion = null,
    bool CanRestoreBranch = false, string? RestoreBranchDisabledReason = null);
// DeleteCurrentVersion identifies an observed incarnation, not permission. It may
// be supplied while an operation is blocked so a later confirmed archive swap
// can bind the original selection; every admission still checks CanDelete/state.

// Metadata only, no ZIP hashing/walk or durable-state changes. One owner-wide
// reader and at most16 waiters across concurrent queue reads and admissions.
public sealed class ArchiveAvailabilityReader(RemovalQueueStore store, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim lane = new(1, 1);
    private int admitted;
    internal static string Version(long length, long created, long modified) => FormattableString.Invariant($"v1:{length:x}:{created:x}:{modified:x}");
    internal static string Version(ArchiveFileStamp stamp) => Version(stamp.Length, stamp.Created, stamp.Modified);
    public async Task<IReadOnlyDictionary<Guid, ArchiveAvailability>> Read(IReadOnlyList<QueuedRemoval> jobs, CancellationToken token)
    {
        if (Interlocked.Increment(ref admitted) > 17)
        {
            Interlocked.Decrement(ref admitted);
            throw new InvalidOperationException("Проверка ZIP занята. Последние данные сохранены; перечитайте состояние позже.");
        }
        var acquired = false;
        try
        {
            await lane.WaitAsync(token); acquired = true;
            // The request owns and awaits this bounded native metadata work.
            return await Task.Run<IReadOnlyDictionary<Guid, ArchiveAvailability>>(() =>
            {
                var result = new Dictionary<Guid, ArchiveAvailability>();
                var all = store.Read();
                var settled = ArchiveCommands.SettledIds(all); var held = WorktreeBackups.HeldArchives(all);
                foreach (var job in jobs)
                foreach (var file in job.Archive?.Archives ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    result[file.Id] = Inspect(job, file, settled.Contains(job.Request.RequestId), held.Contains((job.Request.RequestId, file.Id)));
                }
                token.ThrowIfCancellationRequested();
                return result;
            }, token);
        }
        finally { if (acquired) lane.Release(); Interlocked.Decrement(ref admitted); }
    }
    private ArchiveAvailability Inspect(QueuedRemoval job, WorktreeArchive file, bool settled, bool replacementPending)
    {
        var at = clock.GetUtcNow();
        string version;
        ArchiveAvailability Blocked(string state, string reason, bool observed = true) => new(state, reason, observed ? at : null, false, false, reason, reason, RestoreBranchDisabledReason: reason);
        if (file.Path is null) return Blocked("NotCreated", "Архив не создан: файл ZIP не сохранён. Удалять или восстанавливать нечего.");
        try
        {
            var expected = Path.Combine(store.DataDirectory, "archives", job.ProjectId.ToString("N"), file.Id.ToString("N") + ".zip");
            if (file.Id == Guid.Empty || !TodoGraph.PluginSupport.PluginGit.Same(expected, file.Path))
                return Blocked("Unavailable", "Адрес ZIP не подтверждён как архив этого плагина. Проверьте исходную запись.", false);
            UnavailableWorktree.Plain(expected);
            var attributes = File.GetAttributes(expected);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return Blocked("Unavailable", "По адресу архива находится папка или ссылка, а не обычный ZIP. Действия не выполняются.", false);
            var info = new FileInfo(expected);
            version = Version(info.Length, info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks);
        }
        catch (FileNotFoundException) { return Blocked("Missing", "Файл архива отсутствует. Удалять или восстанавливать нечего."); }
        catch (DirectoryNotFoundException) { return Blocked("Missing", "Файл архива отсутствует. Удалять или восстанавливать нечего."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return Blocked("Unavailable", "Не удалось проверить наличие ZIP. Проверьте доступ к хранилищу и перечитайте состояние.", false); }
        var restore = ArchiveCommands.MetadataBlock(job, file, "restore", settled);
        var delete = ArchiveCommands.MetadataBlock(job, file, "delete", settled);
        if (replacementPending) restore = delete = "Этот ZIP сохраняется до подтверждённого создания нового архива. Дождитесь результата или отмените архивирование.";
        var restoreBranch = ArchiveCommands.MetadataBlock(job, file, "restore-branch");
        return new(file.FileStamp is null ? "Unverified" : "Present", file.FileStamp is null
                ? "Файл ZIP найден, но его исходная контрольная сумма не сохранена."
                : "Файл ZIP найден. Проверка содержимого выполняется отдельно перед действием.", at,
            restore is null, delete is null, restore, delete, file.FileStamp is null ? version : null, restoreBranch is null, restoreBranch);
    }
    public void Dispose() => lane.Dispose();
}
