using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed class UserChatSessions(IServiceScopeFactory scopes, ChatSessions chats, IChatModelCatalog models,
    IHostApplicationLifetime lifetime) : IUserChatSessions
{
    // Only native creation/decision application is serialized. Options, reads, navigation and model loading remain independent.
    private readonly SemaphoreSlim execution = new(1, 1);
    private int pumpOffset;
    public async Task<IReadOnlyList<UserChatProject>> ProjectsAsync(string consumer, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Context(scope).ProjectsAsync(consumer, token);
    }
    public async Task<IReadOnlyList<UserChatDirectory>> DirectoriesAsync(string consumer, Guid projectId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Context(scope).DirectoriesAsync(consumer, projectId, token);
    }
    public async Task<IReadOnlyList<UserChatModel>> ModelsAsync(string consumer, Guid projectId, string directory, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        return await models.ReadAsync(directory, token);
    }
    public async Task<UserChatCreation> CreateAsync(string consumer, CreateUserChatRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(consumer) || consumer.Length > 64 ||
            string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 240 || string.IsNullOrWhiteSpace(request.Directory) ||
            !Path.IsPathFullyQualified(request.Directory) || request.Directory.Length > 4096 || string.IsNullOrWhiteSpace(request.Model) ||
            request.Model.Length > 250 || request.Model.IndexOf('/') is var split && (split < 1 || split == request.Model.Length - 1) || request.Variant?.Length > 100)
            throw new ArgumentException("Проверьте название (1–240), проект, абсолютный каталог и выбранную модель.");
        var row = new StoredUserChatCreation { RequestId = request.RequestId, Consumer = consumer, ProjectId = request.ProjectId,
            Title = request.Title.Trim(), Directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Directory)), Model = request.Model,
            Variant = string.IsNullOrWhiteSpace(request.Variant) ? null : request.Variant, NativeId = "ses_tg_user_" + Guid.NewGuid().ToString("N") };
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = Database(scope);
            var existing = await db.UserChatCreations.AsNoTracking().SingleOrDefaultAsync(item => item.RequestId == request.RequestId, token);
            if (existing is null)
            {
                db.UserChatCreations.Add(row);
                try { await db.SaveChangesAsync(token); }
                catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
                {
                    existing = await db.UserChatCreations.AsNoTracking().SingleAsync(item => item.RequestId == request.RequestId, token);
                }
            }
            if (existing is not null && (existing.Consumer != row.Consumer || existing.ProjectId != row.ProjectId || existing.Title != row.Title ||
                !Same(existing.Directory, row.Directory) || existing.Model != row.Model || existing.Variant != row.Variant))
                throw new InvalidOperationException("RequestId уже закреплён за другим вводом. Исходный запрос не изменён.");
        }
        // Once intent is durable, leaving the page/cancelling HTTP must not lose its native ID or restart it under a new ID.
        return await AdvanceAsync(consumer, request.ProjectId, request.RequestId, lifetime.ApplicationStopping);
    }
    public async Task<UserChatCreation?> ReadAsync(string consumer, Guid projectId, Guid requestId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await Database(scope).UserChatCreations.AsNoTracking().SingleOrDefaultAsync(item => item.RequestId == requestId && item.Consumer == consumer && item.ProjectId == projectId, token);
        return row is null ? null : View(row);
    }
    public Task<UserChatCreation> CheckAsync(string consumer, Guid projectId, Guid requestId, CancellationToken token) => AdvanceAsync(consumer, projectId, requestId, token);
    public async Task<UserChatCreation> DecideAsync(string consumer, Guid projectId, Guid requestId, long decisionId, string option, CancellationToken token)
    {
        if (option is not ("retry" or "defer" or "cancel")) throw new ArgumentException("Неизвестный вариант решения.");
        await execution.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
            var row = await Find(db, consumer, projectId, requestId, token);
            if (row.State != "Waiting" || row.DecisionId is not { } id || id != decisionId) throw new InvalidOperationException("Адрес решения устарел или обращение не доставлено. Проверьте исходный запрос; другое обращение не изменяется.");
            var reply = await Inbox(scope).ReplyAsync(id, option, token);
            if (reply.Id != id || reply.ExternalId != Address(row) || reply.Reply?.OptionId != option) throw new InvalidOperationException("AInbox не подтвердил адресный ответ.");
        }
        finally { execution.Release(); }
        return await AdvanceAsync(consumer, projectId, requestId, lifetime.ApplicationStopping);
    }
    internal async Task PumpAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var pending = await Database(scope).UserChatCreations.AsNoTracking().Where(row => row.State == "Pending" || row.State == "Waiting" || row.DecisionId != null && !row.DecisionResolved)
            .OrderBy(row => row.RequestId).Skip(pumpOffset).Take(20).ToArrayAsync(token);
        pumpOffset = pending.Length < 20 ? 0 : pumpOffset + pending.Length;
        foreach (var row in pending) await AdvanceAsync(row.Consumer, row.ProjectId, row.RequestId, token);
    }
    private async Task<UserChatCreation> AdvanceAsync(string consumer, Guid project, Guid request, CancellationToken token)
    {
        await execution.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
            var row = await Find(db, consumer, project, request, token);
            if (row.State == "Waiting" && row.DecisionId is { } decision)
            {
                try
                {
                    // Include applied receipts: a crash/lost resolve response can precede our local save.
                    // Repeating the identical receipt is idempotent; a different address/status is never authority.
                    var reply = (await Inbox(scope).ListAsync(null, token)).SingleOrDefault(item => item.Id == decision && item.ExternalId == Address(row));
                    if (row.DecisionUndelivered) { row.DecisionUndelivered = false; await db.SaveChangesAsync(token); }
                    if (reply?.Status is not ("answered" or "applied") || reply.Reply?.OptionId is not ("retry" or "defer" or "cancel")) return View(row);
                    var choice = reply.Reply.OptionId;
                    await Inbox(scope).ResolveAsync(decision, choice, "applied", choice == "retry" ? "Принят повтор исходного create с тем же ID. Предусловия будут проверены заново." : "Создание отложено/отменено; новые native create не отправляются.", token);
                    row.DecisionResolved = true;
                    row.State = choice switch { "retry" => "Pending", "defer" => "Deferred", _ => "Cancelled" };
                    await db.SaveChangesAsync(token);
                }
                catch (Exception error) when (Recoverable(error, token)) { row.DecisionUndelivered = true; await db.SaveChangesAsync(token); return View(row); }
            }
            if (row.State == "Waiting") { await DeliverAsync(scope, db, row, token); return View(row); }
            if (row.State != "Pending") return View(row);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var context = Context(scope);
                await context.DemandAsync(consumer, project, row.Directory, deadline.Token);
                var catalog = await models.ReadAsync(row.Directory, deadline.Token);
                var model = catalog.SingleOrDefault(item => item.Id == row.Model);
                if (model is null || row.Variant is not null && !model.Variants.Contains(row.Variant, StringComparer.Ordinal))
                    throw new InvalidOperationException("Выбранная модель/режим недоступны. Восстановите их либо отмените запрос и выберите другую модель; автоматической подмены нет.");
                var slash = row.Model.IndexOf('/');
                var modelRef = new JsonObject { ["providerID"] = row.Model[..slash], ["id"] = row.Model[(slash + 1)..] };
                if (row.Variant is not null) modelRef["variant"] = row.Variant;
                var payload = new JsonObject { ["id"] = row.NativeId, ["title"] = row.Title,
                    ["location"] = new JsonObject { ["directory"] = row.Directory }, ["model"] = modelRef,
                    ["metadata"] = new JsonObject { ["todograph"] = new JsonObject { ["purpose"] = "user-session", ["createRequestId"] = row.RequestId.ToString("D"), ["projectId"] = row.ProjectId.ToString("D"), ["consumer"] = row.Consumer } } };
                // No permissions override: the user explicitly chose native project/agent rules, never blanket allow.
                await context.DemandAsync(consumer, project, row.Directory, deadline.Token);
                var created = await chats.CreateUserTrackedAsync(payload, session => Validate(row, session), deadline.Token);
                row.ChatId = created.ChatId; row.State = "Completed"; row.Error = null; row.DecisionUndelivered = false;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await db.SaveChangesAsync(persist.Token);
            }
            catch (Exception error) when (Recoverable(error, token))
            {
                row.State = "Waiting"; row.Error = error is KeyNotFoundException ? "Проект или рабочая копия больше не найдены. Восстановите регистрацию либо отмените повтор исходного запроса."
                    : error is ArgumentException or InvalidOperationException ? error.Message : "OpenCode или зависимость недоступны. Исходный ID сохранён; повтор не создаст второй чат.";
                row.DecisionGeneration++; row.DecisionId = null; row.DecisionResolved = false; row.DecisionUndelivered = true;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await db.SaveChangesAsync(persist.Token);
                await DeliverAsync(scope, db, row, persist.Token);
            }
            return View(row);
        }
        finally { execution.Release(); }
    }
    private static async Task DeliverAsync(AsyncServiceScope scope, SessionDbContext db, StoredUserChatCreation row, CancellationToken token)
    {
        if (row.DecisionId is not null && !row.DecisionUndelivered) return;
        try
        {
            var decision = await Inbox(scope).PublishAsync(new(Address(row), "Создание сессии ожидает решения",
                $"Сессия «{row.Title}», проект {row.ProjectId}, каталог {row.Directory}, модель {row.Model}. {row.Error}\nВосстановите требуемую настройку/подключение и выберите повтор исходного запроса, отложите или отмените. Права и модель не расширяются. После сетевого сбоя сессия уже могла быть создана: повтор использует тот же ID, отмена не удаляет возможную сессию.", null,
                [new("retry", "Повторить исходный запрос", "Проверить актуальные предусловия; не создавать новый ID."), new("defer", "Отложить", "Не выполнять дальнейшие create."), new("cancel", "Отменить", "Не повторять создание; возможный уже созданный чат не удаляется.")]), token);
            if (decision.ExternalId != Address(row)) throw new InvalidOperationException("AInbox вернул другой адрес обращения.");
            row.DecisionId = decision.Id; row.DecisionUndelivered = false;
        }
        catch (Exception error) when (Recoverable(error, token)) { row.DecisionUndelivered = true; }
        await db.SaveChangesAsync(token);
    }
    private static void Validate(StoredUserChatCreation row, JsonObject session)
    {
        var metadata = session["metadata"]?["todograph"];
        if (session["id"]?.GetValue<string>() != row.NativeId || metadata?["purpose"]?.GetValue<string>() != "user-session" ||
            metadata?["createRequestId"]?.GetValue<string>() != row.RequestId.ToString("D") || metadata?["projectId"]?.GetValue<string>() != row.ProjectId.ToString("D") ||
            metadata?["consumer"]?.GetValue<string>() != row.Consumer || session["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() != "todograph" ||
            !Same(session["location"]?["directory"]?.GetValue<string>() ?? "", row.Directory) || session["title"]?.GetValue<string>() != row.Title ||
            session["model"]?["providerID"]?.GetValue<string>() + "/" + session["model"]?["id"]?.GetValue<string>() != row.Model ||
            row.Variant is not null && session["model"]?["variant"]?.GetValue<string>() != row.Variant)
            throw new InvalidOperationException("Native create вернул другую сессию/настройки. Чужой чат не присваивается; проверьте исходный запрос.");
    }
    private static bool Same(string a, string b) => Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b) && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool Recoverable(Exception error, CancellationToken token) => !token.IsCancellationRequested && error is HttpRequestException or IOException or InvalidOperationException or ArgumentException or KeyNotFoundException or JsonException or OperationCanceledException;
    private static IUserChatContext Context(AsyncServiceScope scope) => scope.ServiceProvider.GetService<IUserChatContext>() ?? throw new InvalidOperationException("Host не предоставляет проверку проекта/worktree для пользовательских сессий. Требуется поддерживаемый host, прямого native fallback нет.");
    private static IInboxChoiceRequests Inbox(AsyncServiceScope scope) => scope.ServiceProvider.GetService<IInboxChoiceRequests>() ?? throw new InvalidOperationException("AInbox не подключён; обращение не отправлено.");
    private static SessionDbContext Database(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<SessionDbContext>();
    private static async Task<StoredUserChatCreation> Find(SessionDbContext db, string consumer, Guid project, Guid request, CancellationToken token) =>
        await db.UserChatCreations.SingleOrDefaultAsync(row => row.RequestId == request && row.Consumer == consumer && row.ProjectId == project, token)
            ?? throw new KeyNotFoundException("Исходный запрос создания не найден.");
    private static string Address(StoredUserChatCreation row) => $"todograph:user-chat-create:{row.RequestId:D}:{row.DecisionGeneration}";
    private static UserChatCreation View(StoredUserChatCreation row) => new(row.RequestId, row.ProjectId, row.State, row.Title, row.Directory, row.Model, row.Variant,
        row.ChatId is { } id ? new(id, row.Title, row.Directory) : null, row.Error, row.DecisionId, row.DecisionUndelivered);
}

internal sealed class UserChatCreationWorker(UserChatSessions sessions, ILogger<UserChatCreationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await sessions.PumpAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("User chat creation recovery failed ({FailureType}); durable requests retained.", error.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
