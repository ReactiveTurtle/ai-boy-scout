using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed partial class ExternalChatSessions
{
    public Task<ExternalQueuedInputs> QueuedInputsAsync(string consumer, Guid projectId, Guid linkId, CancellationToken token) =>
        TrackContinuation(() => ReadQueuedInputs(consumer, projectId, linkId, token));
    public Task<ExternalInputWake> InputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token)
    {
        ValidateInputAddress(consumer, projectId, linkId, inputId);
        return TrackContinuation(() => ReadInputWake(consumer, projectId, linkId, inputId, token));
    }
    public Task<ExternalInputWake> WakeInputAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRequest request, CancellationToken token)
    {
        ValidateInputAddress(consumer, projectId, linkId, inputId);
        if (request?.ExpectedRevision is not { Length: 64 } revision || revision.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Нужна точная Revision исходного queued-input чтения.");
        return TrackContinuation(() => WakeInput(consumer, projectId, linkId, inputId, revision, token));
    }
    private static void ValidateInputAddress(string consumer, Guid projectId, Guid linkId, string inputId)
    {
        ValidateContinuationAddress(consumer, projectId, linkId, linkId);
        if (!BoundaryId(inputId)) throw new ArgumentException("Нужен исходный input ID, не новый UUID/prompt.");
    }
    private static string InputHash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static string WakeFingerprint(IInputWakeJournal row)
    {
        var binding = InputHash(new[] { "external-chat-input-wake-v1", row.Consumer, row.ProjectId.ToString("D"), row.LinkId.ToString("D"), row.SessionId, row.Directory, row.InputId, row.Revision });
        return row is StoredExternalInputWakeRetry retry ? InputHash(new[] { "external-chat-input-wake-retry-v1", binding, retry.OriginalFingerprint, retry.ApprovalReference }) : binding;
    }
    private static readonly string[] WakePreSubmitCodes = ["PreSubmitUnconfirmed", "ReadQueueFull", "WorkflowNotIdle", "ExpectedSingleQueuedInputNotClear", "ObservationExpired", "ObservationTimeout", "WakeProtocolNotSupported"];
    private sealed class InputWakeRejected : InvalidOperationException
    {
        internal string Code { get; }
        internal InputWakeRejected(string code) : base(code) { Code = code; }
    }
    private static bool ValidInputWake(IInputWakeJournal row) => row.Fingerprint == WakeFingerprint(row) && BoundaryId(row.InputId) &&
        row.Revision.Length == 64 && row.ProjectId != Guid.Empty && row.LinkId != Guid.Empty && row.CreatedAt <= row.UpdatedAt && row.UpdatedAt <= DateTimeOffset.UtcNow &&
        ((row.Phase == "NotSent" && WakePreSubmitCodes.Contains(row.Code, StringComparer.Ordinal)) || (row.Phase, row.Code) is ("Recorded", "Recorded") or ("Submitting", "Submitting") or ("Accepted", "Native204Accepted") or
            ("Rearming", "QueueSubmitting") or ("Queued", "Queue204Accepted") or ("Accepted", "NativeRearmed204Accepted") or
            ("NotSent", "PreSubmitUnconfirmed") or ("Unknown", "QueueAcceptanceUnknown") or ("Unknown", "QueuedWakeUnconfirmed") or
            ("Unknown", "NativeAcceptanceUnknown") or ("Unknown", "JournalFinalizationUnknown"));
    private static string WakeStepFingerprint(IInputWakeJournal row, IInputWakeStepJournal step) =>
        InputHash(new[] { row.Fingerprint, step.SessionId, step.InputId, step.Step.ToString(System.Globalization.CultureInfo.InvariantCulture), step.Delivery, step.Revision });
    private static bool ValidInputWakeSteps(IInputWakeJournal row, IReadOnlyList<IInputWakeStepJournal> steps) => ValidInputWake(row) && steps.Count <= 2 &&
        steps.All(s => s.SessionId == row.SessionId && s.InputId == row.InputId && s.Fingerprint == WakeStepFingerprint(row, s) &&
            s.Revision.Length == 64 && s.CreatedAt >= row.CreatedAt && s.CreatedAt <= s.UpdatedAt && s.UpdatedAt <= DateTimeOffset.UtcNow &&
            (s.Step, s.Delivery) is (0, "queue") or (1, "steer") && s.Phase is "Submitting" or "Accepted" or "Unknown" or "NotSent") &&
        (row.Phase != "Accepted" || (row.Code == "NativeRearmed204Accepted"
            ? steps.Count == 2 && steps.All(s => s.Phase == "Accepted") && steps.Single(s => s.Step == 0).Revision == row.Revision
            : steps.Count == 0 || steps.Count == 1 && steps[0] is { Step: 1, Phase: "Accepted" } && steps[0].Revision == row.Revision)) &&
        (row.Phase != "NotSent" || steps.All(s => s.Phase == "NotSent"));
    private static ExternalInputWake WakeReceipt(IInputWakeJournal row) => new(row.ProjectId, row.LinkId, row.SessionId, row.InputId, row.Revision,
        ValidInputWake(row) ? row.Phase : "Unknown", ValidInputWake(row) ? row.Code : "JournalIntegrityUnknown", row.UpdatedAt);
    private async Task<ExternalInputWake> ReadInputWake(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) throw new InvalidOperationException("Очередь чтения заполнена. Повторите чтение исходного input ID; не wake.");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        var row = await Database(scope).ExternalInputWakes.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, token);
        if (row is null) throw new KeyNotFoundException("Исходный wake receipt не найден. Отсутствие не разрешает повтор команды.");
        AssertWakeAddress(row, link);
        var steps = await Database(scope).ExternalInputWakeSteps.AsNoTracking().Where(s => s.SessionId == row.SessionId && s.InputId == inputId).OrderBy(s => s.Step).Take(3).ToListAsync(token);
        return ValidInputWakeSteps(row, steps) ? WakeReceipt(row) : WakeReceipt(row) with { State = "Unknown", Code = "JournalIntegrityUnknown" }; // Pure journal GET, no native wake/probe/write/AInbox.
    }
    private static void AssertWakeAddress(IInputWakeJournal row, StoredExternalChat link)
    {
        if (row.Consumer != link.Consumer || row.ProjectId != link.ProjectId || row.LinkId != link.Id || !Same(row.Directory, link.Directory) || row.SessionId != link.SessionId)
            throw new InvalidOperationException("Исходный input уже закреплён за другим адресом. Не создавайте новую попытку через alias.");
    }
    private async Task<ExternalQueuedInputs> ReadQueuedInputs(string consumer, Guid projectId, Guid linkId, CancellationToken caller)
    {
        ValidateContinuationAddress(consumer, projectId, linkId, linkId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) throw new InvalidOperationException("Очередь чтения заполнена. Повторите чтение, не отправку.");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        await using var plan = await backend.PrepareQueuedInputAsync(link.SessionId, token);
        var observed = DateTimeOffset.UtcNow; var clock = Stopwatch.StartNew();
        var (view, sources, _) = await InputSnapshot(scope, link, plan, token);
        var snapshotElapsed = clock.Elapsed.TotalMilliseconds;
        // Read-only diagnosis of the SAME preconditions; never creates/reopens a wake intent.
        // Keep the inspection available even when a workflow is busy. No payload or prompt is logged.
        var diagnostic = !ClearWakeInput(view, sources, view.Items.Count == 1 ? view.Items[0].Id : "") ? "InputNotClear" :
            !FreshWindow(observed, clock) ? "ObservationExpired" : "Clear";
        try { await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(projectId, link.Directory, token); }
        catch (InvalidOperationException) { diagnostic = "WorkflowNotIdle"; }
        if (diagnostic != "Clear") scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SessionManagement.InputWake").LogWarning(
            "Read-only wake preflight {LinkId}: {Code}; snapshotElapsedMs={SnapshotElapsedMs}. No mutation or intent was submitted.", linkId, diagnostic, snapshotElapsed);
        return view;
    }
    private async Task<(ExternalQueuedInputs View, ExternalSessionWorkTurnSources Sources, string QueuedRevision)> InputSnapshot(AsyncServiceScope scope, StoredExternalChat link, IExternalQueuedInputPlan plan, CancellationToken token)
    {
        var before = await plan.IdentityAsync(token) ?? throw new InvalidOperationException("Исходная сессия недоступна.");
        var directory = await ValidateSession(scope, link.Consumer, link.ProjectId, before, link.SessionId, link.Directory, token);
        if (!NativeProjectKnown(before) || !Same(directory, link.Directory)) throw new InvalidOperationException("Native identity/directory не подтверждены.");
        var sources = await plan.WorkTurnAsync(token); var snapshots = await plan.InputsAsync(token);
        var items = snapshots.Select(s => s.Item).ToArray();
        var after = await plan.IdentityAsync(token) ?? throw new InvalidOperationException("Исходная сессия недоступна после чтения.");
        var current = await ValidateSession(scope, link.Consumer, link.ProjectId, after, link.SessionId, link.Directory, token);
        var fresh = await FindLink(scope, link.Consumer, link.ProjectId, link.Id, token);
        if (!JsonNode.DeepEquals(before, after) || !Same(current, directory) || fresh.SessionId != link.SessionId || !Same(fresh.Directory, link.Directory) ||
            items.Length > 32 || sources.Terminal.State != "Observed" || sources.Terminal.Code != "Observed" ||
            new[] { sources.Pending.Questions, sources.Pending.Permissions, sources.Pending.QueuedInput }.Any(p => p.State != "Observed" || p.Code != "Observed" || !p.Pending.HasValue) ||
            sources.Pending.QueuedInput.Pending != (items.Length != 0)) throw new InvalidOperationException("Snapshot ввода изменился или неполон; перечитайте исходную сессию.");
        await Context(scope).DemandAsync(link.Consumer, link.ProjectId, link.Directory, token);
        var terminal = sources.Terminal;
        string Revision(ExternalQueuedInput[] entries) => InputHash(new { identity = before.ToJsonString(), terminal.LatestIdleId, terminal.PrecedingAssistantId, terminal.Outcome, terminal.Finish, items = entries });
        var revision = Revision(items); var queuedRevision = Revision(snapshots.Select(s => s.Queued).ToArray());
        return (new(link.ProjectId, link.Id, link.SessionId, directory, NativeState(after), revision, terminal, items, DateTimeOffset.UtcNow), sources, queuedRevision);
    }
    private static bool ClearWakeInput(ExternalQueuedInputs view, ExternalSessionWorkTurnSources sources, string inputId) =>
        view.NativeState == "Idle" && sources.Pending.Questions.Pending == false && sources.Pending.Permissions.Pending == false &&
        view.Terminal.Outcome == "succeeded" && view.Terminal.Finish == "stop" && BoundaryId(view.Terminal.LatestIdleId) && BoundaryId(view.Terminal.PrecedingAssistantId) &&
        view.Items.Count == 1 && view.Items[0].Id == inputId && view.Items[0].Kind is "user" or "synthetic";
    private async Task<ExternalInputWake> WakeInput(string consumer, Guid projectId, Guid linkId, string inputId, string revision, CancellationToken caller, ExternalInputWakeRetryRequest? retryRequest = null)
    {
        var elapsed = Stopwatch.StartNew();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); admission.CancelAfter(TimeSpan.FromSeconds(25));
        using var queue = await continuationCommands.AcquireAsync(1, admission.Token);
        if (!queue.IsAcquired) throw new InvalidOperationException("Очередь команд заполнена; ввод не изменён.");
        await commands.WaitAsync(admission.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = Database(scope); var link = await FindLink(scope, consumer, projectId, linkId, admission.Token);
            var original = await db.ExternalInputWakes.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, admission.Token);
            if (retryRequest is not null)
            {
                original = await RetryOriginal(scope, link, inputId, admission.Token);
                if (retryRequest.ExpectedOriginal != OriginalWakeFingerprint(original) || revision != original.Revision)
                    throw new InvalidOperationException("Исходный NotSent изменился; повтор не допущен.");
                var existing = await db.ExternalInputWakeRetries.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, admission.Token);
                if (existing is not null)
                {
                    AssertWakeAddress(existing, link);
                    if (existing.ApprovalReference != retryRequest.ApprovalReference || existing.OriginalFingerprint != retryRequest.ExpectedOriginal || existing.Revision != revision)
                        throw new InvalidOperationException("Один дочерний повтор уже существует; нельзя заменить его решение/адрес.");
                    var steps = await db.ExternalInputWakeRetrySteps.AsNoTracking().Where(s => s.SessionId == existing.SessionId && s.InputId == inputId).OrderBy(s => s.Step).Take(3).ToListAsync(admission.Token);
                    return ValidWakeRetry(existing, original, steps) ? WakeReceipt(existing) : WakeReceipt(existing) with { State = "Unknown", Code = "JournalIntegrityUnknown" };
                }
            }
            else if (original is not null)
            {
                AssertWakeAddress(original, link);
                if (original.Revision != revision) throw new InvalidOperationException("Есть исходное неизменяемое решение wake; читайте его receipt, не заменяйте revision.");
                var steps = await db.ExternalInputWakeSteps.AsNoTracking().Where(s => s.SessionId == original.SessionId && s.InputId == inputId).OrderBy(s => s.Step).Take(3).ToListAsync(admission.Token);
                return ValidInputWakeSteps(original, steps) ? WakeReceipt(original) : WakeReceipt(original) with { State = "Unknown", Code = "JournalIntegrityUnknown" }; // NEVER repeat either PATCH.
            }
            await DemandDirect(scope, link.SessionId, admission.Token);
            await DemandContinuationFenceAsync(link.SessionId, true, admission.Token);
            if (await (from send in db.ExternalChatSends join address in db.ExternalChats on send.LinkId equals address.Id
                where address.SessionId == link.SessionId && (send.State == "Recorded" || send.State == "Submitting" || send.State == "Waiting") select send.RequestId).AnyAsync(admission.Token))
                throw new InvalidOperationException("Есть неподтверждённая исходная отправка этой сессии.");
            IInputWakeJournal row;
            if (retryRequest is not null)
            {
                // Read-only preparation precedes the SINGLE immutable child intent. Failed checks
                // create no attempt. The execution pipeline still checks everything again before PATCH.
                using var prepare = CancellationTokenSource.CreateLinkedTokenSource(admission.Token); prepare.CancelAfter(TimeSpan.FromSeconds(25));
                using (var preparationRead = await reads.AcquireAsync(1, prepare.Token))
                {
                    if (!preparationRead.IsAcquired) throw new InputWakeRejected("ReadQueueFull");
                    await PrepareWakeRetry(scope, link, original!, prepare.Token);
                }
                row = new StoredExternalInputWakeRetry { Consumer = original!.Consumer, ProjectId = original.ProjectId, LinkId = original.LinkId, SessionId = original.SessionId, Directory = original.Directory, InputId = original.InputId, Revision = original.Revision,
                    OriginalFingerprint = retryRequest.ExpectedOriginal, ApprovalReference = retryRequest.ApprovalReference };
                elapsed.Restart(); admission.CancelAfter(TimeSpan.FromSeconds(25));
            }
            else row = new StoredExternalInputWake { Consumer = consumer, ProjectId = projectId, LinkId = linkId, SessionId = link.SessionId, Directory = link.Directory, InputId = inputId, Revision = revision };
            row.Fingerprint = WakeFingerprint(row); db.Add((object)row);
            await db.SaveChangesAsync(admission.Token); // On lost response caller reads ORIGINAL item receipt, never new UUID.
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token, lifetime.ApplicationStopping);
            execution.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, 25000 - elapsed.Elapsed.TotalMilliseconds))); var token = execution.Token;
            var possible = false; var rearming = false; var queueAccepted = false; var stepPossible = false; IInputWakeStepJournal? currentStep = null;
            try
            {
                using var read = await reads.AcquireAsync(1, token);
                if (!read.IsAcquired) throw new InputWakeRejected("ReadQueueFull");
                await using var plan = await backend.PrepareQueuedInputAsync(link.SessionId, token);
                await DemandWakeWorkflowIdle(scope, projectId, link.Directory, token);
                var start = DateTimeOffset.UtcNow; var freshClock = Stopwatch.StartNew();
                var (view, sources, queuedRevision) = await InputSnapshot(scope, link, plan, token);
                if (view.Revision != revision || !ClearWakeInput(view, sources, inputId) || view.Items[0].Delivery is not ("queue" or "steer"))
                    throw new InputWakeRejected("ExpectedSingleQueuedInputNotClear");
                if (!FreshWindow(start, freshClock)) throw new InputWakeRejected("ObservationExpired");
                rearming = view.Items[0].Delivery == "steer";
                async Task Deliver(string delivery, string expectedRevision)
                {
                    await Context(scope).DemandAsync(consumer, projectId, link.Directory, token); await DemandDirect(scope, link.SessionId, token);
                    currentStep = row is StoredExternalInputWakeRetry ? new StoredExternalInputWakeRetryStep() : new StoredExternalInputWakeStep();
                    currentStep.SessionId = row.SessionId; currentStep.InputId = inputId; currentStep.Step = delivery == "queue" ? 0 : 1; currentStep.Delivery = delivery; currentStep.Revision = expectedRevision;
                    currentStep.Fingerprint = WakeStepFingerprint(row, currentStep); stepPossible = false;
                    db.Add((object)currentStep);
                    row.Phase = delivery == "queue" ? "Rearming" : "Submitting"; row.Code = delivery == "queue" ? "QueueSubmitting" : "Submitting";
                    row.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token);
                    await Context(scope).DemandAsync(consumer, projectId, link.Directory, token); await DemandDirect(scope, link.SessionId, token);
                    await DemandWakeWorkflowIdle(scope, projectId, link.Directory, token);
                    token.ThrowIfCancellationRequested();
                    if (!FreshWindow(start, freshClock)) throw new InputWakeRejected("ObservationExpired");
                    possible = true; stepPossible = true;
                    var accepted = delivery == "queue" ? await plan.QueueAsync(inputId, token) : await plan.WakeAsync(inputId, token);
                    currentStep.Phase = accepted ? "Accepted" : "Unknown"; currentStep.UpdatedAt = DateTimeOffset.UtcNow;
                    if (!accepted) throw new InvalidOperationException("NativeAcceptanceUnknown");
                    if (delivery == "queue") { queueAccepted = true; row.Phase = "Queued"; row.Code = "Queue204Accepted"; }
                    else { row.Phase = "Accepted"; row.Code = rearming ? "NativeRearmed204Accepted" : "Native204Accepted"; }
                    row.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token);
                }
                if (rearming)
                {
                    await Deliver("queue", revision);
                    // This is a second, separately journaled mutation, NOT a retry. Require the exact
                    // original identity/boundary/payload, with delivery being the ONLY expected change.
                    await DemandWakeWorkflowIdle(scope, projectId, link.Directory, token);
                    start = DateTimeOffset.UtcNow; freshClock.Restart();
                    (view, sources, _) = await InputSnapshot(scope, link, plan, token);
                    if (view.Revision != queuedRevision || !ClearWakeInput(view, sources, inputId) || view.Items[0].Delivery != "queue" || !FreshWindow(start, freshClock))
                        throw new InvalidOperationException("OriginalRequeuedInputChanged");
                }
                await Deliver("steer", rearming ? queuedRevision : revision);
                return WakeReceipt(row);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or HttpRequestException or IOException or JsonException or KeyNotFoundException or FormatException or OperationCanceledException or DbUpdateException)
            {
                if (currentStep is { Phase: "Submitting" }) { currentStep.Phase = stepPossible ? "Unknown" : "NotSent"; currentStep.UpdatedAt = DateTimeOffset.UtcNow; }
                row.Phase = possible ? "Unknown" : "NotSent";
                row.Code = possible ? rearming ? queueAccepted ? "QueuedWakeUnconfirmed" : "QueueAcceptanceUnknown" : "NativeAcceptanceUnknown" :
                    error is InputWakeRejected rejected ? rejected.Code : error is OperationCanceledException ? "ObservationTimeout" : error is NotSupportedException ? "WakeProtocolNotSupported" : "PreSubmitUnconfirmed";
                row.UpdatedAt = DateTimeOffset.UtcNow;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await db.SaveChangesAsync(persist.Token); } catch (Exception failure) when (failure is DbUpdateException or OperationCanceledException) { row.Phase = "Unknown"; row.Code = "JournalFinalizationUnknown"; }
                return WakeReceipt(row);
            }
        }
        finally { commands.Release(); }
    }
}
