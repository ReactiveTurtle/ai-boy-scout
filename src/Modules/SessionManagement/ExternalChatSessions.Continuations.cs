using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed partial class ExternalChatSessions
{
    // One active first-submit pipeline, finite FIFO waiters. Common command gate additionally fences legacy/adoption.
    // This is a conservative resource bound, not a measured native capacity or native compare-and-send lease.
    private readonly ConcurrencyLimiter continuationCommands = new(new() { PermitLimit = 1, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    private const string ContinuationVersion = "external-chat-conditional-continuation-v1";
    private static readonly string[] WitnessSources = ["PromptAck", "MessageGet", "InboxGet"];
    private static readonly string[] JournalCodes = ["Recorded", "Submitting", "ExactOriginalAccepted", "BoundaryAlreadyReserved", "ReadQueueFull", "NativeIdentityUnknown", "NativeProjectUnknown", "NativeProjectChanged", "NativeDirectoryChanged", "ExpectedBoundaryNotClear", "ObservationExpired", "NativeIdentityChanged", "ContinuationNotSupported", "PreSubmitUnconfirmed", "NativeAcceptanceUnknown", "JournalFinalizationUnknown"];

    public Task<ExternalContinuationReceipt> SubmitContinuationAsync(string consumer, Guid projectId, Guid linkId, ExternalContinuationRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateContinuationAddress(consumer, projectId, linkId, request.RequestId);
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000 || !BoundaryId(request.ExpectedIdleId) || !BoundaryId(request.ExpectedAssistantId) || request.ExpectedIdleId == request.ExpectedAssistantId)
            throw new ArgumentException("Нужны текст 1–8000 символов и два различных ограниченных message ID ожидаемой границы.");
        return TrackContinuation(() => SubmitContinuation(consumer, projectId, linkId, request, token));
    }
    public Task<ExternalContinuationReceipt> ObserveContinuationAsync(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken token)
    {
        ValidateContinuationAddress(consumer, projectId, linkId, requestId);
        return TrackContinuation(() => ObserveContinuation(consumer, projectId, linkId, requestId, token));
    }
    private Task<T> TrackContinuation<T>(Func<Task<T>> action)
    {
        lock (readSync)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            var task = action(); pendingReads.Add(task); return Track(task);
        }
    }
    private static void ValidateContinuationAddress(string consumer, Guid project, Guid link, Guid request)
    {
        if (string.IsNullOrWhiteSpace(consumer) || consumer.Length > 64 || project == Guid.Empty || link == Guid.Empty || request == Guid.Empty)
            throw new ArgumentException("Нужны потребитель, проект, существующая привязка и RequestId.");
    }
    private static bool BoundaryId(string? value) => value is { Length: > 4 and <= 200 } && value.StartsWith("msg_", StringComparison.Ordinal) && !value.Any(char.IsControl);
    private static string Fingerprint(StoredExternalContinuation row) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] {
        row.Version, row.Consumer, row.ProjectId.ToString("D"), row.LinkId.ToString("D"), row.SessionId, row.Directory,
        row.RequestId.ToString("D"), row.NativeMessageId, row.ExpectedIdleId, row.ExpectedAssistantId, row.Text }))));
    private static bool ValidContinuation(StoredExternalContinuation row) => row.Version == ContinuationVersion && row.RequestId != Guid.Empty &&
        row.NativeMessageId == "msg_tg_cont_" + row.RequestId.ToString("N") && BoundaryId(row.ExpectedIdleId) && BoundaryId(row.ExpectedAssistantId) &&
        row.Text.Length is > 0 and <= 8000 && !string.IsNullOrWhiteSpace(row.Text) && row.Fingerprint == Fingerprint(row) && JournalCodes.Contains(row.Code, StringComparer.Ordinal) &&
        row.Phase is "Recorded" or "Submitting" or "Sent" or "NotSent" or "Unknown";
    // The single durable resolved criterion for receipt AND general fence. Recorded can still execute.
    private static bool ValidWitness(StoredExternalContinuation row) => ValidContinuation(row) && (row.Phase is "Submitting" or "Sent" or "Unknown") && row.AckFingerprint == row.Fingerprint &&
        row.AckAt is { } time && time >= row.CreatedAt.ToUnixTimeMilliseconds() && time <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() && WitnessSources.Contains(row.AckSource, StringComparer.Ordinal);
    private static void SetWitness(StoredExternalContinuation row, ExternalContinuationWitness witness)
    {
        if (witness.NativeMessageId != row.NativeMessageId || !WitnessSources.Contains(witness.Source, StringComparer.Ordinal)) throw new InvalidOperationException("ContinuationWitnessMismatch");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now < row.CreatedAt.ToUnixTimeMilliseconds()) throw new InvalidOperationException("ContinuationWitnessClockUnknown");
        row.AckFingerprint = row.Fingerprint; row.AckSource = witness.Source; row.AckAt = now;
    }
    private static ExternalContinuationReceipt Receipt(StoredExternalContinuation row, ExternalContinuationWitness? effective = null)
    {
        var known = ValidContinuation(row); var sent = ValidWitness(row) || known && (row.Phase is "Submitting" or "Sent" or "Unknown") && effective is { } w && w.NativeMessageId == row.NativeMessageId && WitnessSources.Contains(w.Source, StringComparer.Ordinal);
        var state = sent ? "Sent" : known && row.Phase != "Sent" ? row.Phase : "Unknown";
        var observed = effective is not null ? DateTimeOffset.UtcNow : sent ? DateTimeOffset.FromUnixTimeMilliseconds(row.AckAt!.Value) : known ? row.UpdatedAt : DateTimeOffset.UtcNow;
        return new(row.ProjectId, row.LinkId, known ? row.SessionId : null, row.RequestId, known ? row.NativeMessageId : null,
            known ? row.ExpectedIdleId : null, known ? row.ExpectedAssistantId : null, known ? row.Fingerprint : null, state,
            sent ? "ExactOriginalAccepted" : !known ? "JournalIntegrityUnknown" : row.Phase == "Sent" ? "OriginalAcceptanceUnknown" : row.Code, state != "NotSent", observed,
            sent ? effective?.Source ?? row.AckSource! : "Journal");
    }
    private static ExternalContinuationReceipt Missing(Guid project, Guid link, Guid request, string code) => new(project, link, null, request, null, null, null, null, "Unknown", code, true, DateTimeOffset.UtcNow, "None");
    private async Task<ExternalContinuationReceipt> SubmitContinuation(string consumer, Guid projectId, Guid linkId, ExternalContinuationRequest request, CancellationToken caller)
    {
        var elapsed = Stopwatch.StartNew();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping);
        admission.CancelAfter(TimeSpan.FromSeconds(25));
        using var queue = await continuationCommands.AcquireAsync(1, admission.Token);
        if (!queue.IsAcquired) return Missing(projectId, linkId, request.RequestId, "CommandQueueFull");
        await commands.WaitAsync(admission.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
            var link = await FindLink(scope, consumer, projectId, linkId, admission.Token);
            var original = await db.ExternalContinuations.AsNoTracking().SingleOrDefaultAsync(r => r.RequestId == request.RequestId, admission.Token);
            if (original is not null)
            {
                if (original.Consumer != consumer || original.ProjectId != projectId || original.LinkId != linkId || original.SessionId != link.SessionId || original.Text != request.Text || original.ExpectedIdleId != request.ExpectedIdleId || original.ExpectedAssistantId != request.ExpectedAssistantId)
                    throw new InvalidOperationException("RequestId закреплён за другим неизменяемым вводом/адресом.");
                return Receipt(original); // NO resume/repost, even Recorded after restart or known NotSent.
            }
            if (await db.ExternalChatSends.AnyAsync(r => r.RequestId == request.RequestId, admission.Token)) throw new InvalidOperationException("RequestId уже принадлежит прежней отправке.");
            await DemandDirect(scope, link.SessionId, admission.Token);
            await DemandContinuationFenceAsync(link.SessionId, true, admission.Token);
            if (await (from send in db.ExternalChatSends join address in db.ExternalChats on send.LinkId equals address.Id
                where address.SessionId == link.SessionId && (send.State == "Recorded" || send.State == "Submitting" || send.State == "Waiting") select send.RequestId).AnyAsync(admission.Token))
                throw new InvalidOperationException("Есть исходная неподтверждённая отправка этой native session.");
            var row = new StoredExternalContinuation { RequestId = request.RequestId, Consumer = consumer, ProjectId = projectId, LinkId = linkId, SessionId = link.SessionId,
                Directory = link.Directory, Text = request.Text, ExpectedIdleId = request.ExpectedIdleId, ExpectedAssistantId = request.ExpectedAssistantId, NativeMessageId = "msg_tg_cont_" + request.RequestId.ToString("N") };
            row.Fingerprint = Fingerprint(row);
            if (await db.ExternalContinuations.AnyAsync(r => r.SessionId == row.SessionId && r.ExpectedIdleId == row.ExpectedIdleId && r.ExpectedAssistantId == row.ExpectedAssistantId && r.Phase != "NotSent", admission.Token))
            { row.Phase = "NotSent"; row.Code = "BoundaryAlreadyReserved"; }
            db.ExternalContinuations.Add(row);
            try { await db.SaveChangesAsync(admission.Token); }
            catch (Exception error) when (error is DbUpdateException or OperationCanceledException)
            { return Missing(projectId, linkId, request.RequestId, "JournalRecordUnknown"); } // Possible persisted reservation: never assume no row/no execution.
            if (row.Phase == "NotSent") return Receipt(row);
            // After Recorded, a disconnected HTTP client cannot erase/restart the operation. Still bounded by ORIGINAL deadline and tracked until real disposal.
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token, lifetime.ApplicationStopping);
            execution.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, 25000 - elapsed.Elapsed.TotalMilliseconds)));
            var token = execution.Token; var postPossible = false;
            try
            {
                using (var read = await reads.AcquireAsync(1, token))
                {
                    if (!read.IsAcquired) throw new ContinuationRejected("ReadQueueFull");
                    await using var plan = await backend.PrepareContinuationAsync(row.SessionId, token);
                    var identity = await plan.IdentityAsync(token) ?? throw new ContinuationRejected("NativeIdentityUnknown");
                    if (!NativeProjectKnown(identity)) throw new ContinuationRejected("NativeProjectUnknown");
                    var directory = await ValidateSession(scope, consumer, projectId, identity, row.SessionId, row.Directory, token);
                    if (!Same(directory, row.Directory)) throw new ContinuationRejected("NativeDirectoryChanged");
                    var availability = scope.ServiceProvider.GetRequiredService<IPluginProjectContext>();
                    await availability.DemandIdleAsync(projectId, row.Directory, token);
                    await DemandDirect(scope, row.SessionId, token);
                    var freshClock = Stopwatch.StartNew(); var start = DateTimeOffset.UtcNow;
                    var facts = await ConditionalFacts(scope, link, identity, plan, token);
                    await Context(scope).DemandAsync(consumer, projectId, row.Directory, token);
                    await DemandDirect(scope, row.SessionId, token);
                    token.ThrowIfCancellationRequested();
                    if (!ClearBoundary(facts, row, start) || !FreshWindow(start, freshClock)) throw new ContinuationRejected("ExpectedBoundaryNotClear");
                    row.Phase = "Submitting"; row.Code = "Submitting"; row.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(token);
                    await Context(scope).DemandAsync(consumer, projectId, row.Directory, token);
                    await DemandDirect(scope, row.SessionId, token);
                    token.ThrowIfCancellationRequested();
                    if (!FreshWindow(start, freshClock)) throw new ContinuationRejected("ObservationExpired");
                    postPossible = true;
                    var witness = await plan.SubmitAsync(row.NativeMessageId, row.Text, token);
                    if (witness is null) { row.Phase = "Unknown"; row.Code = "NativeAcceptanceUnknown"; }
                    else { SetWitness(row, witness); row.Phase = "Sent"; row.Code = "ExactOriginalAccepted"; }
                    row.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token);
                }
                return Receipt(row);
            }
            catch (Exception error) when (error is ContinuationRejected or NotSupportedException or HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OperationCanceledException or DbUpdateException)
            {
                row.Phase = postPossible ? "Unknown" : "NotSent";
                row.Code = postPossible ? "NativeAcceptanceUnknown" : error is ContinuationRejected rejected ? rejected.Code : error is NotSupportedException ? "ContinuationNotSupported" : "PreSubmitUnconfirmed";
                // Failed ACK persistence must not manufacture Sent from an in-memory witness. Durable Submitting/Unknown remains a reservation.
                if (postPossible) { row.AckAt = null; row.AckSource = null; row.AckFingerprint = null; }
                row.UpdatedAt = DateTimeOffset.UtcNow;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await db.SaveChangesAsync(persist.Token); }
                catch (Exception failure) when (failure is DbUpdateException or OperationCanceledException)
                { row.Phase = "Unknown"; row.Code = "JournalFinalizationUnknown"; }
                return Receipt(row);
            }
        }
        finally { commands.Release(); }
    }
    private sealed class ContinuationRejected(string code) : Exception { internal string Code => code; }

    private static bool NativeProjectKnown(System.Text.Json.Nodes.JsonObject value) => value["projectID"] is System.Text.Json.Nodes.JsonValue scalar && scalar.TryGetValue<string>(out var project) && !string.IsNullOrWhiteSpace(project);
    private static bool FreshWindow(DateTimeOffset start, Stopwatch monotonic)
    {
        var utc = DateTimeOffset.UtcNow - start;
        return utc >= TimeSpan.Zero && utc <= TimeSpan.FromSeconds(5) && monotonic.Elapsed <= TimeSpan.FromSeconds(5) && Math.Abs(utc.TotalSeconds - monotonic.Elapsed.TotalSeconds) <= 1;
    }
    private async Task<ExternalChatWorkTurnFacts> ConditionalFacts(AsyncServiceScope scope, StoredExternalChat link, System.Text.Json.Nodes.JsonObject preliminary, IExternalContinuationPlan plan, CancellationToken token)
    {
        var start = DateTimeOffset.UtcNow;
        var before = await plan.IdentityAsync(token) ?? throw new ContinuationRejected("NativeIdentityUnknown");
        if (!NativeProjectKnown(before) || !System.Text.Json.Nodes.JsonNode.DeepEquals(preliminary["projectID"], before["projectID"])) throw new ContinuationRejected("NativeProjectChanged");
        var directory = await ValidateSession(scope, link.Consumer, link.ProjectId, before, link.SessionId, link.Directory, token);
        var sources = await plan.WorkTurnAsync(token);
        var after = await plan.IdentityAsync(token) ?? throw new ContinuationRejected("NativeIdentityUnknown");
        var current = await ValidateSession(scope, link.Consumer, link.ProjectId, after, link.SessionId, link.Directory, token);
        var address = await FindLink(scope, link.Consumer, link.ProjectId, link.Id, token);
        if (!NativeProjectKnown(after) || address.SessionId != link.SessionId || !Same(address.Directory, link.Directory) || !Same(current, directory) || !Same(directory, link.Directory) ||
            !System.Text.Json.Nodes.JsonNode.DeepEquals(before["projectID"], after["projectID"]) || new[] { "busy", "idle", "updated" }.Any(k => !System.Text.Json.Nodes.JsonNode.DeepEquals(before["time"]?[k], after["time"]?[k])))
            throw new ContinuationRejected("NativeIdentityChanged");
        var pending = sources.Pending; var state = NativeState(after);
        return new(new(link.ProjectId, link.Id, link.SessionId, directory, state, start, DateTimeOffset.UtcNow, pending.Questions, pending.Permissions, pending.QueuedInput,
            state == "Idle" && sources.Terminal.State == "Observed" && new[] { pending.Questions, pending.Permissions, pending.QueuedInput }.All(p => p.State == "Observed" && p.Pending == false), false, "Observed"), sources.Terminal);
    }
    private static bool ClearBoundary(ExternalChatWorkTurnFacts facts, StoredExternalContinuation row, DateTimeOffset started)
    {
        var now = DateTimeOffset.UtcNow; var t = facts.Terminal;
        return facts.Complete && facts.Pending is { NativeState: "Idle", Pending: false, Code: "Observed" } && facts.Pending.SessionId == row.SessionId && Same(facts.Pending.ConfirmedDirectory ?? "", row.Directory) &&
            t is { State: "Observed", Code: "Observed", Outcome: "succeeded", Finish: "stop" } && t.LatestIdleId == row.ExpectedIdleId && t.PrecedingAssistantId == row.ExpectedAssistantId &&
            t.ObservedAt >= started && t.ObservedAt <= now && facts.Pending.FinishedAt >= started && facts.Pending.FinishedAt <= now &&
            t.IdleCreated <= now.ToUnixTimeMilliseconds() && t.AssistantCompleted <= t.IdleCreated &&
            new[] { facts.Pending.Questions, facts.Pending.Permissions, facts.Pending.QueuedInput }.All(p => p is { State: "Observed", Pending: false, Code: "Observed" } && p.ObservedAt >= started && p.ObservedAt <= now);
    }

    private async Task<ExternalContinuationReceipt> ObserveContinuation(string consumer, Guid projectId, Guid linkId, Guid requestId, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) return Missing(projectId, linkId, requestId, "ReadQueueFull");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        var row = await Database(scope).ExternalContinuations.AsNoTracking().SingleOrDefaultAsync(r => r.RequestId == requestId && r.LinkId == linkId && r.Consumer == consumer && r.ProjectId == projectId, token);
        if (row is null) return Missing(projectId, linkId, requestId, "OriginalReceiptUnknown");
        if (row.SessionId != link.SessionId || !Same(row.Directory, link.Directory)) return Missing(projectId, linkId, requestId, "OriginalAddressUnknown");
        if (!ValidContinuation(row) || row.Phase is "Recorded" or "NotSent" || ValidWitness(row)) return Receipt(row);
        try
        {
            var witness = await ProbeContinuation(scope, row, token);
            return witness is null ? Receipt(row) with { State = "Unknown", Code = "OriginalAcceptanceUnknown", MayExecute = true } : Receipt(row, witness);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or NotSupportedException or InvalidOperationException or FormatException or OperationCanceledException or ContinuationRejected)
        { return Receipt(row) with { State = "Unknown", Code = "OriginalAcceptanceUnknown", MayExecute = true }; } // No SaveChanges/Advance/AInbox, no mutation and no NotSent inference from absence.
    }
    private async Task<ExternalContinuationWitness?> ProbeContinuation(AsyncServiceScope scope, StoredExternalContinuation row, CancellationToken token)
    {
        await using var plan = await backend.PrepareContinuationAsync(row.SessionId, token);
        var before = await plan.IdentityAsync(token) ?? throw new ContinuationRejected("NativeIdentityUnknown");
        if (!NativeProjectKnown(before)) throw new ContinuationRejected("NativeProjectUnknown");
        var directory = await ValidateSession(scope, row.Consumer, row.ProjectId, before, row.SessionId, row.Directory, token);
        if (!Same(directory, row.Directory)) throw new ContinuationRejected("NativeDirectoryChanged");
        var witness = await plan.ObserveAsync(row.NativeMessageId, row.Text, token);
        var after = await plan.IdentityAsync(token) ?? throw new ContinuationRejected("NativeIdentityUnknown");
        var current = await ValidateSession(scope, row.Consumer, row.ProjectId, after, row.SessionId, row.Directory, token);
        if (!NativeProjectKnown(after) || !Same(current, directory) || !System.Text.Json.Nodes.JsonNode.DeepEquals(before["projectID"], after["projectID"])) return null;
        await Context(scope).DemandAsync(row.Consumer, row.ProjectId, row.Directory, token);
        return witness;
    }

    // Caller holds SessionCommandGate. Shared by old direct commands and adoption; NEVER invokes legacy Advance.
    internal Task DemandContinuationFenceAsync(string sessionId, bool persistWitness, CancellationToken caller) => TrackContinuation(async () =>
    {
        await DemandContinuationFenceCore(sessionId, persistWitness, caller); return true;
    });
    private async Task DemandContinuationFenceCore(string sessionId, bool persistWitness, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        await using var scope = scopes.CreateAsyncScope(); var db = Database(scope);
        var wakes = await db.ExternalInputWakes.AsNoTracking().Where(r => r.SessionId == sessionId).OrderBy(r => r.InputId).Take(65).ToListAsync(token);
        var wakeSteps = await db.ExternalInputWakeSteps.AsNoTracking().Where(r => r.SessionId == sessionId).OrderBy(r => r.InputId).ThenBy(r => r.Step).Take(129).ToListAsync(token);
        if (wakes.Count > 64 || wakeSteps.Count > 128 || wakes.Any(r => !ValidInputWakeSteps(r, wakeSteps.Where(s => s.InputId == r.InputId).ToArray()) || r.Phase is not ("Accepted" or "NotSent")))
            throw new InvalidOperationException("Исходный input wake ещё может исполняться. Читайте его original receipt; новый ввод/переход роли запрещён.");
        var wakeRetries = await db.ExternalInputWakeRetries.AsNoTracking().Where(r => r.SessionId == sessionId).OrderBy(r => r.InputId).Take(65).ToListAsync(token);
        var retrySteps = await db.ExternalInputWakeRetrySteps.AsNoTracking().Where(r => r.SessionId == sessionId).OrderBy(r => r.InputId).ThenBy(r => r.Step).Take(129).ToListAsync(token);
        if (wakeRetries.Count > 64 || retrySteps.Count > 128 || wakeRetries.Any(r =>
            wakes.SingleOrDefault(o => o.InputId == r.InputId) is not { } original || wakeSteps.Any(s => s.InputId == r.InputId && s.Phase != "NotSent") ||
            !ValidWakeRetry(r, original, retrySteps.Where(s => s.InputId == r.InputId).ToArray()) || r.Phase is not ("Accepted" or "NotSent")))
            throw new InvalidOperationException("Дочерний input wake имеет незавершённый или неизвестный исход. Читайте его original retry receipt, не новый prompt/POST.");
        // The command gate holds owner consistency; witnesses never change membership/order of these pages.
        // SQL selects scope only, never a weaker approximation of the in-memory authority criterion.
        const int pageSize = 9;
        var rows = new List<StoredExternalContinuation>(8);
        for (var offset = 0; ; offset = checked(offset + pageSize))
        {
            token.ThrowIfCancellationRequested();
            var page = await db.ExternalContinuations.AsNoTracking().Where(r => r.SessionId == sessionId && r.Phase != "NotSent")
                .OrderBy(r => r.RequestId).Skip(offset).Take(pageSize).ToListAsync(token);
            foreach (var row in page)
            {
                token.ThrowIfCancellationRequested();
                if (ValidWitness(row)) continue;
                if (rows.Count == 8) throw new InvalidOperationException("Слишком много неподтверждённых исходных продолжений; автоматический обход хвоста запрещён.");
                rows.Add(row);
            }
            if (page.Count < pageSize) break;
        }
        foreach (var row in rows)
        {
            if (!ValidContinuation(row) || row.Phase == "Recorded") throw new InvalidOperationException("Исходное продолжение ещё может исполняться. Новый ввод/переход роли запрещён.");
            using var lease = await reads.AcquireAsync(1, token);
            if (!lease.IsAcquired) throw new InvalidOperationException("Недоступен бюджет сверки исходного продолжения.");
            ExternalContinuationWitness? witness;
            try { witness = await ProbeContinuation(scope, row, token); }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or NotSupportedException or InvalidOperationException or FormatException or OperationCanceledException or ContinuationRejected)
            { throw new InvalidOperationException("Исходная доставка продолжения не подтверждена; доступна только чистая сверка original receipt, не retry."); }
            if (witness is null) throw new InvalidOperationException("Исходная доставка продолжения не подтверждена; новый ввод/переход роли запрещён.");
            if (persistWitness)
            {
                var stored = await db.ExternalContinuations.SingleAsync(r => r.RequestId == row.RequestId, token);
                if (stored.Fingerprint != row.Fingerprint || !ValidContinuation(stored)) throw new InvalidOperationException("Изменился исходный журнал продолжения.");
                SetWitness(stored, witness); await db.SaveChangesAsync(token); // Monotonic ACK witness ONLY; historical Phase/Code remain unchanged.
            }
        }
    }
}
