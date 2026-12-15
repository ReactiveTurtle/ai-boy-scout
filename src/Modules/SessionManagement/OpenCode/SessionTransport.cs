using ModuleContracts.Sessions.Transport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SessionManagement.Persistence;

namespace SessionManagement.OpenCode;

internal sealed class SessionTransport(IRegisteredSessionFactory sessions, IServiceScopeFactory scopes) : ISessionTransport
{
    public string RegistrationPath => OpenCodeSharedServiceConnection.RegistrationPath;
    public Uri RegisteredAddress() => OpenCodeSharedServiceConnection.RegisteredAddress();
    public async Task<INativeSessionConnection> ConnectAsync(CancellationToken token) =>
        await OpenCodeSharedServiceConnection.ConnectAsync(RegistrationPath, token);
    public async Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<SessionDbContext>().Chats.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ChatId == chatId, token) ?? throw new KeyNotFoundException("Чат не зарегистрирован.");
        var connection = await OpenCodeSharedServiceConnection.ConnectAsync(RegistrationPath, token);
        return new RegisteredChatConnection(chatId, entry.OpenCodeSessionId, connection);
    }
    public HttpMessageHandler CreateProtocolHandler() => new RegisteredSessionProtocolHandler(sessions, RegistrationPath);

    private sealed class RegisteredChatConnection(Guid chatId, string nativeId, INativeSessionConnection connection) : IRegisteredChatConnection
    {
        public Guid ChatId => chatId;
        public string NativeSessionId => nativeId;
        public HttpClient Client => connection.Client;
        public string Version => connection.Version;
        public int ProcessId => connection.ProcessId;
        public void Dispose() => connection.Dispose();
    }
}
