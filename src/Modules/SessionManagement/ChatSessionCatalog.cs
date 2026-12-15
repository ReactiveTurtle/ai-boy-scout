using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SessionManagement;

internal sealed class ChatSessionCatalog(IServiceScopeFactory scopes, ISessionBackend backend) : IChatSessionCatalog
{
    public async Task<RegisteredChatPage> ListAsync(int limit, int offset, CancellationToken token)
    {
        if (limit is < 1 or > 50 || offset is < 0 or > 1_000_000)
            throw new ArgumentException("Лимит — 1–50, смещение — 0–1000000.");
        await using var scope = scopes.CreateAsyncScope();
        var registrations = await scope.ServiceProvider.GetRequiredService<SessionDbContext>().Chats.AsNoTracking()
            .OrderBy(item => item.ChatId).Skip(offset).Take(limit + 1).ToArrayAsync(token);
        var page = registrations.Take(limit).ToArray();
        var items = new RegisteredChatSummary[page.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, page.Length), new ParallelOptions
        { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (index, cancellation) =>
        {
            var registration = page[index];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var session = await backend.ReadAsync(registration.OpenCodeSessionId, deadline.Token);
                items[index] = session is null
                    ? new(registration.ChatId, null, null, "Missing", null, null, "Сессия не найдена в OpenCode. Регистрация сохранена.")
                    : Summary(registration.ChatId, session);
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or ArgumentException or OverflowException)
            {
                items[index] = new(registration.ChatId, null, null, "Unavailable", null, null,
                    "Не удалось прочитать сессию. Проверьте доступность OpenCode и обновите список.");
            }
        });
        return new(items, registrations.Length > limit ? offset + limit : null, DateTimeOffset.UtcNow);
    }

    private static RegisteredChatSummary Summary(Guid id, JsonObject session)
    {
        var busy = session["time"]?["busy"]?.GetValue<double>();
        var idle = session["time"]?["idle"]?.GetValue<double>();
        var state = busy is not null && busy > (idle ?? 0) ? "Running" : session["outcome"]?.GetValue<string>() switch
        {
            "succeeded" => "Completed", "failed" => "Failed", "interrupted" => "Interrupted",
            _ => idle is not null ? "Idle" : "Unknown"
        };
        var updated = session["time"]?["updated"]?.GetValue<double>();
        var model = session["model"];
        return new(id, session["title"]?.GetValue<string>(), session["location"]?["directory"]?.GetValue<string>(), state,
            updated is not null ? DateTimeOffset.FromUnixTimeMilliseconds(checked((long)updated.Value)) : null,
            model is null ? null : model["providerID"]?.GetValue<string>() + "/" + model["id"]?.GetValue<string>(), null);
    }
}
