using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using ModuleContracts.Inbox;
using TodoGraph.Api.Development;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

internal sealed class Backend : ISessionBackend, IExternalSessionBackend
{
    public ConcurrentDictionary<string, JsonObject> Sessions { get; } = new();
    public ConcurrentDictionary<string, JsonArray> History { get; } = new();
    public ConcurrentDictionary<string, JsonObject> Instructions { get; } = new();
    public int PolicyPatches;
    public bool LosePolicyResponse;
    public Task<JsonObject> MessagesAsync(string id, string? cursor, CancellationToken token) => Task.FromResult(new JsonObject { ["data"] = new JsonArray((History.GetValueOrDefault(id) ?? []).Reverse().Select(item => item?.DeepClone()).ToArray()), ["cursor"] = new JsonObject() });
    public Task<bool> AdmittedAsync(string id, string messageId, string text, CancellationToken token) => Task.FromResult(false);
    public Task SendAsync(string id, string messageId, string text, CancellationToken token) => throw new Exception("A coordinator connection must never use raw direct-send.");
    public Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        var value = payload.DeepClone().AsObject(); var id = "ses_dialogue_" + Guid.NewGuid().ToString("N"); value["id"] = id;
        Sessions[id] = value; return Task.FromResult(value.DeepClone().AsObject());
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => Task.FromResult(Sessions.TryGetValue(id, out var value) ? value.DeepClone().AsObject() : null);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => Task.FromResult<JsonObject?>(new() { ["data"] = new JsonArray() });
}

internal sealed class RoleInbox : IInboxChoiceRequests
{
    public bool Available = true;
    public Dictionary<long, InboxChoiceRequest> Requests { get; } = new();
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Controlled AInbox outage");
        var old = Requests.Values.SingleOrDefault(item => item.ExternalId == request.ExternalId);
        if (old is not null) return Task.FromResult(old);
        var saved = new InboxChoiceRequest(Requests.Count + 1, request.ExternalId, "pending", null); Requests.Add(saved.Id, saved); return Task.FromResult(saved);
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(Requests.Values.ToArray());
    public Task<InboxChoiceRequest> ReplyAsync(long id, string option, CancellationToken token)
    { Requests[id] = Requests[id] with { Status = "answered", Reply = new(option, null, "fixture") }; return Task.FromResult(Requests[id]); }
    public Task ResolveAsync(long id, string option, string outcome, string? message, CancellationToken token)
    { Requests[id] = Requests[id] with { Status = "applied" }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { Requests[id] = Requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
}

internal sealed class Transport(IServiceScopeFactory scopes, Backend backend) : ISessionTransport
{
    public string RegistrationPath => "fixture-only";
    public Uri RegisteredAddress() => new("http://fixture.invalid/");
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => Task.FromResult<INativeSessionConnection>(new Connection(Guid.Empty, "", backend));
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
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var parts = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries); var id = parts[2];
            if (parts.Length >= 6 && parts[1] == "experimental" && parts[4] == "instructions")
            {
                id = parts[3]; var entries = backend.Instructions.GetOrAdd(id, _ => new JsonObject());
                if (request.Method == HttpMethod.Put) { var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!; entries[parts[6]] = body["value"]!.DeepClone(); return new(HttpStatusCode.NoContent); }
                return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["data"] = new JsonArray(entries.Select(item => (JsonNode)new JsonObject { ["key"] = item.Key, ["value"] = item.Value?.DeepClone() }).ToArray()) }.ToJsonString(), Encoding.UTF8, "application/json") };
            }
            if (parts.Length == 4 && parts[3] is "inbox" or "form" or "permission")
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}", Encoding.UTF8, "application/json") };
            var value = backend.Sessions[id];
            if (request.Method == HttpMethod.Patch)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                value["permissions"] = body["permissions"]!.DeepClone(); backend.PolicyPatches++;
                if (backend.LosePolicyResponse) { backend.LosePolicyResponse = false; throw new HttpRequestException("Lost restrictive policy response"); }
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["data"] = value.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}

internal sealed class CoordinatorWire : ITextAgentSessions
{
    public string Decision = "reply";
    public int Sends;
    public TaskCompletionSource? Hold;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentDictionary<string, string> Answers { get; } = new();
    public string LastContract = "", LastContext = "";
    public string? LastModel, LastVariant;
    public string? LastSession;
    public Backend? NativeBackend;
    public TaskCompletionSource BrowserHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Images;
    public Task<string> AnswerWithImagesAsync(ProcessDto process, string sessionId, string messageId, string contract, string context, IReadOnlyList<OpenCodeImageInput> images, CancellationToken token)
    { Images = images.Count; return AnswerAsync(process, sessionId, messageId, contract, context, token); }
    public Task<string> CreateSessionAsync(Guid id, string role, CancellationToken token) => throw new NotSupportedException();
    public async Task<string> AnswerAsync(ProcessDto process, string sessionId, string messageId, string contract, string context, CancellationToken token)
    {
        Interlocked.Increment(ref Sends); LastSession = sessionId; LastContract = contract; LastContext = context; LastModel = process.OpenCodeModel; LastVariant = process.OpenCodeVariant; Started.TrySetResult();
        if (Hold is { } hold) await hold.Task.WaitAsync(token);
        var text = JsonNode.Parse(context)!["messages"]!.AsArray().Last()!["text"]!.GetValue<string>();
        if (text == "Удержать разбор для проверки интерфейса") await BrowserHold.Task.WaitAsync(token);
        var rich = text.Contains("ответ в Markdown");
        var answer = JsonSerializer.Serialize(new { action = Decision, reply = rich ? "# Итог\n\n**Жирный текст** и [ссылка](https://example.invalid).\n\n- Первый пункт\n- Второй пункт\n\n```cs\nvar checkedValue = true;\n```\n\n| Проверка | Итог |\n| --- | --- |\n| Markdown | Да |\n\n<script>window.unsafeChat=true</script>" : "Ответ координатора: " + Decision,
            instruction = Decision is "assign" or "stage" ? "Проверь только маркер; не повторяй выполненные действия. Верни факты проверки." : null,
            assignmentId = (long?)null, targetStageId = (Guid?)null });
        if (NativeBackend?.History.TryGetValue(sessionId, out var history) == true && !history.Any(item => item?["id"]?.GetValue<string>() == messageId))
        {
            history.Add(new JsonObject { ["id"] = messageId, ["type"] = "user", ["text"] = context });
            history.Add(new JsonObject { ["id"] = "msg_reply_" + Guid.NewGuid().ToString("N"), ["type"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer }) });
        }
        Answers[messageId] = answer; return answer;
    }
    public Task<string?> ReadAnswerAsync(string sessionId, string messageId, CancellationToken token) => Task.FromResult(Answers.GetValueOrDefault(messageId));
    public Task InterruptAsync(string sessionId, CancellationToken token) => Task.CompletedTask;
    public Task<bool> IsActiveAsync(string sessionId, CancellationToken token) => Task.FromResult(false);
}

internal sealed class ExecutorWire : IDevelopmentExecutorAgent
{
    public int Sends;
    public string? LastModel;
    public string? LastVariant;
    public TaskCompletionSource? Hold;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<DevelopmentExecutorObservation> ObserveAsync(Guid chatId, string messageId, string directory, CancellationToken token) =>
        Task.FromResult(new DevelopmentExecutorObservation(null, false));
    public Task InterruptAsync(Guid chatId, CancellationToken token) => Task.CompletedTask;
    public async Task<string> RunAsync(Guid chatId, string messageId, ProcessDto profile, string contract, string context, CancellationToken token)
    {
        Interlocked.Increment(ref Sends); LastModel = profile.OpenCodeModel; LastVariant = profile.OpenCodeVariant; Started.TrySetResult();
        if (Hold is { } hold) await hold.Task.WaitAsync(token);
        return "{\"outcome\":\"Completed\",\"summary\":\"Маркер проверен исполнителем\",\"evidence\":\"Controlled fixture; not native tools\"}";
    }
}

public class NativeWire : DispatchProxy
{
    public int StageCalls;
    public bool HumanWait;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        nameof(IOpenCodeSessionClient.ListAvailableModelsAsync) => Task.FromResult<IReadOnlyList<OpenCodeModelOption>>([new("fixture/model", "Fixture", "fixture", ["careful"]), new("fixture/other", "Other fixture", "fixture", ["fast"])]),
        nameof(IOpenCodeSessionClient.ListPendingInboxItemsAsync) => Task.FromResult<IReadOnlyList<OpenCodeInboxItem>>([]),
        nameof(IOpenCodeSessionClient.IsSessionWaitingAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.GetSessionActivityAsync) => Task.FromResult(new OpenCodeSessionActivity(null, null, null, [])),
        nameof(IOpenCodeSessionClient.IsStageWorkCompletedAsync) or nameof(IOpenCodeSessionClient.HasStageResultRequestAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.TryReadCompletedStageResultAsync) => Task.FromResult<ProcessStageResult?>(null),
        nameof(IOpenCodeSessionClient.UpdateSessionTitleAsync) or nameof(IOpenCodeSessionClient.AbortSessionAsync) or nameof(IOpenCodeSessionClient.AbortReviewSessionsAsync) => Task.CompletedTask,
        nameof(IOpenCodeSessionClient.CreateStageExecutionSessionAsync) => Task.FromResult(OpenCodeChatReference.Create("ses_stage_fixture", "http://fixture/chat")),
        nameof(IOpenCodeSessionClient.AddTaskLogContextAsync) or nameof(IOpenCodeSessionClient.AddUserCommentAsync) => Task.FromResult(false),
        nameof(IOpenCodeSessionClient.PromptStageAsync) => Stage(),
        _ => throw new NotSupportedException(method.Name)
    };
    private Task<ProcessStageResult> Stage()
    {
        Interlocked.Increment(ref StageCalls);
        return Task.FromResult(new ProcessStageResult(null, null, HumanWait ? "Выберите дальнейшее действие" : null, "Результат штатного этапа", null));
    }
}
