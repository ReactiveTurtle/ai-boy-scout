using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions.Transport;

/// <summary>SessionManagement provider adapter only. Never imported into plugin DI.</summary>
public interface IExternalSessionBackend
{
    Task<IExternalQueuedInputPlan> PrepareQueuedInputAsync(string sessionId, CancellationToken token) =>
        Task.FromException<IExternalQueuedInputPlan>(new NotSupportedException("QueuedInputNotSupported"));
    /// <summary>Source schema metadata only; no session read/send, arbitrary URL or raw schema export.</summary>
    Task<ExternalContractProfileInspection> InspectWorkTurnContractAsync(CancellationToken token) =>
        Task.FromResult(ExternalContractProfileInspection.Incomplete("InspectionNotSupported"));
    /// <summary>Owner-only prepared target; never imports a transport/client into plugin DI. No service/session creation.</summary>
    Task<IExternalContinuationPlan> PrepareContinuationAsync(string sessionId, CancellationToken token) =>
        Task.FromException<IExternalContinuationPlan>(new NotSupportedException("ConditionalContinuationNotSupported"));
    /// <summary>Bounded before/after newest-prefix plus pending observations. No legacy history/transport fallback.</summary>
    Task<ExternalSessionWorkTurnSources> WorkTurnFactsAsync(string sessionId, CancellationToken token) =>
        Task.FromResult(new ExternalSessionWorkTurnSources(new(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported()), ExternalTerminalBoundary.NotSupported()));
    /// <summary>Full, bounded identity frame for pending observations only. Legacy ReadAsync is not coverage evidence.</summary>
    Task<JsonObject?> ReadPendingIdentityAsync(string sessionId, CancellationToken token) =>
        Task.FromException<JsonObject?>(new NotSupportedException("PendingIdentityNotSupported"));
    Task<ExternalSessionPendingSources> PendingFactsAsync(string sessionId, CancellationToken token) =>
        Task.FromResult(new ExternalSessionPendingSources(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported()));
    Task<JsonObject?> ReadAsync(string sessionId, CancellationToken token);
    Task<JsonObject> MessagesAsync(string sessionId, string? cursor, CancellationToken token);
    Task<bool> AdmittedAsync(string sessionId, string messageId, string text, CancellationToken token);
    Task SendAsync(string sessionId, string messageId, string text, CancellationToken token);
}

/// <summary>Owner-adapter observations only. Never imported into plugin DI.</summary>
public sealed record ExternalSessionPendingSources(ExternalPendingSource Questions, ExternalPendingSource Permissions, ExternalPendingSource QueuedInput);
public sealed record ExternalSessionWorkTurnSources(ExternalSessionPendingSources Pending, ExternalTerminalBoundary Terminal);

/// <summary>Bound to ONE native session/connection/schema until disposed. No late discovery between final facts and first POST.</summary>
public interface IExternalContinuationPlan : IAsyncDisposable
{
    Task<JsonObject?> IdentityAsync(CancellationToken token);
    Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken token);
    Task<ExternalContinuationWitness?> SubmitAsync(string nativeMessageId, string text, CancellationToken token);
    Task<ExternalContinuationWitness?> ObserveAsync(string nativeMessageId, string text, CancellationToken token);
}
public sealed record ExternalContinuationWitness(string NativeMessageId, string Source);
/// <summary>SessionManagement-only connection-bound adapter. No new input, text, permissions or transport export.</summary>
public interface IExternalQueuedInputPlan : IAsyncDisposable
{
    Task<JsonObject?> IdentityAsync(CancellationToken token);
    Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken token);
    Task<IReadOnlyList<ExternalQueuedInputSnapshot>> InputsAsync(CancellationToken token);
    Task<bool> QueueAsync(string originalInputId, CancellationToken token);
    Task<bool> WakeAsync(string originalInputId, CancellationToken token);
}
/// <summary>Owner-only expected opposite-delivery projection; never exports the original payload.</summary>
public sealed record ExternalQueuedInputSnapshot(ExternalQueuedInput Item, ExternalQueuedInput Queued);
