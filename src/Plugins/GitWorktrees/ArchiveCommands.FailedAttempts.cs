using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class ArchiveCommands
{
    private sealed record FailedCleanupPlan(QueuedRemoval Source, WorktreeArchive File, WorktreeArchive? Replacement, string? SelectedVersion = null, QueuedRemoval? ReplacementOwner = null);
    private static FailedCleanupPlan? CleanupPlan(List<QueuedRemoval> jobs, Guid completedId, Guid sourceId, Guid archiveId)
    {
        var completed = jobs.SingleOrDefault(job => job.Request.RequestId == completedId);
        var source = jobs.SingleOrDefault(job => job.Request.RequestId == sourceId);
        if (completed is { State: "Completed", Request.ArchiveOnly: true } && source?.Archive is { } sourceProgress)
        {
            var selected = completed.Request.ReplaceArchives?.SingleOrDefault(value => value.RemovalId == sourceId && value.ArchiveId == archiveId);
            var old = sourceProgress.Archives.SingleOrDefault(value => value.Id == archiveId);
            var replacementZip = completed.Archive?.Archives.SingleOrDefault(value => value.Id == completed.Archive.VerifiedReplacementId);
            if (selected is not null && old is not null && source.ProjectId == completed.ProjectId &&
                PluginGit.Same(source.Repository, completed.Repository) && PluginGit.Same(source.Common, completed.Common) &&
                PluginGit.Same(source.Request.Directory, completed.Request.Directory) && source.Request.ExpectedBranch == completed.Request.ExpectedBranch &&
                Settled(source, jobs) && replacementZip is { Complete: true, FileStamp: not null } && replacementZip.Id != archiveId)
                return new(source, old, replacementZip, selected.DeleteCurrentVersion, completed);
            return null;
        }
        if (completed?.State != "Completed" || completed.Archive?.FailedAttemptsToDiscard?.Contains(archiveId) != true || source?.Archive is null ||
            source.ProjectId != completed.ProjectId || !PluginGit.Same(source.Repository, completed.Repository) || !PluginGit.Same(source.Common, completed.Common) ||
            !PluginGit.Same(source.Request.Directory, completed.Request.Directory) || source.Request.ExpectedHead != completed.Request.ExpectedHead ||
            source.Request.ExpectedBranch != completed.Request.ExpectedBranch) return null;
        var file = source.Archive.Archives.SingleOrDefault(file => file.Id == archiveId);
        if (file is null || file.RestoredAt is not null || file.BranchRestoredAt is not null) return null;
        if (completed.Request.Permanent)
        {
            if (completed.Request.CleanupFailedAttempts && completed.Request.Replaces == sourceId && completed.RecoveryOf == sourceId &&
                source.State == "Continued" && source.Recovery is { ChoiceVersion: 1, Choice: "permanent", State: "Continued" } recovery &&
                recovery.ContinuedBy == completedId && recovery.DiscardArchives?.Any(selected => selected.Id == archiveId) == true)
                return new(source, file, null, recovery.DiscardArchives.Single(selected => selected.Id == archiveId).CurrentVersion);
            return !file.Complete && completed.Request.CleanupFailedAttempts && completed.Request.Replaces == sourceId && source.State == "Canceled" &&
                source.Request.ArchiveWorktree && !source.Archive.DeletionStarted ? new(source, file, null) : null;
        }
        if (file.Complete) return null;
        var replacement = completed.Archive.Archives.SingleOrDefault(file => file.Id == completed.Archive.VerifiedReplacementId);
        return completed.Request.ArchiveWorktree && completedId == sourceId && replacement is { Complete: true, FileStamp: not null } && replacement.Id != file.Id
            ? new(source, file, replacement) : null;
    }
    private async Task QueueFailedAttemptCleanup(CancellationToken token)
    {
        var snapshot = store.Read();
        foreach (var completed in snapshot.Where(job => job.State == "Completed" && (job.Archive?.FailedAttemptsToDiscard?.Count > 0 || job.Request.ArchiveOnly && job.Request.ReplaceArchives?.Count > 0)))
        {
            if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", completed.ProjectId) ||
                (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(completed.ProjectId, token)).Contains("git-worktrees")) continue;
            var selections = completed.Request.ArchiveOnly ? completed.Request.ReplaceArchives! : (completed.Archive!.FailedAttemptsToDiscard ?? []).Select(id => new BackupArchiveReference(completed.Request.Permanent ? completed.Request.Replaces ?? Guid.Empty : completed.Request.RequestId, id)).ToArray();
            foreach (var selection in selections)
            {
                var sourceId = selection.RemovalId; var id = selection.ArchiveId;
                var plan = CleanupPlan(snapshot, completed.Request.RequestId, sourceId, id);
                if (plan is null || !CanQueue(plan.Source, plan.File, completed.Request.RequestId)) continue;
                await store.Change(rows =>
                {
                    var current = CleanupPlan(rows, completed.Request.RequestId, sourceId, id);
                    if (current is null || !CanQueue(current.Source, current.File, completed.Request.RequestId) ||
                        current.File.Commands?.Count >= 32 || rows.SelectMany(job => job.Archive?.Archives ?? []).Sum(file => file.Commands?.Count ?? 0) >= 1000) return false;
                    var command = new ArchiveCommand(Guid.NewGuid(), "delete", clock.GetUtcNow(), DeleteCurrentVersion: current.SelectedVersion, CleanupAfterRemovalId: completed.Request.RequestId,
                        ReplacementArchiveId: current.Replacement?.Id, ReplacementSha256: current.Replacement?.FileStamp?.Hash);
                    Replace(rows, current.Source, current.File with { Commands = [.. current.File.Commands ?? [], command] }); return true;
                }, token);
                return; // At most one durable admission per worker turn, never a new heavy lane.
            }
        }
        static bool CanQueue(QueuedRemoval source, WorktreeArchive file, Guid completed) =>
            file.Path is not null && (file.Cleanup is null || file.Cleanup is { CancellationPending: false, State: "Kept" or "Deferred" or "Protected" }) && !HasPending(source, file.Id) &&
            file.Commands?.Any(command => command.CleanupAfterRemovalId == completed) != true;
    }
    private async Task<FileStream?> HoldCleanupReplacement(QueuedRemoval job, WorktreeArchive file, ArchiveCommand command, CancellationToken token)
    {
        if (command.CleanupAfterRemovalId is not { } completed) return null;
        var plan = CleanupPlan(store.Read(), completed, job.Request.RequestId, file.Id);
        if (command.Action != "delete" || command.DeleteCurrentVersion != plan?.SelectedVersion || plan is null ||
            plan.Replacement?.Id != command.ReplacementArchiveId || plan.Replacement?.FileStamp?.Hash != command.ReplacementSha256)
            throw new InvalidOperationException("Не подтверждены успешная замена или связанное удаление worktree. Предыдущий ZIP сохранён.");
        if (plan.Replacement is not { } replacement) return null; // Explicit successful Permanent+Replaces, no replacement ZIP promised.
        if (HasPending(plan.ReplacementOwner ?? plan.Source, replacement.Id) || replacement.Cleanup?.State is "Deleted" or "Missing" or "Deleting")
            throw new IOException("Новый архив недоступен или для него выполняется действие. Предыдущий ZIP сохранён.");
        var path = OwnedPath(plan.ReplacementOwner ?? plan.Source, replacement); var stamp = replacement.FileStamp!;
        var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            var modified = File.GetLastWriteTimeUtc(path).Ticks;
            if (input.Length != stamp.Length || File.GetCreationTimeUtc(path).Ticks != stamp.Created ||
                Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != stamp.Hash || File.GetLastWriteTimeUtc(path).Ticks != modified)
                throw new IOException("Новый архив изменён или заменён. Предыдущий ZIP сохранён.");
            return input; // Hold the checked replacement through the old ZIP unlink (no write/delete sharing on Windows).
        }
        catch { input.Dispose(); throw; }
    }
}
