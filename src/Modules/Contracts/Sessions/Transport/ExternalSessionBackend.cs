using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions.Transport;

/// <summary>SessionManagement provider adapter only. Never imported into plugin DI.</summary>
public interface IExternalSessionBackend
{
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
