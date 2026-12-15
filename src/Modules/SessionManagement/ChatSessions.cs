using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed class ChatSessions(IServiceScopeFactory scopes, ISessionBackend backend) : IChatSessions, IExecutorChatSessions, IRegisteredSessionFactory
{
    public async Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 240)
            throw new ArgumentException("Название чата должно содержать 1–240 символов.");
        if (string.IsNullOrWhiteSpace(request.Directory) || !Path.IsPathFullyQualified(request.Directory))
            throw new ArgumentException("Укажите абсолютный путь к каталогу чата.");
        var payload = new JsonObject
        {
            ["title"] = request.Title.Trim(), ["location"] = new JsonObject { ["directory"] = Path.GetFullPath(request.Directory) },
            ["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" }),
        };
        if (request.ParentChatId is { } parent)
        {
            var registration = await FindAsync(parent, token) ?? throw new KeyNotFoundException("Родительский чат не зарегистрирован в реестре сессий.");
            payload["parentID"] = registration.OpenCodeSessionId;
        }
        var created = await CreateTrackedAsync(payload, token);
        return Info(created.ChatId, created.Session);
    }

    public async Task<JsonObject> CreateNativeAsync(JsonObject payload, CancellationToken token) =>
        (await CreateTrackedAsync(payload, token)).Session;

    public async Task<ChatInfo> CreateExecutorAsync(string title, string directory, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 240)
            throw new ArgumentException("Название чата должно содержать 1–240 символов.");
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new ArgumentException("Нужен существующий абсолютный каталог исполнителя.");
        // Same native defaults as an ordinary Stage executor. Do not replace project permissions with blanket allows.
        var created = await CreateTrackedAsync(new JsonObject
        {
            ["title"] = title.Trim(), ["location"] = new JsonObject { ["directory"] = Path.GetFullPath(directory) }
        }, token);
        return Info(created.ChatId, created.Session);
    }

    public async Task<ChatInfo?> GetAsync(Guid chatId, CancellationToken token)
    {
        var registration = await FindAsync(chatId, token);
        if (registration is null) return null; // Never inspect an arbitrary native chat by guessing its ID.
        var session = await backend.ReadAsync(registration.OpenCodeSessionId, token);
        return session is null ? null : Info(chatId, session);
    }

    public async Task<ChatMessages?> ReadMessagesAsync(Guid chatId, int limit, string? cursor, CancellationToken token)
    {
        if (limit is < 1 or > 100 || cursor?.Length > 2048) throw new ArgumentException("Лимит сообщений — 1–100; cursor — до 2048 символов.");
        var registration = await FindAsync(chatId, token);
        if (registration is null) return null;
        var page = await backend.ReadMessagesAsync(registration.OpenCodeSessionId, limit, cursor, token);
        return page is null ? null : new(chatId, page["data"]!.DeepClone().AsArray(), page["cursor"]?["next"]?.GetValue<string>());
    }

    internal async Task<ChatInfo> CreateUserTrackedAsync(JsonObject payload, Action<JsonObject> validate, CancellationToken token)
    {
        var created = await CreateTrackedAsync(payload, token, validate);
        return Info(created.ChatId, created.Session);
    }

    private async Task<(Guid ChatId, JsonObject Session)> CreateTrackedAsync(JsonObject payload, CancellationToken token, Action<JsonObject>? validate = null)
    {
        // Provenance travels with native creation; AInbox must not infer ownership
        // from titles or read TodoGraph's private chat registry.
        payload = payload.DeepClone().AsObject();
        var metadata = payload["metadata"]?.DeepClone().AsObject() ?? new JsonObject();
        var inbox = metadata["ainbox"]?.DeepClone().AsObject() ?? new JsonObject();
        inbox["createdBy"] = "todograph";
        metadata["ainbox"] = inbox;
        payload["metadata"] = metadata;
        var session = await backend.CreateAsync(payload, token);
        var nativeId = session["id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(nativeId) || nativeId.Length > 200)
            throw new InvalidOperationException("OpenCode вернул некорректный ID созданного чата.");
        validate?.Invoke(session); // Validate user-create ownership before registering an existing native ID.
        // Once the remote ID is known, caller cancellation must not erase the ownership fact.
        // Never compensate by deleting the remote chat after a database error.
        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SessionDbContext>();
        var existing = await db.Chats.AsNoTracking().SingleOrDefaultAsync(item => item.OpenCodeSessionId == nativeId, persist.Token);
        if (existing is not null) return (existing.ChatId, session);
        var chat = new StoredChat { ChatId = Guid.NewGuid(), OpenCodeSessionId = nativeId };
        db.Chats.Add(chat);
        try { await db.SaveChangesAsync(persist.Token); }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            existing = await db.Chats.AsNoTracking().SingleOrDefaultAsync(item => item.OpenCodeSessionId == nativeId, persist.Token);
            if (existing is null) throw;
            return (existing.ChatId, session);
        }
        return (chat.ChatId, session);
    }

    private async Task<StoredChat?> FindAsync(Guid chatId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SessionDbContext>().Chats.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ChatId == chatId, token);
    }
    private static ChatInfo Info(Guid chatId, JsonObject session) => new(chatId,
        session["title"]?.GetValue<string>() ?? "", session["location"]?["directory"]?.GetValue<string>() ?? "");
}
