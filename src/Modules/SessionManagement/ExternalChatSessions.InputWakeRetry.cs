using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using SessionManagement.Persistence;

namespace SessionManagement;

internal sealed partial class ExternalChatSessions
{
    public Task<ExternalInputWakeRetryCheck> CheckInputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token)
    {
        ValidateInputAddress(consumer, projectId, linkId, inputId);
        return TrackContinuation(() => CheckWakeRetry(consumer, projectId, linkId, inputId, token));
    }
    public Task<ExternalInputWakeRetry> InputWakeRetryAsync(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken token)
    {
        ValidateInputAddress(consumer, projectId, linkId, inputId);
        return TrackContinuation(() => ReadWakeRetry(consumer, projectId, linkId, inputId, token));
    }
    public Task<ExternalInputWakeRetry> RetryInputWakeAsync(string consumer, Guid projectId, Guid linkId, string inputId, ExternalInputWakeRetryRequest request, CancellationToken token)
    {
        ValidateInputAddress(consumer, projectId, linkId, inputId);
        if (request?.ExpectedOriginal is not { Length: 64 } original || original.Any(c => !Uri.IsHexDigit(c)) ||
            request.ExpectedRevision is not { Length: 64 } revision || revision.Any(c => !Uri.IsHexDigit(c)) ||
            string.IsNullOrWhiteSpace(request.ApprovalReference) || request.ApprovalReference.Length > 1024 || request.ApprovalReference.Any(char.IsControl))
            throw new ArgumentException("Нужны свежие ExpectedOriginal/ExpectedRevision и ссылка на конкретное решение человека (1–1024 символа). Это audit, не разрешение.");
        return TrackContinuation(async () =>
        {
            await WakeInput(consumer, projectId, linkId, inputId, request.ExpectedRevision, token, request);
            // Return both immutable original and child receipts, not an overwritten original outcome.
            return await ReadWakeRetry(consumer, projectId, linkId, inputId, token);
        });
    }
    private static string OriginalWakeFingerprint(StoredExternalInputWake row) => InputHash(new { row.Fingerprint, row.Phase, row.Code, row.CreatedAt, row.UpdatedAt });
    private static bool ValidWakeRetry(StoredExternalInputWakeRetry row, StoredExternalInputWake original, IReadOnlyList<IInputWakeStepJournal> steps) =>
        ValidInputWake(original) && original.Phase == "NotSent" && row.OriginalFingerprint == OriginalWakeFingerprint(original) && row.Revision == original.Revision &&
        row.Consumer == original.Consumer && row.ProjectId == original.ProjectId && row.LinkId == original.LinkId && row.SessionId == original.SessionId &&
        row.InputId == original.InputId && row.Directory == original.Directory && !string.IsNullOrWhiteSpace(row.ApprovalReference) && row.ApprovalReference.Length <= 1024 &&
        ValidInputWakeSteps(row, steps);
    private async Task<StoredExternalInputWake> RetryOriginal(AsyncServiceScope scope, StoredExternalChat link, string inputId, CancellationToken token)
    {
        var db = Database(scope);
        var original = await db.ExternalInputWakes.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, token)
            ?? throw new InputWakeRejected("OriginalNotSentMissing");
        AssertWakeAddress(original, link);
        if (!ValidInputWake(original) || original.Phase != "NotSent") throw new InputWakeRejected("OriginalNotKnownNotSent");
        var steps = await db.ExternalInputWakeSteps.AsNoTracking().Where(r => r.SessionId == link.SessionId && r.InputId == inputId).OrderBy(r => r.Step).Take(3).ToListAsync(token);
        // A durable intent is not a native effect. Only terminal, integrity-checked NotSent
        // step receipts qualify; submitted, unknown, corrupt and over-budget scopes never do.
        if (!ValidInputWakeSteps(original, steps) || steps.Any(r => r.Phase != "NotSent"))
            throw new InputWakeRejected("OriginalHasSubmittedOrUnknownSteps");
        return original;
    }
    private static async Task DemandWakeWorkflowIdle(AsyncServiceScope scope, Guid projectId, string directory, CancellationToken token)
    {
        try { await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().DemandIdleAsync(projectId, directory, token); }
        catch (InvalidOperationException) { throw new InputWakeRejected("WorkflowNotIdle"); }
    }
    private async Task PrepareWakeRetry(AsyncServiceScope scope, StoredExternalChat link, StoredExternalInputWake original, CancellationToken token)
    {
        await DemandDirect(scope, link.SessionId, token);
        await using var plan = await backend.PrepareQueuedInputAsync(link.SessionId, token);
        await DemandWakeWorkflowIdle(scope, link.ProjectId, link.Directory, token);
        var start = DateTimeOffset.UtcNow; var clock = Stopwatch.StartNew();
        var (view, sources, _) = await InputSnapshot(scope, link, plan, token);
        if (view.Revision != original.Revision || !ClearWakeInput(view, sources, original.InputId) || view.Items[0].Delivery is not ("queue" or "steer"))
            throw new InputWakeRejected("OriginalInputChangedOrNotClear");
        if (!FreshWindow(start, clock)) throw new InputWakeRejected("ObservationExpired");
        // No persistence, mutation, native wake, AInbox or submitted-step reconciliation here.
    }
    private async Task<ExternalInputWakeRetryCheck> CheckWakeRetry(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var read = await reads.AcquireAsync(1, token);
        if (!read.IsAcquired) throw new InputWakeRejected("ReadQueueFull");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token);
        StoredExternalInputWake? original = null;
        try
        {
            original = await RetryOriginal(scope, link, inputId, token);
            var fingerprint = OriginalWakeFingerprint(original);
            if (await Database(scope).ExternalInputWakeRetries.AnyAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, token))
                return new(fingerprint, original.Revision, false, "ChildAlreadyExists", DateTimeOffset.UtcNow);
            await PrepareWakeRetry(scope, link, original, token);
            // Repeat original identity/CAS even on read-only projection; Ready is not caller authorization.
            var fresh = await RetryOriginal(scope, link, inputId, token);
            if (OriginalWakeFingerprint(fresh) != fingerprint) throw new InputWakeRejected("OriginalNotSentChanged");
            return new(fingerprint, original.Revision, true, "PreparedReadOnly", DateTimeOffset.UtcNow);
        }
        catch (InputWakeRejected rejected) { return new(original is null ? "" : OriginalWakeFingerprint(original), original?.Revision ?? "", false, rejected.Code, DateTimeOffset.UtcNow); }
    }
    private async Task<ExternalInputWakeRetry> ReadWakeRetry(string consumer, Guid projectId, Guid linkId, string inputId, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, stopping.Token, lifetime.ApplicationStopping); deadline.CancelAfter(TimeSpan.FromSeconds(25)); var token = deadline.Token;
        using var read = await reads.AcquireAsync(1, token);
        if (!read.IsAcquired) throw new InputWakeRejected("ReadQueueFull");
        await using var scope = scopes.CreateAsyncScope(); var link = await FindLink(scope, consumer, projectId, linkId, token); var db = Database(scope);
        var original = await RetryOriginal(scope, link, inputId, token);
        var child = await db.ExternalInputWakeRetries.AsNoTracking().SingleOrDefaultAsync(r => r.SessionId == link.SessionId && r.InputId == inputId, token)
            ?? throw new KeyNotFoundException("Исходный дочерний receipt не найден. Отсутствие не разрешает повтор POST.");
        AssertWakeAddress(child, link);
        var steps = await db.ExternalInputWakeRetrySteps.AsNoTracking().Where(s => s.SessionId == link.SessionId && s.InputId == inputId).OrderBy(s => s.Step).Take(3).ToListAsync(token);
        var receipt = WakeReceipt(child);
        if (!ValidWakeRetry(child, original, steps)) receipt = receipt with { State = "Unknown", Code = "JournalIntegrityUnknown" };
        return new(WakeReceipt(original), receipt, child.ApprovalReference); // Pure DB GET, never native calls/journal updates.
    }
}
