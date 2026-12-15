using System.Text.Json.Serialization;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NoteDeleteRequest(Guid RequestId, string DiscussionId, long NoteId, string ExpectedVersion, string ExpectedBinding,
    string Directory, string ExpectedWorktreeRevision, string ExpectedConnectionRevision);
public sealed record NoteDeleteReceipt(Guid RequestId, NoteDeleteRequest Request, string State, DateTimeOffset CreatedAt,
    long AuthorId, string? Error = null, DateTimeOffset? AcknowledgedAt = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NoteDeleteAcknowledgement(string Directory, string ExpectedWorktreeRevision, bool CheckedInGitLab);

/// <summary>Delete one freshly verified own note; never a broad moderator action.</summary>
public sealed class NoteDeletion(ReviewStore store, GitLabReader reader, GitLabConnection connection,
    WorktreeConnections worktrees, IPluginProjectSettings settings)
{
    public async Task<NoteDeleteReceipt> SendAsync(Guid projectId, Guid subscriptionId, NoteDeleteRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.NoteId <= 0 || string.IsNullOrWhiteSpace(request.DiscussionId) || request.DiscussionId.Length > 200 ||
            request.ExpectedVersion?.Length != 64 || request.ExpectedBinding?.Length != 64 || string.IsNullOrWhiteSpace(request.Directory) ||
            string.IsNullOrWhiteSpace(request.ExpectedWorktreeRevision) || string.IsNullOrWhiteSpace(request.ExpectedConnectionRevision))
            throw new ArgumentException("Нужны RequestId, note ID, текущий worktree и точная редакция обсуждения/подключения.");
        using var lease = store.DeleteLease(subscriptionId, request.RequestId);
        var value = store.Read(projectId, subscriptionId);
        if (Find(value, request.RequestId) is { } old)
        {
            if (old.Request != request) throw new InvalidOperationException("RequestId удаления уже связан с другим комментарием.");
            return old.State == "Started" ? await Save(old with { State = "Unknown", Error = "Прежнее удаление прервано. Проверьте комментарий в GitLab; повторного DELETE нет." }) : old;
        }
        var access = await connection.CaptureAsync(projectId, token);
        await DemandAccess(); await DemandCurrent(token);
        var snapshot = await reader.ReadForReplyAsync(projectId, value.Url, access, token);
        await store.ChangeAsync(projectId, subscriptionId, current => store.Merge(current, snapshot), token);
        DemandInput(snapshot);
        var actor = await reader.ReplyAccountAsync(access, token);
        if (snapshot.Discussions.Single(item => item.Id == request.DiscussionId).Notes.Single(item => item.Id == request.NoteId).AuthorId != actor)
            throw new InvalidOperationException("Можно удалить только собственный комментарий текущего аккаунта GitLab. Чужой комментарий не удалён.");
        await DemandCurrent(token); await DemandAccess();
        value = await store.ChangeAsync(projectId, subscriptionId, current =>
        {
            DemandInput(current.History.Last());
            if ((current.Deletions ?? []).Count >= 1000) throw new InvalidOperationException("Достигнут лимит сохранённых удалений этого MR; история не удалена.");
            if ((current.Deletions ?? []).Any(item => item.Request.NoteId == request.NoteId && item.AcknowledgedAt is null && item.State is "Started" or "Unknown"))
                throw new InvalidOperationException("Есть неподтверждённое удаление этого комментария. Проверьте исходный запрос.");
            return current with { Deletions = [.. current.Deletions ?? [], new(request.RequestId, request, "Started", DateTimeOffset.UtcNow, actor)] };
        }, token);
        var receipt = Find(value, request.RequestId)!;
        try
        {
            await DemandCurrent(token); await DemandAccess();
            await reader.DeleteOwnNoteAsync(access, snapshot, request.DiscussionId, request.NoteId, request.RequestId, token);
            return await Save(receipt with { State = "Completed" });
        }
        catch (NoteDeleteRejectedException error) { return await Save(receipt with { State = "Rejected", Error = error.Message }); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return await Save(receipt with { State = "Unknown", Error = "Исход удаления не подтверждён. Проверьте комментарий в GitLab; автоматического повтора нет." }); }

        async Task<NoteDeleteReceipt> Save(NoteDeleteReceipt receipt)
        {
            var saved = await store.ChangeAsync(projectId, subscriptionId, current => current with
            { Deletions = (current.Deletions ?? []).Select(item => item.RequestId == receipt.RequestId ? receipt : item).ToArray() }, CancellationToken.None);
            return Find(saved, receipt.RequestId)!;
        }
        async Task DemandAccess()
        {
            await connection.DemandRevisionAsync(projectId, request.ExpectedConnectionRevision, token);
            if (access.Revision != request.ExpectedConnectionRevision || !access.AllowDeleteOwnNotes || !access.Authenticated)
                throw new InvalidOperationException("Удаление своих комментариев выключено. Разрешите его отдельно в настройке подключения проекта; нужен токен api.");
        }
        async Task DemandCurrent(CancellationToken cancellation)
        {
            await worktrees.DemandCurrentAsync(projectId, subscriptionId, request.Directory, request.ExpectedWorktreeRevision, cancellation);
            if ((await settings.DisabledAsync(projectId, cancellation)).Contains("gitlab-comments")) throw new InvalidOperationException("Плагин отключён; удаление не выполняется.");
        }
        void DemandInput(ReviewSnapshot current)
        {
            if (ReviewIdentity.Binding(current) != request.ExpectedBinding || !current.Discussions.Any(item => item.Id == request.DiscussionId && item.Version == request.ExpectedVersion && item.Notes.Any(note => note.Id == request.NoteId)))
                throw new InvalidOperationException("Комментарий или MR изменились либо комментарий уже отсутствует. Обновите обсуждение перед удалением.");
        }
    }
    public async Task<NoteDeleteReceipt> AcknowledgeAsync(Guid projectId, Guid subscriptionId, Guid requestId, NoteDeleteAcknowledgement request, CancellationToken token)
    {
        if (!request.CheckedInGitLab) throw new ArgumentException("Сначала проверьте комментарий в GitLab.");
        using var lease = store.DeleteLease(subscriptionId, requestId);
        await worktrees.DemandCurrentAsync(projectId, subscriptionId, request.Directory, request.ExpectedWorktreeRevision, token);
        var saved = await store.ChangeAsync(projectId, subscriptionId, current => current with
        { Deletions = (current.Deletions ?? []).Select(item => item.RequestId == requestId && item.State == "Unknown" ? item with { AcknowledgedAt = item.AcknowledgedAt ?? DateTimeOffset.UtcNow } : item).ToArray() }, token);
        return Find(saved, requestId) ?? throw new KeyNotFoundException();
    }
    private static NoteDeleteReceipt? Find(Subscription value, Guid id) => (value.Deletions ?? []).SingleOrDefault(item => item.RequestId == id);
}
public sealed class NoteDeleteRejectedException(string message) : InvalidOperationException(message);
