using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions.Transport;

// Host adapter boundary only. Feature/entity contracts use IChatSessions and internal ChatId.
public interface ISessionBackend
{
    Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token);
    Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token);
    Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token);
}

// Compatibility bridge for old internal wire consumers. Creation is still owned and registered
// by the module, while the bridge preserves their native-ID response until entity migration.
public interface IRegisteredSessionFactory
{
    Task<JsonObject> CreateNativeAsync(JsonObject payload, CancellationToken token);
}

public interface INativeSessionConnection : IDisposable
{
    HttpClient Client { get; }
    string Version { get; }
    int ProcessId { get; }
}

// Ephemeral adapter-only identity. New entities persist ChatId, never this native ID.
public interface IRegisteredChatConnection : INativeSessionConnection
{
    Guid ChatId { get; }
    string NativeSessionId { get; }
}

// Implemented by SessionManagement, consumed by other modules only through this boundary.
// Native wire access remains available to legacy adapters during the ChatId migration.
public interface ISessionTransport
{
    string RegistrationPath { get; }
    Uri RegisteredAddress();
    Task<INativeSessionConnection> ConnectAsync(CancellationToken token);
    Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token);
    HttpMessageHandler CreateProtocolHandler();
}
