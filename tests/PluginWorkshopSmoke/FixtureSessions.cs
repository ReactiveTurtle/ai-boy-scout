using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

internal sealed class Backend : ISessionBackend
{
    public ConcurrentDictionary<string, JsonObject> Sessions { get; } = new();
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        var value = payload.DeepClone().AsObject(); var id = "ses_workshop_" + Guid.NewGuid().ToString("N"); value["id"] = id;
        Sessions[id] = value; return Task.FromResult(value.DeepClone().AsObject());
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => Task.FromResult(Sessions.TryGetValue(id, out var value) ? value.DeepClone().AsObject() : null);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => Task.FromResult<JsonObject?>(new() { ["data"] = new JsonArray() });
}

internal sealed class Transport(IServiceScopeFactory scopes, Backend backend) : ISessionTransport
{
    public string RegistrationPath => "fixture-only";
    public Uri RegisteredAddress() => new("http://fixture.invalid/");
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public async Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        using var db = new SqliteConnection(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.GetConnectionString());
        await db.OpenAsync(token); using var command = db.CreateCommand();
        command.CommandText = "SELECT OpenCodeSessionId FROM chats WHERE ChatId = $id"; command.Parameters.AddWithValue("$id", chatId.ToString().ToUpperInvariant());
        var native = (string?)await command.ExecuteScalarAsync(token) ?? throw new KeyNotFoundException();
        return new Connection(chatId, native, backend);
    }
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    private sealed class Connection(Guid chatId, string native, Backend backend) : IRegisteredChatConnection
    {
        public HttpClient Client { get; } = new(new Handler(backend)) { BaseAddress = new("http://fixture.invalid/") };
        public string Version => "fixture"; public int ProcessId => 1; public Guid ChatId => chatId; public string NativeSessionId => native;
        public void Dispose() => Client.Dispose();
    }
    private sealed class Handler(Backend backend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var id = request.RequestUri!.Segments.Last(); var value = backend.Sessions[id];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["data"] = value.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json") });
        }
    }
}

public class NativeWire : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        nameof(IOpenCodeSessionClient.ListAvailableModelsAsync) => Task.FromResult<IReadOnlyList<OpenCodeModelOption>>([new("fixture/model", "Fixture", "fixture", ["careful"])]),
        nameof(IOpenCodeSessionClient.ListPendingInboxItemsAsync) => Task.FromResult<IReadOnlyList<OpenCodeInboxItem>>([]),
        nameof(IOpenCodeSessionClient.IsSessionWaitingAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.GetSessionActivityAsync) => Task.FromResult(new OpenCodeSessionActivity(null, null, null, [])),
        nameof(IOpenCodeSessionClient.IsStageWorkCompletedAsync) or nameof(IOpenCodeSessionClient.HasStageResultRequestAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.TryReadCompletedStageResultAsync) => Task.FromResult<ProcessStageResult?>(null),
        nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync) or nameof(IOpenCodeSessionClient.AbortSessionAsync) or nameof(IOpenCodeSessionClient.AbortReviewSessionsAsync) => Task.CompletedTask,
        _ => throw new NotSupportedException(method.Name)
    };
}
