using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed partial class ExternalChatSessions(IServiceScopeFactory scopes, IExternalSessionBackend backend, IHostApplicationLifetime lifetime, SessionCommandGate commandGate) : IExternalChatSessions, IAsyncDisposable
{
    private readonly ConcurrencyLimiter reads = new(new() { PermitLimit = 2, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    private readonly CancellationTokenSource stopping = new();
    private readonly object readSync = new();
    private readonly HashSet<Task> pendingReads = [];
    private Task? disposal;
    private bool closing;

    public Task<ExternalChatLinkLookup> FindExistingAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token)
    {
        lock (readSync)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            var read = FindExisting(consumer, projectId, directory, sessionId, token);
            pendingReads.Add(read);
            return Track(read);
        }
    }
    private async Task<ExternalChatLinkLookup> FindExisting(string consumer, Guid projectId, string directory, string sessionId, CancellationToken caller)
    {
        ValidateAddress(consumer, projectId, directory);
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 200 || !sessionId.StartsWith("ses_", StringComparison.Ordinal) ||
            sessionId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new ArgumentException("Нужен точный session ID.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) throw new InvalidOperationException("Чтение ссылок занято. Повторите чтение; новая ссылка не создавалась.");
        await using var scope = scopes.CreateAsyncScope();
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        await DemandDirect(scope, sessionId, token);
        var key = DirectoryKey(directory);
        var row = await Database(scope).ExternalChats.AsNoTracking().SingleOrDefaultAsync(
            item => item.Consumer == consumer && item.ProjectId == projectId && item.DirectoryKey == key && item.SessionId == sessionId, token);
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        return new(projectId, Normalize(directory), sessionId, row?.Id, DateTimeOffset.UtcNow);
    }

    public Task<ExternalChatPendingFacts> PendingFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token)
    {
        lock (readSync)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            var read = ReadPendingFacts(consumer, projectId, linkId, token);
            pendingReads.Add(read);
            return Track(read);
        }
    }
    private async Task<T> Track<T>(Task<T> read)
    {
        try { return await read; }
        finally { lock (readSync) pendingReads.Remove(read); }
    }
    public Task<ExternalChatWorkTurnFacts> WorkTurnFactsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token)
    {
        lock (readSync)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            var read = ReadWorkTurnFacts(consumer, projectId, linkId, token);
            pendingReads.Add(read);
            return Track(read);
        }
    }
    private async Task<ExternalChatWorkTurnFacts> ReadWorkTurnFacts(string consumer, Guid projectId, Guid linkId, CancellationToken caller)
    {
        var started = DateTimeOffset.UtcNow;
        ExternalChatWorkTurnFacts Unavailable(string code) => new(new(projectId, linkId, null, null, "Unknown", started, DateTimeOffset.UtcNow,
            ExternalPendingSource.Unavailable(code), ExternalPendingSource.Unavailable(code), ExternalPendingSource.Unavailable(code), false, null, code), ExternalTerminalBoundary.Unknown(code));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        try
        {
            using var lease = await reads.AcquireAsync(1, token);
            if (!lease.IsAcquired) return Unavailable("ReadQueueFull");
            await using var scope = scopes.CreateAsyncScope();
            var link = await FindLink(scope, consumer, projectId, linkId, token);
            var before = await backend.ReadPendingIdentityAsync(link.SessionId, token) ?? throw new KeyNotFoundException("Сессия не найдена. Привязка сохранена.");
            var directory = await ValidateSession(scope, consumer, projectId, before, link.SessionId, link.Directory, token);
            await Context(scope).DemandAsync(consumer, projectId, link.Directory, token);
            if (before["projectID"] is not JsonValue nativeProject || !nativeProject.TryGetValue<string>(out var nativeProjectId) || string.IsNullOrWhiteSpace(nativeProjectId))
                return Unavailable("NativeIdentityCoverageUnknown");
            var observed = await backend.WorkTurnFactsAsync(link.SessionId, token);
            var after = await backend.ReadPendingIdentityAsync(link.SessionId, token) ?? throw new KeyNotFoundException("Сессия недоступна после чтения. Факты не подтверждены.");
            var current = await ValidateSession(scope, consumer, projectId, after, link.SessionId, link.Directory, token);
            var fresh = await FindLink(scope, consumer, projectId, linkId, token);
            if (fresh.SessionId != link.SessionId || !Same(fresh.Directory, link.Directory) || !Same(current, directory) ||
                !JsonNode.DeepEquals(before["projectID"], after["projectID"]))
                throw new InvalidOperationException("Идентичность сессии изменилась во время чтения. Факты не подтверждены.");
            await Context(scope).DemandAsync(consumer, projectId, directory, token);
            var terminal = observed.Terminal;
            var state = NativeState(after);
            if (state != NativeState(before) || new[] { "busy", "idle", "updated" }.Any(key => !JsonNode.DeepEquals(before["time"]?[key], after["time"]?[key])))
            {
                state = "Unknown"; terminal = ExternalTerminalBoundary.Unknown("NativeMarkersChanged");
            }
            var sources = observed.Pending;
            var identityKnown = before["projectID"] is JsonValue project && project.TryGetValue<string>(out var value) && !string.IsNullOrWhiteSpace(value);
            token.ThrowIfCancellationRequested();
            var complete = identityKnown && state != "Unknown" && terminal.State == "Observed" &&
                new[] { sources.Questions, sources.Permissions, sources.QueuedInput }.All(source => source.State == "Observed" && source.Pending.HasValue && source.ObservedAt.HasValue);
            return new(new(projectId, linkId, link.SessionId, directory, state, started, DateTimeOffset.UtcNow,
                sources.Questions, sources.Permissions, sources.QueuedInput, complete,
                complete ? sources.Questions.Pending == true || sources.Permissions.Pending == true || sources.QueuedInput.Pending == true : null,
                complete ? "Observed" : "WorkTurnIncomplete"), terminal);
        }
        catch (OperationCanceledException) { return Unavailable(caller.IsCancellationRequested ? "Cancelled" : "ReadDeadlineOrStopping"); }
        catch (HttpRequestException) { return Unavailable("NativeUnavailable"); }
        catch (IOException) { return Unavailable("NativeUnavailable"); }
        catch (JsonException) { return Unavailable("NativeIdentityCoverageUnknown"); }
        catch (FormatException) { return Unavailable("NativeIdentityCoverageUnknown"); }
        catch (NotSupportedException) { return Unavailable("WorkTurnIdentityNotSupported"); }
        catch (InvalidOperationException) { throw new InvalidOperationException("WorkTurn scope или identity не подтверждены. Восстановите доступ к исходному проекту/worktree и перечитайте факты."); }
    }
    private async Task<ExternalChatPendingFacts> ReadPendingFacts(string consumer, Guid projectId, Guid linkId, CancellationToken caller)
    {
        var started = DateTimeOffset.UtcNow;
        ExternalChatPendingFacts Unavailable(string code) => new(projectId, linkId, null, null, "Unknown", started, DateTimeOffset.UtcNow,
            ExternalPendingSource.Unavailable(code), ExternalPendingSource.Unavailable(code), ExternalPendingSource.Unavailable(code), false, null, code);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        try
        {
            using var lease = await reads.AcquireAsync(1, token);
            if (!lease.IsAcquired) return Unavailable("ReadQueueFull");
            await using var scope = scopes.CreateAsyncScope();
            var link = await FindLink(scope, consumer, projectId, linkId, token);
            var before = await backend.ReadPendingIdentityAsync(link.SessionId, token) ?? throw new KeyNotFoundException("Сессия не найдена. Привязка сохранена.");
            var directory = await ValidateSession(scope, consumer, projectId, before, link.SessionId, link.Directory, token);
            await Context(scope).DemandAsync(consumer, projectId, link.Directory, token);
            var sources = await backend.PendingFactsAsync(link.SessionId, token);
            var after = await backend.ReadPendingIdentityAsync(link.SessionId, token) ?? throw new KeyNotFoundException("Сессия недоступна после чтения. Факты не подтверждены.");
            var current = await ValidateSession(scope, consumer, projectId, after, link.SessionId, link.Directory, token);
            var fresh = await FindLink(scope, consumer, projectId, linkId, token);
            if (fresh.SessionId != link.SessionId || !Same(fresh.Directory, link.Directory) || !Same(directory, current) ||
                !JsonNode.DeepEquals(before["projectID"], after["projectID"]))
                throw new InvalidOperationException("Идентичность сессии изменилась во время чтения. Перечитайте факты; продолжение не разрешено.");
            await Context(scope).DemandAsync(consumer, projectId, directory, token);
            var state = NativeState(after);
            if (state != NativeState(before) || !JsonNode.DeepEquals(before["time"]?["busy"], after["time"]?["busy"]) ||
                !JsonNode.DeepEquals(before["time"]?["idle"], after["time"]?["idle"])) state = "Unknown";
            var identityKnown = before["projectID"] is JsonValue project && project.TryGetValue<string>(out var projectIdValue) && !string.IsNullOrWhiteSpace(projectIdValue);
            token.ThrowIfCancellationRequested();
            var complete = identityKnown && state != "Unknown" && new[] { sources.Questions, sources.Permissions, sources.QueuedInput }
                .All(value => value.State == "Observed" && value.Pending.HasValue && value.ObservedAt.HasValue);
            return new(projectId, linkId, link.SessionId, directory, state, started, DateTimeOffset.UtcNow,
                sources.Questions, sources.Permissions, sources.QueuedInput, complete,
                complete ? sources.Questions.Pending == true || sources.Permissions.Pending == true || sources.QueuedInput.Pending == true : null,
                complete ? "Observed" : "SourcesIncomplete");
        }
        catch (OperationCanceledException) { return Unavailable(caller.IsCancellationRequested ? "Cancelled" : "ReadDeadlineOrStopping"); }
        catch (HttpRequestException) { return Unavailable("NativeUnavailable"); }
        catch (IOException) { return Unavailable("NativeUnavailable"); }
        catch (JsonException) { return Unavailable("NativeIdentityCoverageUnknown"); }
        catch (FormatException) { return Unavailable("NativeIdentityCoverageUnknown"); }
        catch (NotSupportedException) { return Unavailable("PendingIdentityNotSupported"); }
    }
    private static string NativeState(JsonObject session)
    {
        static double? Number(JsonNode? value) => value is JsonValue scalar && scalar.GetValueKind() == JsonValueKind.Number &&
            double.TryParse(scalar.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) && number >= 0 ? number : null;
        var time = session["time"] as JsonObject;
        if (time is null) return "Unknown";
        if (time["archived"] is not null) return Number(time["archived"]) is not null ? "Archived" : "Unknown";
        var busy = Number(time["busy"]); var idle = Number(time["idle"]);
        if (time["busy"] is not null && busy is null || time["idle"] is not null && idle is null) return "Unknown";
        if (busy is not null && busy > (idle ?? -1)) return "Running";
        return idle is not null && (busy is null || idle >= busy) ? "Idle" : "Unknown";
    }
    public ValueTask DisposeAsync()
    {
        lock (readSync)
        {
            closing = true;
            return new(disposal ??= DrainReads());
        }
    }
    private async Task DrainReads()
    {
        stopping.Cancel();
        // Snapshot under the same lock as admission. Await real I/O completion before disposing the limiter.
        var tasks = pendingReads.ToArray();
        try { await Task.WhenAll(tasks); }
        finally { reads.Dispose(); continuationCommands.Dispose(); stopping.Dispose(); }
    }
    // Only durable command transitions are serialized. History/preview/permissions remain independent.
    private SemaphoreSlim commands => commandGate.Gate;
    public async Task<ExternalChatPreview> PreviewAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token)
    {
        ValidateAddress(consumer, projectId, directory);
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 200 || !sessionId.StartsWith("ses_", StringComparison.Ordinal) ||
            sessionId.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            throw new ArgumentException("Укажите session ID вида ses_… из OpenCode, а не ссылку или внутренний ChatId TodoGraph.");
        await using var scope = scopes.CreateAsyncScope();
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        var session = await backend.ReadAsync(sessionId, token) ?? throw new KeyNotFoundException("Сессия не найдена в подключённом OpenCode. Проверьте ID и подключение; новая сессия не создавалась.");
        var nativeDirectory = await ValidateSession(scope, consumer, projectId, session, sessionId, directory, token);
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        var model = session["model"];
        var busy = session["time"]?["busy"]?.GetValue<double>(); var idle = session["time"]?["idle"]?.GetValue<double>();
        return new(sessionId, session["title"]?.GetValue<string>() ?? sessionId, Normalize(directory),
            model is null ? null : model["providerID"]?.GetValue<string>() + "/" + model["id"]?.GetValue<string>(),
            session["time"]?["archived"] is not null ? "Archived" : busy is not null && busy > (idle ?? 0) ? "Running" : "Idle") { NativeDirectory = nativeDirectory };
    }
    public async Task<ExternalChatLink> AttachAsync(string consumer, Guid projectId, string directory, string sessionId, CancellationToken token)
    {
        var preview = await PreviewAsync(consumer, projectId, directory, sessionId, token);
        await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
        var key = DirectoryKey(directory);
        var existing = await db.ExternalChats.AsNoTracking().SingleOrDefaultAsync(row => row.Consumer == consumer && row.ProjectId == projectId && row.DirectoryKey == key && row.SessionId == sessionId, token);
        if (existing is not null) return new(existing.Id, projectId, preview, DateTimeOffset.UtcNow);
        await Context(scope).DemandAsync(consumer, projectId, directory, token);
        var link = new StoredExternalChat { Id = Guid.NewGuid(), Consumer = consumer, ProjectId = projectId, Directory = Normalize(directory), DirectoryKey = key, SessionId = sessionId };
        db.ExternalChats.Add(link);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            existing = await db.ExternalChats.AsNoTracking().SingleOrDefaultAsync(row => row.Consumer == consumer && row.ProjectId == projectId && row.DirectoryKey == key && row.SessionId == sessionId, token);
            if (existing is null) throw;
            link = existing;
        }
        return new(link.Id, projectId, preview, DateTimeOffset.UtcNow);
    }
    public async Task<ExternalChatLink> ReadAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        return new(link.Id, projectId, await PreviewAsync(consumer, projectId, link.Directory, link.SessionId, token), DateTimeOffset.UtcNow);
    }
    public async Task<ExternalChatMessages> MessagesAsync(string consumer, Guid projectId, Guid linkId, string? cursor, CancellationToken token)
    {
        if (cursor?.Length > 2048) throw new ArgumentException("Cursor превышает 2048 символов.");
        var link = await ReadAsync(consumer, projectId, linkId, token);
        var page = await backend.MessagesAsync(link.Session.SessionId, cursor, token);
        return new(linkId, page["data"]!.DeepClone().AsArray(), page["cursor"]?["next"]?.GetValue<string>(), DateTimeOffset.UtcNow);
    }
    public async Task<ExternalChatSend> SendAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, string text, CancellationToken token)
    {
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(text) || text.Length > 8000) throw new ArgumentException("Нужны RequestId и сообщение длиной 1–8000 символов.");
        await commands.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
            var link = await FindLink(scope, consumer, projectId, linkId, token);
            await DemandDirect(scope, link.SessionId, token);
            await DemandContinuationFenceAsync(link.SessionId, true, token);
            if (await db.ExternalContinuations.AnyAsync(item => item.RequestId == requestId, token)) throw new InvalidOperationException("RequestId принадлежит условному продолжению, а не прежней отправке.");
            var row = await db.ExternalChatSends.SingleOrDefaultAsync(item => item.RequestId == requestId, token);
            if (row is not null && (row.LinkId != linkId || row.Text != text)) throw new InvalidOperationException("RequestId закреплён за другим сообщением. Исходный ввод не изменён.");
            if (row is null)
            {
                if (await db.ExternalChatSends.AnyAsync(item => item.LinkId == linkId && (item.State == "Recorded" || item.State == "Submitting" || item.State == "Waiting"), token))
                    throw new InvalidOperationException("Для этого чата есть неподтверждённая отправка. Проверьте исходный запрос; новый не создаётся.");
                row = new() { RequestId = requestId, LinkId = linkId, Text = text }; db.ExternalChatSends.Add(row); await db.SaveChangesAsync(token);
            }
            // Once journalled, HTTP navigation/cancellation must not erase the native delivery fence.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25));
            return await Advance(scope, link, row, true, deadline.Token);
        }
        finally { commands.Release(); }
    }
    public async Task<ExternalChatSend?> CheckAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token)
    {
        await commands.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
            var row = await Database(scope).ExternalChatSends.SingleOrDefaultAsync(item => item.RequestId == requestId && item.LinkId == linkId, token);
            return row is null ? null : await Advance(scope, link, row, false, token);
        }
        finally { commands.Release(); }
    }
    public async Task<ExternalChatSend> DecideAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, long decisionId, string option, CancellationToken token)
    {
        if (option is not ("retry" or "defer" or "cancel")) throw new ArgumentException("Неизвестный ответ.");
        await commands.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
            var row = await Database(scope).ExternalChatSends.SingleOrDefaultAsync(item => item.RequestId == requestId && item.LinkId == linkId, token) ?? throw new KeyNotFoundException("Отправка не найдена.");
            if (row.State != "Waiting" || row.DecisionId != decisionId) throw new InvalidOperationException("Обращение уже неактуально. Проверьте исходную отправку.");
            await DemandContinuationFenceAsync(link.SessionId, true, token);
            var reply = await Inbox(scope).ReplyAsync(decisionId, option, token);
            if (reply.Id != decisionId || reply.ExternalId != Address(row) || reply.Reply?.OptionId != option) throw new InvalidOperationException("AInbox не подтвердил адресный ответ.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25));
            return await Advance(scope, link, row, false, deadline.Token);
        }
        finally { commands.Release(); }
    }
    public async Task<IReadOnlyList<InboxNativePermission>> PermissionsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token)
    {
        var link = await ReadAsync(consumer, projectId, linkId, token);
        await using var scope = scopes.CreateAsyncScope();
        return await NativePermissions(scope).ListAsync(link.Session.SessionId, token);
    }
    public async Task<InboxNativePermission> ReplyPermissionAsync(string consumer, Guid projectId, Guid linkId, long id, string decision, CancellationToken token)
    {
        if (id <= 0 || decision is not ("once" or "reject" or "reconcile")) throw new ArgumentException("Выберите адресное разрешение один раз, отказ или сверку.");
        var link = await ReadAsync(consumer, projectId, linkId, token);
        await using var scope = scopes.CreateAsyncScope();
        var requests = await NativePermissions(scope).ListAsync(link.Session.SessionId, token);
        if (decision == "once") await DemandDirect(scope, link.Session.SessionId, token);
        if (!requests.Any(item => item.Id == id && item.SessionId == link.Session.SessionId)) throw new KeyNotFoundException("Запрос разрешения не относится к этому чату.");
        if (decision == "once") await DemandExecution(scope, consumer, projectId, link.Session, token);
        await Context(scope).DemandAsync(consumer, projectId, link.Session.Directory, token);
        return await NativePermissions(scope).ReplyAsync(link.Session.SessionId, id, decision, token);
    }
    private async Task<ExternalChatSend> Advance(AsyncServiceScope scope, StoredExternalChat link, StoredExternalChatSend row, bool submit, CancellationToken token)
    {
        var db = Database(scope);
        // Outside legacy recovery/AInbox catch: conditional uncertainty is NOT a retry-choice workflow.
        await DemandContinuationFenceAsync(link.SessionId, true, token);
        if (row.State == "Sent") { await CloseDecision(scope, row, token); return View(row); }
        if (row.State is "Deferred" or "Cancelled") return View(row);
        try
        {
            await DemandDirect(scope, link.SessionId, token);
            if (row.State == "Waiting" && row.DecisionId is { } id)
            {
                var decision = (await Inbox(scope).ListAsync(null, token)).SingleOrDefault(item => item.Id == id && item.ExternalId == Address(row));
                if (decision?.Status is "answered" or "applied" && decision.Reply?.OptionId is "retry" or "defer" or "cancel")
                {
                    var choice = decision.Reply.OptionId;
                    await Inbox(scope).ResolveAsync(id, choice, "applied", "Решение принято для исходной отправки; права и session ID не изменяются.", token);
                    row.State = choice switch { "retry" => "Recorded", "defer" => "Deferred", _ => "Cancelled" };
                    row.DecisionUndelivered = false; await db.SaveChangesAsync(token); submit = choice == "retry";
                    if (!submit) return View(row);
                }
            }
            if (row.State is "Submitting" or "Waiting")
            {
                await PreviewAsync(link.Consumer, link.ProjectId, link.Directory, link.SessionId, token);
                if (await backend.AdmittedAsync(link.SessionId, MessageId(row), row.Text, token))
                {
                    row.State = "Sent"; row.Error = null; await db.SaveChangesAsync(token); await CloseDecision(scope, row, token); return View(row);
                }
            }
            if (row.State == "Waiting") { await Deliver(scope, link, row, token); return View(row); }
            if (row.State == "Recorded" && submit)
            {
                var preview = await PreviewAsync(link.Consumer, link.ProjectId, link.Directory, link.SessionId, token);
                if (preview.State == "Archived") throw new InvalidOperationException("Сессия архивная. Восстановите её в OpenCode и подтвердите повтор; автоматически архив не снимается.");
                await DemandExecution(scope, link.Consumer, link.ProjectId, preview, token);
                row.State = "Submitting"; await db.SaveChangesAsync(token);
                await backend.SendAsync(link.SessionId, MessageId(row), row.Text, token);
                row.State = "Sent"; row.Error = null; await db.SaveChangesAsync(token); await CloseDecision(scope, row, token); return View(row);
            }
            throw new InvalidOperationException("Отправка не подтверждена. Проверьте исходный запрос либо явно разрешите повтор с тем же message ID; новая сессия не создаётся.");
        }
        catch (Exception error) when (Recoverable(error) && !lifetime.ApplicationStopping.IsCancellationRequested)
        {
            var wasWaiting = row.State == "Waiting";
            row.State = "Waiting"; row.Error = error is ArgumentException or InvalidOperationException or KeyNotFoundException ? error.Message : "OpenCode или AInbox недоступны. Исходный RequestId сохранён; восстановите подключение и проверьте отправку.";
            if (!wasWaiting) { row.DecisionGeneration++; row.DecisionId = null; row.DecisionUndelivered = true; }
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await db.SaveChangesAsync(persist.Token);
            await Deliver(scope, link, row, persist.Token); return View(row);
        }
    }
    private static async Task Deliver(AsyncServiceScope scope, StoredExternalChat link, StoredExternalChatSend row, CancellationToken token)
    {
        if (row.DecisionId is not null && !row.DecisionUndelivered) return;
        try
        {
            var request = await Inbox(scope).PublishAsync(new(Address(row), "Отправка в чат OpenCode ожидает решения",
                $"Проект {link.ProjectId}, открытый worktree {link.Directory}, сессия {link.SessionId}. {row.Error}\nПредлагается проверить условия и повторить только исходное сообщение с прежним ID, отложить или отменить дальнейшие попытки. Перед отправкой проверяются открытый worktree и каталог самой сессии; подключение не переносит её и не ограничивает каталоги команд агента. Повтор может запустить агента с существующими правами сессии. Отмена не отзывает уже доставленное сообщение и не останавливает агента.", link.SessionId,
                [new("retry", "Проверить и повторить", "Тот же message ID и текст, без расширения прав."), new("defer", "Отложить", "Не повторять отправку."), new("cancel", "Отменить повтор", "Не отзывает уже доставленное сообщение.")]), token);
            if (request.ExternalId != Address(row)) throw new InvalidOperationException("AInbox вернул другой адрес.");
            row.DecisionId = request.Id; row.DecisionUndelivered = false;
        }
        catch (Exception error) when (Recoverable(error)) { row.DecisionUndelivered = true; }
        await Database(scope).SaveChangesAsync(token);
    }
    private static async Task CloseDecision(AsyncServiceScope scope, StoredExternalChatSend row, CancellationToken token)
    {
        if (row.DecisionId is not { } id) return;
        try
        {
            var decision = (await Inbox(scope).ListAsync(null, token)).SingleOrDefault(item => item.Id == id && item.ExternalId == Address(row));
            if (decision is null) throw new InvalidOperationException("Не подтверждён адрес прежнего обращения.");
            if (decision.Status == "pending") await Inbox(scope).CancelAsync(id, token);
            else if (decision.Status is "answered" or "applied" && decision.Reply is { } reply)
                await Inbox(scope).ResolveAsync(id, reply.OptionId, "applied", "Доставка исходного сообщения подтверждена; новый prompt не отправлен.", token);
            row.DecisionId = null; row.DecisionUndelivered = false;
        }
        catch (Exception error) when (Recoverable(error)) { row.DecisionUndelivered = true; }
        await Database(scope).SaveChangesAsync(token);
    }
    private static async Task<string> ValidateSession(AsyncServiceScope scope, string consumer, Guid projectId, JsonObject session, string sessionId, string directory, CancellationToken token)
    {
        var nativeDirectory = session["location"]?["directory"]?.GetValue<string>();
        if (session["id"]?.GetValue<string>() != sessionId || string.IsNullOrWhiteSpace(nativeDirectory) || !Path.IsPathFullyQualified(nativeDirectory))
            throw new InvalidOperationException("OpenCode не подтвердил ID и абсолютный каталог сессии. Подключение не выполнено.");
        var metadata = session["metadata"];
        var registered = await Database(scope).Chats.AnyAsync(item => item.OpenCodeSessionId == sessionId, token);
        if (session["parentID"] is not null ||
            (registered || metadata?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph") && metadata?["todograph"]?["purpose"]?.GetValue<string>() != "user-session")
            throw new InvalidOperationException("Это служебный или дочерний чат агента. Его нельзя подменять пользовательским вводом; используйте штатные действия владельца.");
        if (!Same(nativeDirectory, directory))
        {
            try { await Context(scope).DemandAsync(consumer, projectId, nativeDirectory, token); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or KeyNotFoundException)
            { throw new InvalidOperationException($"Каталог сессии OpenCode «{nativeDirectory}» не подтверждён как доступный worktree выбранного проекта. Выберите соответствующий проект или восстановите доступ. Подключение не переносит сессию. {error.Message}", error); }
        }
        return Normalize(nativeDirectory);
    }
    private async Task DemandExecution(AsyncServiceScope scope, string consumer, Guid projectId, ExternalChatPreview preview, CancellationToken token)
    {
        var nativeDirectory = preview.NativeDirectory ?? throw new InvalidOperationException("Каталог исходной сессии не подтверждён; выполнение не разрешено.");
        var admission = scope.ServiceProvider.GetRequiredService<IPluginProjectContext>();
        await admission.DemandIdleAsync(projectId, preview.Directory, token);
        if (!Same(preview.Directory, nativeDirectory)) await admission.DemandIdleAsync(projectId, nativeDirectory, token);
        // Re-read after admission: an external client may have moved the session
        // or changed project availability while the idle checks were in flight.
        var current = await PreviewAsync(consumer, projectId, preview.Directory, preview.SessionId, token);
        if (!Same(current.NativeDirectory ?? "", nativeDirectory))
            throw new InvalidOperationException("Каталог сессии изменился во время проверки отправки. Перечитайте сведения и подтвердите повтор исходного сообщения; сессия автоматически не переносится.");
        if (current.State == "Archived") throw new InvalidOperationException("Сессия архивная. Восстановите её в OpenCode и подтвердите повтор; автоматически архив не снимается.");
    }
    private static async Task<StoredExternalChat> FindLink(AsyncServiceScope scope, string consumer, Guid projectId, Guid id, CancellationToken token)
    {
        var link = await Database(scope).ExternalChats.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id && item.Consumer == consumer && item.ProjectId == projectId, token)
            ?? throw new KeyNotFoundException("Привязка чата не найдена в этом проекте.");
        await Context(scope).DemandAsync(consumer, projectId, link.Directory, token); return link;
    }
    private static void ValidateAddress(string consumer, Guid project, string directory)
    {
        if (string.IsNullOrWhiteSpace(consumer) || consumer.Length > 64 || project == Guid.Empty || string.IsNullOrWhiteSpace(directory) || directory.Length > 4096 || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("Нужны потребитель, проект и абсолютный каталог worktree.");
    }
    private static async Task DemandDirect(AsyncServiceScope scope, string sessionId, CancellationToken token)
    {
        if (await Database(scope).CoordinatorChats.AnyAsync(item => item.SessionId == sessionId, token))
            throw new InvalidOperationException("Эта сессия переводится или уже переведена в чат координатора. Используйте единый чат разработки; прямой prompt и выдача инструментальных прав через прежний режим запрещены.");
    }
    private static string Normalize(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    private static string DirectoryKey(string directory) => OperatingSystem.IsWindows() ? Normalize(directory).ToUpperInvariant() : Normalize(directory);
    private static bool Same(string a, string b) => Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b) && DirectoryKey(a) == DirectoryKey(b);
    private static string MessageId(StoredExternalChatSend row) => "msg_tg_external_" + row.RequestId.ToString("N");
    private static string Address(StoredExternalChatSend row) => $"todograph:external-chat-send:{row.RequestId:D}:{row.DecisionGeneration}";
    private static ExternalChatSend View(StoredExternalChatSend row) => new(row.RequestId, row.LinkId, row.Text, row.State, row.Error, row.DecisionId, row.DecisionUndelivered);
    private static bool Recoverable(Exception error) => error is HttpRequestException or IOException or InvalidOperationException or ArgumentException or KeyNotFoundException or JsonException or OperationCanceledException;
    private static SessionDbContext Database(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<SessionDbContext>();
    private static IUserChatContext Context(AsyncServiceScope scope) => scope.ServiceProvider.GetService<IUserChatContext>() ?? throw new InvalidOperationException("Host не предоставляет проверку проекта/worktree. Требуется штатное обновление host, прямого native fallback нет.");
    private static IInboxChoiceRequests Inbox(AsyncServiceScope scope) => scope.ServiceProvider.GetService<IInboxChoiceRequests>() ?? throw new InvalidOperationException("AInbox не подключён; обращение не доставлено. Восстановите подключение и проверьте исходную отправку.");
    private static IInboxNativePermissions NativePermissions(AsyncServiceScope scope) => scope.ServiceProvider.GetService<IInboxNativePermissions>() ?? throw new InvalidOperationException("AInbox permissions недоступны. Восстановите штатное подключение; прямого native ответа нет.");
}
