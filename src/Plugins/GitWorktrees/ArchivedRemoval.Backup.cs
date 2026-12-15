using System.Text.Json.Nodes;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class ArchivedRemoval
{
    private async Task<ArchiveRemovalResult> RunBackup(QueuedRemoval job, CancellationToken outerToken)
    {
        if (!job.Request.ArchiveOnly || job.Request.Permanent || job.Request.ArchiveWorktree || job.Request.ArchiveUnavailable || job.Request.CleanupMissing || job.Request.DeleteBranch || job.Request.Replaces is not null)
            return new("Failed", "Архивирование без удаления не совмещается с удалением файлов или ветки.");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(outerToken); deadline.CancelAfter(TimeSpan.FromMinutes(30)); var token = deadline.Token;
            await DemandCurrent(job, token); using var lease = PluginGit.Lease(job.Common);
            await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, token);
            var snapshot = await UnavailableWorktree.Capture(job.Repository, job.Common, job.Request, store.DataDirectory, token);
            if (snapshot.Identity != job.Identity || job.RecoverySnapshot is not null && snapshot.Token != job.RecoverySnapshot)
                return new("Failed", "Worktree изменился после выбора. Файлы и прежний ZIP сохранены; подтвердите архивирование актуальной копии заново.");
            var payload = new JsonObject { ["request"] = WorktreeJson.Node(job.Request), ["snapshot"] = snapshot.Token };
            await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { MutationId = job.Request.RequestId, MutationPayload = payload } }, token);
            var receipt = await MutationJournal.Execute(Data(job), job.Request.RequestId, payload, async ct =>
            {
                await DemandCurrent(job, ct);
                var archive = await WorktreeArchives.Create(store, job, snapshot, settings.Read().ArchiveRetentionDays, ct, saveHistory: job.Request.ExpectedBranch is not null);
                await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { Archives = [.. current.Archive.Archives, archive] } }, ct);
                var verified = archive.Complete && await WorktreeArchives.Verify(archive, snapshot, ct);
                if (verified)
                {
                    await DemandCurrent(job, ct); await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, ct);
                    var fresh = await UnavailableWorktree.Capture(job.Repository, job.Common, job.Request, store.DataDirectory, ct);
                    verified = fresh.Identity == job.Identity && fresh.Token == snapshot.Token;
                }
                if (verified) await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { VerifiedReplacementId = archive.Id } }, ct);
                return new JsonObject { ["archiveId"] = archive.Id, ["verified"] = verified };
            }, token, WorktreeJson.Options);
            if (receipt.State != "Completed") return new("Unknown", "Исход создания ZIP не подтверждён. Worktree и прежний архив не удалялись; проверьте исходную квитанцию.");
            var result = System.Text.Json.JsonSerializer.SerializeToElement(receipt.Result, WorktreeJson.Options);
            return result.GetProperty("verified").GetBoolean() ? new("Completed", "Архив проверен. Worktree, файлы и ветка сохранены.") : new("Failed", "Новый архив или актуальность снимка не подтверждены. Worktree и прежний ZIP сохранены.");
        }
        catch (OperationCanceledException) when (outerToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or OperationCanceledException)
        {
            if (error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal)) return new("Waiting", error.Message);
            return new(Current(job.Request.RequestId).Archive?.MutationId is null ? "Failed" : "Unknown", "Архивирование не подтверждено. Worktree и прежний ZIP сохранены: " + error.Message);
        }
    }
    private async Task<ArchiveRemovalResult> RecoverBackup(QueuedRemoval job, CancellationToken token)
    {
        if (job.Archive?.MutationId is not { } id || job.Archive.MutationPayload is not { } payload || MutationJournal.Read(Data(job), id) is null)
            return new("Unknown", "Создание архива прервано. Worktree и прежние ZIP сохранены; автоматического повтора нет.");
        try
        {
            var receipt = await MutationJournal.Execute(Data(job), id, payload, _ => throw new InvalidOperationException("Архив не создаётся повторно при сверке."), token, WorktreeJson.Options);
            if (receipt.State != "Completed") return new("Unknown", receipt.Message);
            var result = System.Text.Json.JsonSerializer.SerializeToElement(receipt.Result, WorktreeJson.Options);
            return new(result.GetProperty("verified").GetBoolean() ? "Completed" : "Failed", "Исход создания архива подтверждён прежней квитанцией. Worktree не удалялся.");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException) { return new("Unknown", error.Message); }
    }
}
