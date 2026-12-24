using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
    private static string WakeFingerprint(StoredExternalInputWake row) => InputHash(new[] { "external-chat-input-wake-v1", row.Consumer, row.ProjectId.ToString("D"), row.LinkId.ToString("D"), row.SessionId, row.Directory, row.InputId, row.Revision });
    private static bool ValidInputWake(StoredExternalInputWake row) => row.Fingerprint == WakeFingerprint(row) && BoundaryId(row.InputId) &&
        row.Revision.Length == 64 && row.ProjectId != Guid.Empty && row.LinkId != Guid.Empty && row.CreatedAt <= row.UpdatedAt && row.UpdatedAt <= DateTimeOffset.UtcNow &&
        (row.Phase, row.Code) is ("Recorded", "Recorded") or ("Submitting", "Submitting") or ("Accepted", "Native204Accepted") or
            ("NotSent", "PreSubmitUnconfirmed") or ("Unknown", "NativeAcceptanceUnknown") or ("Unknown", "JournalFinalizationUnknown");
    private static ExternalInputWake WakeReceipt(StoredExternalInputWake row) => new(row.ProjectId, row.LinkId, row.SessionId, row.InputId, row.Revision,
        ValidInputWake(row) ? row.Phase : "Unknown", ValidInputWake(row) ? row.Code : "JournalIntegrityUnknown", row.UpdatedAt);
    private async Task<ExternalInputWake> ReadInputWake(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) throw new InvalidOperationException("Очередь чтения заполнена. Повторите чтение исходного input ID; не wake.");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        var row = await Database(scope).ExternalInputWakes.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, token);
        if (row is null) throw new KeyNotFoundException("Исходный wake receipt не найден. Отсутствие не разрешает повтор команды.");
        AssertWakeAddress(row, link); return WakeReceipt(row); // Pure journal GET, no native wake/probe/write/AInbox.
    }
    private static void AssertWakeAddress(StoredExternalInputWake row, StoredExternalChat link)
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
        var (view, _) = await InputSnapshot(scope, link, plan, token); return view;
    }
    private async Task<(ExternalQueuedInputs View, ExternalSessionWorkTurnSources Sources)> InputSnapshot(AsyncServiceScope scope, StoredExternalChat link, IExternalQueuedInputPlan plan, CancellationToken token)
    {
        var before = await plan.IdentityAsync(token) ?? throw new InvalidOperationException("Исходная сессия недоступна.");
        var directory = await ValidateSession(scope, link.Consumer, link.ProjectId, before, link.SessionId, link.Directory, token);
        if (!NativeProjectKnown(before) || !Same(directory, link.Directory)) throw new InvalidOperationException("Native identity/directory не подтверждены.");
        var sources = await plan.WorkTurnAsync(token); var items = await plan.InputsAsync(token);
        var after = await plan.IdentityAsync(token) ?? throw new InvalidOperationException("Исходная сессия недоступна после чтения.");
        var current = await ValidateSession(scope, link.Consumer, link.ProjectId, after, link.SessionId, link.Directory, token);
        var fresh = await FindLink(scope, link.Consumer, link.ProjectId, link.Id, token);
        if (!JsonNode.DeepEquals(before, after) || !Same(current, directory) || fresh.SessionId != link.SessionId || !Same(fresh.Directory, link.Directory) ||
            items.Count > 32 || sources.Terminal.State != "Observed" || sources.Terminal.Code != "Observed" ||
            new[] { sources.Pending.Questions, sources.Pending.Permissions, sources.Pending.QueuedInput }.Any(p => p.State != "Observed" || p.Code != "Observed" || !p.Pending.HasValue) ||
            sources.Pending.QueuedInput.Pending != (items.Count != 0)) throw new InvalidOperationException("Snapshot ввода изменился или неполон; перечитайте исходную сессию.");
        await Context(scope).DemandAsync(link.Consumer, link.ProjectId, link.Directory, token);
        var terminal = sources.Terminal;
        var revision = InputHash(new { identity = before.ToJsonString(), terminal.LatestIdleId, terminal.PrecedingAssistantId, terminal.Outcome, terminal.Finish, items });
        return (new(link.ProjectId, link.Id, link.SessionId, directory, NativeState(after), revision, terminal, items, DateTimeOffset.UtcNow), sources);
    }
    private async Task<ExternalInputWake> WakeInput(string consumer, Guid projectId, Guid linkId, string inputId, string revision, CancellationToken caller)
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
            if (original is not null)
            {
                AssertWakeAddress(original, link);
                if (original.Revision != revision) throw new InvalidOperationException("Есть исходное неизменяемое решение wake; читайте его receipt, не заменяйте revision.");
                return WakeReceipt(original); // Includes Recorded/NotSent/Unknown. NEVER repeat PATCH.
            }
            await DemandDirect(scope, link.SessionId, admission.Token);
            await DemandContinuationFenceAsync(link.SessionId, true, admission.Token);
            if (await (from send in db.ExternalChatSends join address in db.ExternalChats on send.LinkId equals address.Id
                where address.SessionId == link.SessionId && (send.State == "Recorded" || send.State == "Submitting" || send.State == "Waiting") select send.RequestId).AnyAsync(admission.Token))
                throw new InvalidOperationException("Есть неподтверждённая исходная отправка этой сессии.");
            var row = new StoredExternalInputWake { Consumer = consumer, ProjectId = projectId, LinkId = linkId, SessionId = link.SessionId, Directory = link.Directory, InputId = inputId, Revision = revision };
            row.Fingerprint = WakeFingerprint(row); db.ExternalInputWakes.Add(row);
            await db.SaveChangesAsync(admission.Token); // On lost response caller reads ORIGINAL item receipt, never new UUID.
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token, lifetime.ApplicationStopping);
            execution.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, 25000 - elapsed.Elapsed.TotalMilliseconds))); var token = execution.Token; var possible = false;
            try
            {
                using var read = await reads.AcquireAsync(1, token);
                if (!read.IsAcquired) throw new InvalidOperationException("ReadQueueFull");
                await using var plan = await backend.PrepareQueuedInputAsync(link.SessionId, token);
                await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(projectId, link.Directory, token);
                var start = DateTimeOffset.UtcNow; var freshClock = Stopwatch.StartNew();
                var (view, sources) = await InputSnapshot(scope, link, plan, token);
                if (view.Revision != revision || view.NativeState != "Idle" || sources.Pending.Questions.Pending != false || sources.Pending.Permissions.Pending != false ||
                    view.Terminal.Outcome != "succeeded" || view.Terminal.Finish != "stop" || !BoundaryId(view.Terminal.LatestIdleId) || !BoundaryId(view.Terminal.PrecedingAssistantId) ||
                    view.Items.Count != 1 || view.Items[0].Id != inputId || view.Items[0].Kind is not ("user" or "synthetic") || view.Items[0].Delivery != "queue" || !FreshWindow(start, freshClock))
                    throw new InvalidOperationException("ExpectedSingleQueuedInputNotClear");
                await Context(scope).DemandAsync(consumer, projectId, link.Directory, token); await DemandDirect(scope, link.SessionId, token);
                row.Phase = "Submitting"; row.Code = "Submitting"; row.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token);
                await Context(scope).DemandAsync(consumer, projectId, link.Directory, token); await DemandDirect(scope, link.SessionId, token);
                token.ThrowIfCancellationRequested();
                if (!FreshWindow(start, freshClock)) throw new InvalidOperationException("ObservationExpired");
                possible = true;
                var accepted = await plan.WakeAsync(inputId, token);
                row.Phase = accepted ? "Accepted" : "Unknown"; row.Code = accepted ? "Native204Accepted" : "NativeAcceptanceUnknown";
                row.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(token); return WakeReceipt(row);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or HttpRequestException or IOException or JsonException or KeyNotFoundException or FormatException or OperationCanceledException or DbUpdateException)
            {
                row.Phase = possible ? "Unknown" : "NotSent"; row.Code = possible ? "NativeAcceptanceUnknown" : "PreSubmitUnconfirmed"; row.UpdatedAt = DateTimeOffset.UtcNow;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await db.SaveChangesAsync(persist.Token); } catch (Exception failure) when (failure is DbUpdateException or OperationCanceledException) { row.Phase = "Unknown"; row.Code = "JournalFinalizationUnknown"; }
                return WakeReceipt(row);
            }
        }
        finally { commands.Release(); }
    }
}
