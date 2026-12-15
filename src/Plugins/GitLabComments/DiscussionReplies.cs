using System.Text.Json.Serialization;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReplyRequest(Guid RequestId, string DiscussionId, string ExpectedVersion, string ExpectedBinding,
    string Directory, string ExpectedWorktreeRevision, string ExpectedConnectionRevision, string Body);
public sealed record ReplyReceipt(Guid RequestId, ReplyRequest Request, string State, DateTimeOffset CreatedAt,
    long? AuthorId = null, long? NoteId = null, string? Error = null, DateTimeOffset? AcknowledgedAt = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReplyAcknowledgement(string Directory, string ExpectedWorktreeRevision, bool CheckedInGitLab);

/// <summary>A single explicit reply, never a background retry or a tool granted to the reviewer.</summary>
public sealed class DiscussionReplies(ReviewStore store, GitLabReader reader, GitLabConnection connection,
    WorktreeConnections worktrees, IPluginProjectSettings settings)
{
    public async Task<ReplyReceipt> SendAsync(Guid projectId, Guid subscriptionId, ReplyRequest request, CancellationToken token)
    {
        Validate(request);
        // Distinct namespace from native review leases. This lease spans the remote
        // attempt; after a crash, a persisted Started remains non-replayable.
        using var lease = store.ReplyLease(subscriptionId, request.RequestId);
        var value = store.Read(projectId, subscriptionId);
        var old = Find(value, request.RequestId);
        if (old is not null)
        {
            if (old.Request != request) throw new InvalidOperationException("RequestId ответа уже связан с другим текстом или обсуждением.");
            return old.State == "Started" ? await Save(old with { State = "Unknown", Error = "Прежняя отправка прервана. Проверьте обсуждение в GitLab; автоматического повтора нет." }) : old;
        }
        var access = await connection.CaptureAsync(projectId, token);
        await DemandAccess(); await DemandCurrent(token);
        // Refresh using the SAME captured credentials, not whichever connection
        // happens to be current at the next await.
        var snapshot = await reader.ReadForReplyAsync(projectId, value.Url, access, token);
        await store.ChangeAsync(projectId, subscriptionId, current => store.Merge(current, snapshot), token);
        DemandInput(snapshot);
        var actor = await reader.ReplyAccountAsync(access, token);
        await DemandCurrent(token); await DemandAccess();
        value = await store.ChangeAsync(projectId, subscriptionId, current =>
        {
            if ((current.Replies ?? []).Count >= 1000) throw new InvalidOperationException("Достигнут лимит сохранённых ответов этого MR. История не удалена.");
            if ((current.Replies ?? []).Any(item => item.Request.DiscussionId == request.DiscussionId && item.AcknowledgedAt is null && item.State is "Started" or "Unknown"))
                throw new InvalidOperationException("Есть неподтверждённая отправка в это обсуждение. Сначала проверьте исходный ответ; новый не отправлен.");
            DemandInput(current.History.Last());
            return current with { Replies = [.. current.Replies ?? [], new(request.RequestId, request, "Started", DateTimeOffset.UtcNow, actor)] };
        }, token);
        var receipt = Find(value, request.RequestId)!;
        try
        {
            // Persisted Started precedes the first possible network write. Any
            // uncertain failure after it is durable Unknown, never a fresh POST.
            await DemandCurrent(token); await DemandAccess();
            var noteId = await reader.PostReplyAsync(access, snapshot, request.DiscussionId, request.Body, actor, request.RequestId, token);
            return await Save(receipt with { State = "Completed", NoteId = noteId });
        }
        catch (ReplyRejectedException error)
        { return await Save(receipt with { State = "Rejected", Error = error.Message }); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return await Save(receipt with { State = "Unknown", Error = "Исход отправки не подтверждён. Проверьте обсуждение в GitLab. Повторная отправка заблокирована; текст сохранён." }); }

        async Task<ReplyReceipt> Save(ReplyReceipt receipt)
        {
            var saved = await store.ChangeAsync(projectId, subscriptionId, current => current with
            { Replies = (current.Replies ?? []).Select(item => item.RequestId == receipt.RequestId ? receipt : item).ToArray() }, CancellationToken.None);
            return Find(saved, receipt.RequestId)!;
        }
        async Task DemandAccess()
        {
            await connection.DemandRevisionAsync(projectId, request.ExpectedConnectionRevision, token);
            if (access.Revision != request.ExpectedConnectionRevision || !access.AllowWrites || !access.Authenticated)
                throw new InvalidOperationException("Ответы в GitLab выключены. Разрешите ручную отправку в настройке подключения проекта; для записи нужен токен api.");
        }
        async Task DemandCurrent(CancellationToken cancellation)
        {
            await worktrees.DemandCurrentAsync(projectId, subscriptionId, request.Directory, request.ExpectedWorktreeRevision, cancellation);
            if ((await settings.DisabledAsync(projectId, cancellation)).Contains("gitlab-comments"))
                throw new InvalidOperationException("Плагин отключён. Новый ответ не отправляется.");
        }
        void DemandInput(ReviewSnapshot current)
        {
            if (ReviewIdentity.Binding(current) != request.ExpectedBinding || !current.Discussions.Any(item => item.Id == request.DiscussionId && item.Version == request.ExpectedVersion))
                throw new InvalidOperationException("Обсуждение или MR изменились. Прочитайте новую редакцию перед отправкой; черновик сохранён.");
        }
    }
    public async Task<ReplyReceipt> AcknowledgeAsync(Guid projectId, Guid subscriptionId, Guid requestId, ReplyAcknowledgement request, CancellationToken token)
    {
        if (!request.CheckedInGitLab) throw new ArgumentException("Сначала проверьте обсуждение в GitLab.");
        using var lease = store.ReplyLease(subscriptionId, requestId);
        await worktrees.DemandCurrentAsync(projectId, subscriptionId, request.Directory, request.ExpectedWorktreeRevision, token);
        var result = await store.ChangeAsync(projectId, subscriptionId, current => current with
        { Replies = (current.Replies ?? []).Select(item => item.RequestId == requestId && item.State == "Unknown" ? item with { AcknowledgedAt = item.AcknowledgedAt ?? DateTimeOffset.UtcNow } : item).ToArray() }, token);
        return Find(result, requestId) ?? throw new KeyNotFoundException();
    }
    private static ReplyReceipt? Find(Subscription value, Guid id) => (value.Replies ?? []).SingleOrDefault(item => item.RequestId == id);
    private static void Validate(ReplyRequest request)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.DiscussionId) || request.DiscussionId.Length > 200 ||
            request.ExpectedVersion?.Length != 64 || request.ExpectedBinding?.Length != 64 || string.IsNullOrWhiteSpace(request.Directory) ||
            string.IsNullOrWhiteSpace(request.ExpectedWorktreeRevision) || string.IsNullOrWhiteSpace(request.ExpectedConnectionRevision))
            throw new ArgumentException("Нужны RequestId, текущий worktree и точная редакция обсуждения/подключения.");
        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 16000 || request.Body.Contains('\0'))
            throw new ArgumentException("Введите ответ до 16000 символов.");
        // GitLab executes quick actions in note bodies. Do not turn a reply into
        // an unintended /merge, /close, /assign or other remote action.
        if (request.Body.Split('\n').Any(line => line.TrimStart().StartsWith('/')))
            throw new ArgumentException("Команды GitLab, начинающиеся с / в отдельной строке, здесь не поддерживаются. Отправка только текста ответа.");
    }
}

public sealed class ReplyRejectedException(string message) : InvalidOperationException(message);
