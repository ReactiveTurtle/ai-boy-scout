using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions.Transport;

/// <summary>SessionManagement provider adapter only. Never imported into plugin DI.</summary>
public interface IExternalSessionBackend
{
    Task<JsonObject?> ReadAsync(string sessionId, CancellationToken token);
    Task<JsonObject> MessagesAsync(string sessionId, string? cursor, CancellationToken token);
    Task<bool> AdmittedAsync(string sessionId, string messageId, string text, CancellationToken token);
    Task SendAsync(string sessionId, string messageId, string text, CancellationToken token);
}
