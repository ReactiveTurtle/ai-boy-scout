using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record QueuedRemoval(Guid ProjectId, string Repository, string Common, Remove Request, string Identity,
    DateTimeOffset CreatedAt, string State = "Waiting", string? Message = null, string? ArchivePath = null, ArchivedRemovalProgress? Archive = null,
    RemovalRecoveryProgress? Recovery = null, Guid? RecoveryOf = null, string? RecoverySnapshot = null, IReadOnlyList<Guid>? RecoveryChecks = null, IReadOnlyList<ProcessStopIntent>? ProcessStops = null);
public sealed record ArchiveFileView(Guid Id, string? Path, DateTimeOffset CreatedAt, DateTimeOffset KeepUntil, bool Complete, IReadOnlyList<string> Warnings, ArchiveCleanupView Retention,
    IReadOnlyList<ArchiveCommand>? Commands = null, DateTimeOffset? RestoredAt = null, long? Bytes = null, ArchiveAvailability? Availability = null);
public sealed record ArchiveRemovalView(IReadOnlyList<ArchiveFileView> Archives, Guid? DecisionId, long? InboxId, string? DecisionKind, string? DeliveryError, Guid? MutationId, bool DeletionStarted,
    bool CanRetry = false, bool LocalRetry = false, string? InboxCleanupError = null, IReadOnlyList<RemovalDecisionHistory>? PreviousDecisions = null, bool LocalDecision = false);
public sealed record RemovalRecoveryView(Guid DecisionId, string State, string Message, bool CanContinue, bool CleanupMissing, long? InboxId, string? DeliveryError, Guid? ContinuedBy, bool CancellationPending,
    bool CanDeleteBranch = false, bool DeleteBranch = false, bool CanDeletePermanently = false, int DiscardArchiveCount = 0, bool CanArchiveOnly = false, int ChoiceVersion = 0,
    bool LocalDecision = false, IReadOnlyList<RemovalDecisionHistory>? PreviousDecisions = null);
public sealed record RemovalQueueItem(Guid RequestId, string Directory, string? Branch, DateTimeOffset CreatedAt, string State, string? Message, int? Position, bool IncludeIgnored, bool CleanupMissing, string? ArchivePath, ArchiveRemovalView? Archive, RemovalRecoveryView? Recovery, Guid? RecoveryOf, IReadOnlyList<ProcessStopView>? ProcessStops = null, bool Permanent = false, bool ArchiveWorktree = false, string? Head = null, bool DeleteBranch = false, bool ArchiveOnly = false);

public sealed class RemovalQueueStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    private readonly string root;
    internal string DataDirectory => root;
    private string FileName => Path.Combine(root, "queue.json");
    public RemovalQueueStore(IConfiguration configuration)
    {
        var database = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        var data = string.IsNullOrWhiteSpace(database) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2") : Path.GetDirectoryName(Path.GetFullPath(database))!;
        var configured = Path.GetFullPath(configuration["WorktreeRemovalQueue:DataDirectory"] ?? Path.Combine(data, "plugins", "git-worktrees", "removal-queue"));
        // Resolve a trusted server-selected data root, as ReviewStore does. Reject
        // reparse points introduced beneath it when reading/writing state.
        var current = Path.GetPathRoot(configured)!;
        foreach (var part in Path.GetRelativePath(current, configured).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part == ".") continue;
            current = Path.Combine(current, part);
            if (File.Exists(current)) throw new IOException("Каталог очереди указывает на файл.");
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                current = new DirectoryInfo(current).ResolveLinkTarget(true)?.FullName ?? throw new IOException("Не удалось разрешить каталог очереди.");
        }
        root = current; PluginGit.DemandPlain(root); Directory.CreateDirectory(root);
    }
    public List<QueuedRemoval> Read() => WithSnapshotLock(() =>
    {
        if (!File.Exists(FileName)) return [];
        try
        {
            using var stream = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 8 * 1024 * 1024) throw new IOException("Очередь больше 8 МиБ; неполные данные не используются.");
            return JsonSerializer.Deserialize<List<QueuedRemoval>>(stream, Json) ?? throw new IOException("Пустая запись очереди.");
        }
        catch (JsonException error) { throw new IOException("Очередь повреждена; автоматическое удаление остановлено.", error); }
    });
    // Windows can reject overwrite while even a shared-delete reader is open.
    // All snapshot readers and the atomic publish use one cross-process mutex.
    // Ownership is synchronous/thread-affine: never hold it across await or Git.
    private T WithSnapshotLock<T>(Func<T> action)
    {
        var address = OperatingSystem.IsWindows() ? FileName.ToUpperInvariant() : FileName;
        var name = (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.GitWorktrees.Queue." + PluginGit.Digest(address);
        using var mutex = new Mutex(false, name); var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { acquired = true; } // OS released a crashed owner; still validate the complete snapshot.
            if (!acquired) throw new IOException("Истекло ожидание доступа к очереди; запись не подтверждена.");
            PluginGit.DemandPlain(FileName);
            return action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    public IReadOnlyList<RemovalQueueItem> View(Guid projectId, List<QueuedRemoval>? snapshot = null, IReadOnlyDictionary<Guid, ArchiveAvailability>? availability = null)
    {
        var position = 0;
        var jobs = snapshot ?? Read();
        var settled = ArchiveCommands.SettledIds(jobs); var held = WorktreeBackups.HeldArchives(jobs); var retained = WorktreeBackups.HeldArchives(jobs, includeFailed: true);
        return jobs.Select(job => (job, position: job.State == "Waiting" ? (int?)++position : null)).Where(item => item.job.ProjectId == projectId)
            .Select(item => new RemovalQueueItem(item.job.Request.RequestId, item.job.Request.Directory, item.job.Request.ExpectedBranch,
                item.job.CreatedAt, item.job.State, item.job.Message, item.position, item.job.Request.IncludeIgnored, item.job.Request.CleanupMissing, item.job.ArchivePath,
                  item.job.Archive is not { } archive ? null : new ArchiveRemovalView(archive.Archives.Select(file => new ArchiveFileView(file.Id, file.Path, file.CreatedAt, file.KeepUntil, file.Complete, file.Warnings, ArchiveRetention.View(item.job, file, settled.Contains(item.job.Request.RequestId), held.Contains((item.job.Request.RequestId, file.Id)), retained.Contains((item.job.Request.RequestId, file.Id))), file.Commands, file.RestoredAt, file.FileStamp?.Length, availability?.GetValueOrDefault(file.Id))).ToArray(), archive.DecisionId, archive.InboxId, archive.DecisionKind, archive.DeliveryError, archive.MutationId, archive.DeletionStarted, ArchivedRemoval.CanRetryPermanent(item.job), archive.LocalRetry, archive.InboxCleanupError, archive.PreviousDecisions, archive.LocalDecision),
                item.job.Recovery is not { } recovery ? null : new RemovalRecoveryView(recovery.DecisionId, recovery.State, recovery.Message, recovery.Next is not null, recovery.Next?.CleanupMissing == true, recovery.InboxId, recovery.DeliveryError, recovery.ContinuedBy, recovery.CancellationPending,
                    RemovalRecovery.CanDeleteBranch(item.job), recovery.DeleteBranchOnContinuation ?? false, RemovalRecovery.CanDeletePermanently(item.job), recovery.DiscardArchives?.Count ?? 0, RemovalRecovery.CanArchiveOnly(item.job), recovery.ChoiceVersion, recovery.LocalDecision,
                    recovery.PreviousDecisions?.Select(previous => new RemovalDecisionHistory(previous.DecisionId, previous.InboxId, "recovery", previous.Message)).ToArray()), item.job.RecoveryOf, item.job.ProcessStops?.Select(ProcessStops.View).ToArray(), item.job.Request.Permanent, item.job.Request.ArchiveWorktree, item.job.Request.ExpectedHead, ArchivedRemoval.DeleteBranchRequested(item.job), item.job.Request.ArchiveOnly)).ToArray();
    }
    public async Task<T> Change<T>(Func<List<QueuedRemoval>, T> change, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(10));
        FileStream? lease = null;
        while (lease is null)
        {
            deadline.Token.ThrowIfCancellationRequested();
            try { lease = Lease("state.lock"); }
            catch (IOException) { await Task.Delay(30, deadline.Token); }
        }
        using (lease)
        {
            var jobs = Read(); var result = change(jobs);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(jobs, Json);
            if (bytes.Length > 8 * 1024 * 1024) throw new InvalidOperationException("Достигнут размер очереди; прежние данные сохранены.");
            var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                PluginGit.DemandPlain(FileName);
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { await stream.WriteAsync(bytes, token); stream.Flush(true); }
                WithSnapshotLock(() => { File.Move(temporary, FileName, true); return true; });
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return result;
        }
    }
    public FileStream Lease(string name)
    {
        var file = Path.Combine(root, name); PluginGit.DemandPlain(file);
        return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public Task SetState(Guid id, string expected, string state, string? message, CancellationToken token, string? archivePath = null) => Change(jobs =>
    {
        var index = jobs.FindIndex(job => job.Request.RequestId == id);
        if (index < 0 || jobs[index].State != expected) throw new InvalidOperationException("Состояние удаления изменилось. Обновите очередь.");
        jobs[index] = jobs[index] with { State = state, Message = message, ArchivePath = archivePath ?? jobs[index].ArchivePath }; return true;
    }, token);
}
