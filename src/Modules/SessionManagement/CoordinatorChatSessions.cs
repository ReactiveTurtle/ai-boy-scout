using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed class CoordinatorChatSessions(IServiceScopeFactory scopes, IExternalChatSessions external, IExternalSessionBackend history,
    ISessionBackend backend, ISessionTransport transport, SessionCommandGate commands, ExternalChatSessions continuations) : ICoordinatorChatSessions
{
    private static JsonArray Denied() => new(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" });

    public async Task<CoordinatorChat?> ReadAsync(string consumer, Guid projectId, Guid ownerId, string directory, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); await Context(scope).DemandAsync(consumer, projectId, directory, token);
        var row = await Database(scope).CoordinatorChats.AsNoTracking().SingleOrDefaultAsync(item => item.OwnerId == ownerId, token);
        if (row is null) return null;
        Address(row, consumer, projectId, directory); return View(row);
    }

    public async Task<CoordinatorChat> AttachAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, string sessionId, CoordinatorChatRole role, CancellationToken token)
    {
        if (ownerId == Guid.Empty || requestId == Guid.Empty) throw new ArgumentException("Нужны рабочий контекст и RequestId подключения.");
        if (string.IsNullOrWhiteSpace(role.InstructionKey) || role.InstructionKey.Length > 100 || string.IsNullOrWhiteSpace(role.Instructions) || role.Instructions.Length > 32000)
            throw new ArgumentException("Нужен ограниченный контракт роли координатора.");
        await commands.Gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
            await Context(scope).DemandAsync(consumer, projectId, directory, token);
            var row = await db.CoordinatorChats.SingleOrDefaultAsync(item => item.OwnerId == ownerId, token);
            if (row is not null)
            {
                Address(row, consumer, projectId, directory);
                if (row.SessionId != sessionId || row.RequestId != requestId || row.InstructionKey != role.InstructionKey || row.Instructions != role.Instructions)
                    throw new InvalidOperationException("У этого разговора уже есть подключение координатора. Сверьте исходную операцию; другой чат автоматически не подставляется.");
                return View(row); // Lost response: never repeat a policy mutation from another POST.
            }
            if (await db.CoordinatorChats.AnyAsync(item => item.SessionId == sessionId || item.RequestId == requestId, token))
                throw new InvalidOperationException("Сессия или RequestId уже связаны с другим разговором.");
            var preview = await external.PreviewAsync(consumer, projectId, directory, sessionId, token);
            if (preview.State != "Idle") throw new InvalidOperationException("Для перехода роли нужен незапущенный неархивный чат. Завершите его текущую работу в OpenCode и повторите проверку ID.");
            // Validate current target ownership before observing/persisting any cross-link delivery witness.
            await continuations.DemandContinuationFenceAsync(sessionId, true, token);
            var link = await external.AttachAsync(consumer, projectId, directory, sessionId, token);
            if (await db.ExternalChatSends.AnyAsync(item => item.LinkId == link.LinkId && (item.State == "Recorded" || item.State == "Submitting" || item.State == "Waiting"), token))
                throw new InvalidOperationException("Сначала разрешите исходную неподтверждённую отправку этого чата. Переход роли её не отменяет и не повторяет.");
            var native = await backend.ReadAsync(sessionId, token) ?? throw new KeyNotFoundException("Исходный чат недоступен.");
            ValidateNative(native, sessionId, directory);
            var oldHistory = await history.MessagesAsync(sessionId, null, token);
            // Preview has already refused registered service chats; a registered purpose=user-session retains its identity.
            var registered = await db.Chats.AsNoTracking().SingleOrDefaultAsync(item => item.OpenCodeSessionId == sessionId, token);
            row = new() { OwnerId = ownerId, Consumer = consumer, ProjectId = projectId, RequestId = requestId, ChatId = registered?.ChatId ?? Guid.NewGuid(), LinkId = link.LinkId,
                SessionId = sessionId, Directory = Path.GetFullPath(directory), Title = preview.Title,
                OriginalPermissions = native["permissions"]?.ToJsonString() ?? "null", HistoryThroughId = oldHistory["data"]?.AsArray().FirstOrDefault()?["id"]?.GetValue<string>(),
                InstructionKey = role.InstructionKey, Instructions = role.Instructions };
            db.CoordinatorChats.Add(row); await db.SaveChangesAsync(token); // Fence before native mutation; old direct sends now blocked.
            return await Advance(scope, row, token);
        }
        finally { commands.Gate.Release(); }
    }

    public async Task<CoordinatorChat> DecideAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, long decisionId, string option, CancellationToken token)
    {
        if (option is not ("retry" or "defer" or "cancel" or "resume")) throw new ArgumentException("Неизвестный ответ подключения.");
        await commands.Gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await Database(scope).CoordinatorChats.SingleAsync(item => item.OwnerId == ownerId, token);
            Address(row, consumer, projectId, directory); await Context(scope).DemandAsync(consumer, projectId, directory, token);
            await continuations.DemandContinuationFenceAsync(row.SessionId, true, token);
            if (option == "resume" && row.RequestId == requestId && row.DecisionId == decisionId && row.State is "Deferred" or "Cancelled")
            {
                row.State = "Waiting"; row.DecisionId = null; row.DecisionGeneration++; row.DecisionUndelivered = true;
                await Database(scope).SaveChangesAsync(token); await Deliver(scope, row, token); return View(row);
            }
            if (row.RequestId != requestId || row.DecisionId != decisionId || row.State is not ("Waiting" or "Deferred"))
                throw new InvalidOperationException("Ответ не относится к текущему подключению.");
            var request = await Inbox(scope).ReplyAsync(decisionId, option, token);
            if (request.ExternalId != DecisionAddress(row) || request.Reply?.OptionId != option) throw new InvalidOperationException("AInbox не подтвердил адресный ответ.");
            return await ApplyDecision(scope, row, option, token);
        }
        finally { commands.Gate.Release(); }
    }

    public async Task<JsonObject> MessagesAsync(string consumer, Guid projectId, Guid ownerId, string directory, string? cursor, CancellationToken token)
    {
        var row = await ReadAsync(consumer, projectId, ownerId, directory, token) ?? throw new KeyNotFoundException("Чат координатора не подключён.");
        await DemandAsync(consumer, projectId, ownerId, directory, row.ChatId, token);
        if (cursor?.Length > 2048) throw new ArgumentException("Cursor превышает 2048 символов.");
        await using var scope = scopes.CreateAsyncScope();
        var through = await Database(scope).CoordinatorChats.Where(item => item.OwnerId == ownerId).Select(item => item.HistoryThroughId).SingleAsync(token);
        if (through is null) return new JsonObject { ["messages"] = new JsonArray(), ["nextCursor"] = null, ["observedAt"] = DateTimeOffset.UtcNow.ToString("o") };
        var page = await history.MessagesAsync(row.SessionId, cursor, token);
        if (cursor is null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (!page["data"]!.AsArray().Any(item => item?["id"]?.GetValue<string>() == through))
            {
                var next = page["cursor"]?["next"]?.GetValue<string>();
                if (next is null || !seen.Add(next)) throw new InvalidOperationException("Граница прежней истории недоступна или cursor повторяется. Контекст не подменён пустым результатом; проверьте историю/откат в OpenCode.");
                page = await history.MessagesAsync(row.SessionId, next, token);
            }
        }
        var data = page["data"]!.AsArray();
        var start = cursor is null ? data.TakeWhile(item => item?["id"]?.GetValue<string>() != through).Count() : 0;
        var messages = new JsonArray(data.Skip(start).Select(item => item?.DeepClone()).ToArray());
        return new JsonObject { ["messages"] = messages, ["nextCursor"] = page["cursor"]?["next"]?.DeepClone(), ["observedAt"] = DateTimeOffset.UtcNow.ToString("o") };
    }

    public async Task DemandAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid chatId, CancellationToken token)
    {
        var row = await ReadAsync(consumer, projectId, ownerId, directory, token) ?? throw new InvalidOperationException("Привязка координатора потеряна; новая сессия не создаётся.");
        if (row.State != "Ready" || row.ChatId != chatId) throw new InvalidOperationException("Переход роли координатора не подтверждён. Откройте подключение и разрешите исходную операцию.");
        var native = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Подключённый чат удалён. История TodoGraph сохранена, новая сессия не подставлена.");
        ValidateNative(native, row.SessionId, directory, false);
        if (!JsonNode.DeepEquals(native["permissions"], Denied())) throw new UnauthorizedAccessException("Права чата координатора изменены в другом клиенте. Автоматически они не перезаписываются; новые ходы остановлены.");
    }

    private async Task<CoordinatorChat> Advance(AsyncServiceScope scope, StoredCoordinatorChat row, CancellationToken token)
    {
        await continuations.DemandContinuationFenceAsync(row.SessionId, true, token);
        try
        {
            await Context(scope).DemandAsync(row.Consumer, row.ProjectId, row.Directory, token);
            await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(row.ProjectId, row.Directory, token);
            var native = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Исходная сессия недоступна.");
            ValidateNative(native, row.SessionId, row.Directory);
            using var connection = await transport.ConnectAsync(token);
            var path = "api/session/" + Uri.EscapeDataString(row.SessionId);
            foreach (var suffix in new[] { "/inbox", "/form", "/permission" })
            {
                var pending = await connection.Client.GetFromJsonAsync<JsonObject>(path + suffix, token);
                if (pending?["data"] is not JsonArray { Count: 0 }) throw new InvalidOperationException("В исходном чате есть ожидающий ввод, вопрос или permission. Завершите их в OpenCode/AInbox; подключение не отвечает за вас.");
            }
            native = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Исходная сессия недоступна.");
            ValidateNative(native, row.SessionId, row.Directory);
            if (!JsonNode.DeepEquals(native["permissions"], Denied()))
            {
                if (!JsonNode.DeepEquals(native["permissions"], JsonNode.Parse(row.OriginalPermissions)))
                    throw new InvalidOperationException("Права исходного чата изменились после согласования. Автоматическая замена новой политики запрещена.");
                await Context(scope).DemandAsync(row.Consumer, row.ProjectId, row.Directory, token);
                await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(row.ProjectId, row.Directory, token);
                // Idempotent restrictive update. Never change createdBy/model/history or grant tools.
                using var response = await connection.Client.PatchAsJsonAsync(path, new JsonObject { ["permissions"] = Denied() }, token);
                response.EnsureSuccessStatusCode();
            }
            native = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Нет подтверждения перехода роли.");
            ValidateNative(native, row.SessionId, row.Directory);
            if (!JsonNode.DeepEquals(native["permissions"], Denied())) throw new InvalidOperationException("OpenCode не подтвердил ограниченную роль координатора.");
            await Context(scope).DemandAsync(row.Consumer, row.ProjectId, row.Directory, token);
            var instructionsPath = "api/experimental/session/" + Uri.EscapeDataString(row.SessionId) + "/instructions/entries";
            var entries = await connection.Client.GetFromJsonAsync<JsonObject>(instructionsPath, token);
            if (!JsonNode.DeepEquals(entries?["data"]?.AsArray().SingleOrDefault(item => item?["key"]?.GetValue<string>() == row.InstructionKey)?["value"], JsonValue.Create(row.Instructions)))
            {
                using var instructions = await connection.Client.PutAsJsonAsync(instructionsPath + "/" + Uri.EscapeDataString(row.InstructionKey), new { value = row.Instructions }, token);
                instructions.EnsureSuccessStatusCode();
                entries = await connection.Client.GetFromJsonAsync<JsonObject>(instructionsPath, token);
                if (!JsonNode.DeepEquals(entries?["data"]?.AsArray().SingleOrDefault(item => item?["key"]?.GetValue<string>() == row.InstructionKey)?["value"], JsonValue.Create(row.Instructions)))
                    throw new InvalidOperationException("OpenCode не подтвердил инструкции координатора. Чат не объявлен подключённым.");
            }
            var db = Database(scope);
            if (!await db.Chats.AnyAsync(item => item.ChatId == row.ChatId && item.OpenCodeSessionId == row.SessionId, token))
            {
                if (await db.Chats.AnyAsync(item => item.OpenCodeSessionId == row.SessionId, token)) throw new InvalidOperationException("Сессия уже зарегистрирована другим сценарием.");
                db.Chats.Add(new StoredChat { ChatId = row.ChatId, OpenCodeSessionId = row.SessionId });
            }
            row.State = "Ready"; row.Error = null; row.DecisionUndelivered = false;
            await db.SaveChangesAsync(token);
            return View(row);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            row.State = "Waiting"; row.Error = error is InvalidOperationException or KeyNotFoundException ? error.Message : "Не удалось подтвердить переход роли. Исходная сессия и RequestId сохранены; проверьте подключение и исходную операцию.";
            row.DecisionUndelivered = true; await Database(scope).SaveChangesAsync(persist.Token);
            await Deliver(scope, row, persist.Token); return View(row);
        }
    }
    private static async Task Deliver(AsyncServiceScope scope, StoredCoordinatorChat row, CancellationToken token)
    {
        try
        {
            var decision = await Inbox(scope).PublishAsync(new(DecisionAddress(row), "Подключение чата координатора ожидает решения",
                    $"Проект {row.ProjectId}, worktree {row.Directory}, чат {row.SessionId}. {row.Error}\nПовтор сверяет ту же сессию и ограничивает её до роли координатора. Прямые инструменты отключаются также в OpenCode; работу выполняют отдельные исполнители. История и происхождение сохраняются. Отмена/отсрочка прекращают дальнейшие попытки, но не восстанавливают уже ограниченные права.", row.SessionId,
                    [new("retry", "Проверить и продолжить", "Та же сессия и исходная политика; без нового чата или prompt."), new("defer", "Отложить", "Не продолжать переход роли."), new("cancel", "Отменить", "Не восстанавливает уже ограниченные права автоматически.")]), token);
                if (decision.ExternalId != DecisionAddress(row)) throw new InvalidOperationException("Не совпал адрес обращения.");
                row.DecisionId = decision.Id; row.DecisionUndelivered = false;
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException) { row.DecisionUndelivered = true; }
        await Database(scope).SaveChangesAsync(token);
    }

    private async Task<CoordinatorChat> ApplyDecision(AsyncServiceScope scope, StoredCoordinatorChat row, string option, CancellationToken token)
    {
        await Inbox(scope).ResolveAsync(row.DecisionId!.Value, option, "applied", "Решение принято только для исходного подключения координатора.", token);
        if (option == "retry")
        {
            // A fresh addressed human decision re-pins current permissions before the same restrictive transition.
            var current = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Исходный чат недоступен. Ответ сохранён в AInbox; восстановите OpenCode и проверьте исходную операцию.");
            ValidateNative(current, row.SessionId, row.Directory);
            row.OriginalPermissions = current["permissions"]?.ToJsonString() ?? "null";
            row.DecisionId = null; row.DecisionGeneration++; await Database(scope).SaveChangesAsync(token);
            return await Advance(scope, row, token);
        }
        row.State = option == "defer" ? "Deferred" : "Cancelled"; await Database(scope).SaveChangesAsync(token); return View(row);
    }
    public async Task<CoordinatorChat> RequestRepairAsync(string consumer, Guid projectId, Guid ownerId, string directory, CancellationToken token)
    {
        await commands.Gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await Database(scope).CoordinatorChats.SingleAsync(item => item.OwnerId == ownerId, token);
            Address(row, consumer, projectId, directory); await Context(scope).DemandAsync(consumer, projectId, directory, token);
            if (row.State != "Ready") return View(row);
            await continuations.DemandContinuationFenceAsync(row.SessionId, true, token);
            var current = await backend.ReadAsync(row.SessionId, token) ?? throw new KeyNotFoundException("Подключённый чат недоступен. Восстановите его в OpenCode; новая сессия не создаётся.");
            ValidateNative(current, row.SessionId, directory, false);
            if (JsonNode.DeepEquals(current["permissions"], Denied())) return View(row);
            row.State = "Waiting"; row.Error = "Права подключённого чата изменены другим клиентом. Новое сообщение не отправлено. Предлагается явно восстановить ограниченную роль координатора в той же сессии.";
            row.DecisionGeneration++; row.DecisionId = null; row.DecisionUndelivered = true;
            await Database(scope).SaveChangesAsync(token); await Deliver(scope, row, token); return View(row);
        }
        finally { commands.Gate.Release(); }
    }
    public async Task<CoordinatorChat> CheckAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, CancellationToken token)
    {
        await commands.Gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await Database(scope).CoordinatorChats.SingleAsync(item => item.OwnerId == ownerId, token);
            Address(row, consumer, projectId, directory); await Context(scope).DemandAsync(consumer, projectId, directory, token);
            if (row.RequestId != requestId) throw new InvalidOperationException("Другой RequestId подключения.");
            await continuations.DemandContinuationFenceAsync(row.SessionId, true, token);
            if (row.State == "Preparing") return await Advance(scope, row, token);
            if (row.State == "Waiting" && row.DecisionUndelivered) await Deliver(scope, row, token);
            if (row.State == "Waiting" && row.DecisionId is { } id)
            {
                var decision = (await Inbox(scope).ListAsync(null, token)).SingleOrDefault(item => item.Id == id && item.ExternalId == DecisionAddress(row));
                if (decision?.Status is "answered" or "applied" && decision.Reply?.OptionId is "retry" or "defer" or "cancel")
                    return await ApplyDecision(scope, row, decision.Reply.OptionId, token);
            }
            return View(row);
        }
        finally { commands.Gate.Release(); }
    }
    private static void ValidateNative(JsonObject native, string sessionId, string directory, bool requireIdle = true)
    {
        var path = native["location"]?["directory"]?.GetValue<string>();
        if (native["id"]?.GetValue<string>() != sessionId || path is null || !Path.IsPathFullyQualified(path) || !Same(path, directory) || native["parentID"] is not null)
            throw new InvalidOperationException("Исходный чат больше не относится к этому worktree или стал дочерним.");
        var time = native["time"];
        if (time?["archived"] is not null || requireIdle && (time?["busy"]?.GetValue<double>() ?? 0) > (time?["idle"]?.GetValue<double>() ?? 0))
            throw new InvalidOperationException("Исходный чат занят или архивирован. Автоматического прерывания/разархивации нет.");
    }
    private static void Address(StoredCoordinatorChat row, string consumer, Guid project, string directory)
    { if (row.Consumer != consumer || row.ProjectId != project || !Same(row.Directory, directory)) throw new InvalidOperationException("Привязка координатора принадлежит другому потребителю/проекту/worktree."); }
    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string DecisionAddress(StoredCoordinatorChat row) => $"todograph:coordinator-attach:{row.RequestId:D}:{row.DecisionGeneration}";
    private static CoordinatorChat View(StoredCoordinatorChat row) => new(row.RequestId, row.OwnerId, row.ChatId, row.SessionId, row.Title, row.State, row.Error, row.DecisionId, row.DecisionUndelivered);
    private static SessionDbContext Database(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<SessionDbContext>();
    private static IUserChatContext Context(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUserChatContext>();
    private static IInboxChoiceRequests Inbox(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IInboxChoiceRequests>();
}
