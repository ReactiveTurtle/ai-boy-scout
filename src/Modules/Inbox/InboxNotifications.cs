using Inbox.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;

namespace Inbox;

internal sealed class InboxNotifications(InboxDbContext db) : IInboxNotifications
{
    public async Task<PublishInboxNotificationResult> PublishAsync(PublishInboxNotification request, CancellationToken token)
    {
        var source = Required(request.Source, 120, "source");
        var externalId = Required(request.ExternalId, 200, "externalId");
        var title = Required(request.Title, 240, "title");
        var message = Required(request.Message, 16000, "message");
        var sessionId = request.SessionId is null ? null : Required(request.SessionId, 200, "sessionId");
        var entry = new StoredNotification { Id = Guid.NewGuid(), Source = source, ExternalId = externalId,
            Title = title, Message = message, SessionId = sessionId, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        var existing = await ExistingAsync(source, externalId, token);
        if (existing is not null) return Repeated(existing, entry);
        db.Notifications.Add(entry);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            db.Entry(entry).State = EntityState.Detached;
            existing = await ExistingAsync(source, externalId, token);
            if (existing is null) throw;
            return Repeated(existing, entry);
        }
        return new(ToDto(entry), true);
    }

    public async Task<InboxNotification?> GetAsync(Guid id, CancellationToken token)
    {
        var entry = await db.Notifications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        return entry is null ? null : ToDto(entry);
    }

    public async Task<InboxNotificationPage> ListAsync(bool unreadOnly, int limit, long? before, CancellationToken token)
    {
        if (limit is < 1 or > 100 || before is <= 0) throw new ArgumentException("limit должен быть 1–100, before — положительным номером записи.");
        var query = db.Notifications.AsNoTracking().Where(item => (!unreadOnly || item.ReadAt == null) &&
            (!before.HasValue || item.Sequence < before.Value));
        var entries = await query.OrderByDescending(item => item.Sequence).Take(limit + 1).ToArrayAsync(token);
        return new(entries.Take(limit).Select(ToDto).ToArray(), entries.Length > limit ? entries[limit - 1].Sequence : null);
    }

    public async Task<InboxNotification?> MarkReadAsync(Guid id, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await db.Notifications.Where(item => item.Id == id && item.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ReadAt, now), token);
        return await GetAsync(id, token);
    }

    private Task<StoredNotification?> ExistingAsync(string source, string externalId, CancellationToken token) =>
        db.Notifications.AsNoTracking().SingleOrDefaultAsync(item => item.Source == source && item.ExternalId == externalId, token);

    private static PublishInboxNotificationResult Repeated(StoredNotification existing, StoredNotification incoming)
    {
        if (existing.Title != incoming.Title || existing.Message != incoming.Message || existing.SessionId != incoming.SessionId)
            throw new InvalidOperationException("Этот source/externalId уже использован для другого уведомления.");
        return new(ToDto(existing), false);
    }

    private static string Required(string? value, int limit, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit)
            throw new ArgumentException($"Поле {field} обязательно, не более {limit} символов.");
        return value.Trim();
    }

    private static InboxNotification ToDto(StoredNotification entry) => new(entry.Sequence, entry.Id, entry.Source, entry.ExternalId,
        entry.Title, entry.Message, entry.SessionId, DateTimeOffset.FromUnixTimeMilliseconds(entry.CreatedAt),
        entry.ReadAt is { } readAt ? DateTimeOffset.FromUnixTimeMilliseconds(readAt) : null);
}
