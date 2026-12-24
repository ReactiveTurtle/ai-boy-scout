using System.Text.Json.Nodes;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

sealed class ContextFixture(string directory, string? otherWorktree = null) : IUserChatContext, IPluginProjectContext, IPluginProjectSettings
{
    public Guid ProjectId { get; } = Guid.NewGuid();
    public bool Enabled = true, Idle = true;
    public int PromptChecks;
    public string? BusyDirectory, UnavailableDirectory;
    public Action? AfterIdle;
    public readonly List<string> PromptDirectories = [];
    private static bool Same(string a, string? b) => b is not null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    public Task<IReadOnlyList<UserChatProject>> ProjectsAsync(string consumer, CancellationToken token) => Task.FromResult<IReadOnlyList<UserChatProject>>([new(ProjectId, "External chat fixture", Enabled, null)]);
    public Task<IReadOnlyList<UserChatDirectory>> DirectoriesAsync(string consumer, Guid project, CancellationToken token) => Task.FromResult<IReadOnlyList<UserChatDirectory>>(otherWorktree is null ? [new(directory, "main")] : [new(directory, "main"), new(otherWorktree, "feature")]);
    public Task DemandAsync(string consumer, Guid project, string path, CancellationToken token)
    {
        if (!Enabled || consumer != "development-chat" || project != ProjectId || Same(path, UnavailableDirectory) || !Same(path, directory) && !Same(path, otherWorktree)) throw new InvalidOperationException("Scope unavailable; restore the selected worktree/plugin.");
        return Task.CompletedTask;
    }
    public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == ProjectId ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid project, string path, CancellationToken token)
    {
        PromptChecks++;
        PromptDirectories.Add(path); var after = AfterIdle; AfterIdle = null; after?.Invoke();
        if (!Idle || Same(path, BusyDirectory)) throw new InvalidOperationException("В этом worktree выполняется процесс. Остановите его штатно и подтвердите повтор отправки.");
        return DemandAsync("development-chat", project, path, token);
    }
    public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Enabled ? new HashSet<string>() : new HashSet<string> { "development-chat" });
    public Task SetEnabledAsync(Guid project, string pluginId, bool enabled, CancellationToken token) { Enabled = enabled; return Task.CompletedTask; }
}
sealed class ExternalFixture(string directory) : IExternalSessionBackend
{
    public readonly Dictionary<string, JsonObject> Sessions = new();
    public readonly Dictionary<string, JsonArray> Messages = new();
    public bool Unavailable, LoseNextResponse, DoNotAdmitNext;
    public int Sends, Reads;
    public Action? AfterRead;
    public Func<string, CancellationToken, Task<JsonObject?>>? PendingIdentityRead;
    public Task<JsonObject?> ReadPendingIdentityAsync(string id, CancellationToken token) => PendingIdentityRead is { } read ? read(id, token) : ReadAsync(id, token);
    public Func<CancellationToken, Task<ExternalSessionPendingSources>>? PendingRead;
    public Func<CancellationToken, Task<ExternalSessionWorkTurnSources>>? WorkTurnRead;
    public Func<CancellationToken, Task<ExternalContractProfileInspection>>? ContractRead;
    public Task<ExternalContractProfileInspection> InspectWorkTurnContractAsync(CancellationToken token) => ContractRead is { } read ? read(token) :
        Task.FromResult(ExternalContractProfileInspection.Incomplete("InspectionNotSupported"));
    public Func<string, CancellationToken, Task<IExternalContinuationPlan>>? ContinuationPrepare;
    public Func<string, CancellationToken, Task<IExternalQueuedInputPlan>>? QueuedPrepare;
    public Task<IExternalQueuedInputPlan> PrepareQueuedInputAsync(string id, CancellationToken token) => QueuedPrepare is { } prepare ? prepare(id, token) :
        Task.FromException<IExternalQueuedInputPlan>(new NotSupportedException("Owned fixture has no queued-input adapter."));
    public Task<IExternalContinuationPlan> PrepareContinuationAsync(string id, CancellationToken token) => ContinuationPrepare is { } prepare ? prepare(id, token) :
        Task.FromException<IExternalContinuationPlan>(new NotSupportedException("Owned fixture has no continuation adapter."));
    public Task<ExternalSessionWorkTurnSources> WorkTurnFactsAsync(string id, CancellationToken token) => WorkTurnRead is { } read ? read(token) :
        Task.FromResult(new ExternalSessionWorkTurnSources(new(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported()), ExternalTerminalBoundary.NotSupported()));
    public Task<ExternalSessionPendingSources> PendingFactsAsync(string id, CancellationToken token) => PendingRead is { } read ? read(token) :
        Task.FromResult(new ExternalSessionPendingSources(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported()));
    public void Seed(string id, string? path = null, bool managed = false)
    {
        Sessions[id] = new JsonObject { ["id"] = id, ["title"] = "Существующий разговор · " + id, ["location"] = new JsonObject { ["directory"] = path ?? directory },
            ["model"] = new JsonObject { ["providerID"] = "fixture", ["id"] = "chat" }, ["time"] = new JsonObject { ["created"] = 1d, ["idle"] = 1d },
            ["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["effect"] = "ask" }),
            ["metadata"] = managed ? new JsonObject { ["ainbox"] = new JsonObject { ["createdBy"] = "todograph" } } : new JsonObject { ["external"] = true } };
        Messages[id] = new JsonArray(new JsonObject { ["id"] = "msg_seed_user", ["type"] = "user", ["time"] = new JsonObject { ["created"] = 1 }, ["text"] = "Начало разговора в OpenCode" },
            new JsonObject { ["id"] = "msg_seed_assistant", ["type"] = "assistant", ["time"] = new JsonObject { ["created"] = 2 }, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "## Сохранённый ответ\n\nИстория **прежнего** чата, без копирования в координатор." }) });
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token)
    {
        Reads++; if (Unavailable) throw new HttpRequestException("Owned native outage");
        var result = Sessions.GetValueOrDefault(id)?.DeepClone().AsObject(); AfterRead?.Invoke(); AfterRead = null;
        return Task.FromResult(result);
    }
    public Task<JsonObject> MessagesAsync(string id, string? cursor, CancellationToken token)
    {
        if (Unavailable) throw new HttpRequestException("Owned native outage");
        var messages = Messages[id]; var offset = cursor is null ? 0 : int.Parse(cursor);
        return Task.FromResult(new JsonObject { ["data"] = new JsonArray(messages.Reverse().Skip(offset).Take(30).Select(item => item!.DeepClone()).ToArray()),
            ["cursor"] = new JsonObject { ["next"] = messages.Count > offset + 30 ? (offset + 30).ToString() : null } });
    }
    public Task<bool> AdmittedAsync(string id, string messageId, string text, CancellationToken token)
    {
        if (Unavailable) throw new HttpRequestException("Owned native outage");
        var message = Messages[id].SingleOrDefault(item => item?["id"]?.GetValue<string>() == messageId);
        if (message is not null && message["text"]?.GetValue<string>() != text) throw new InvalidOperationException("Different text");
        return Task.FromResult(message is not null);
    }
    public Task SendAsync(string id, string messageId, string text, CancellationToken token)
    {
        Sends++; if (Unavailable) throw new HttpRequestException("Owned native outage");
        if (DoNotAdmitNext) { DoNotAdmitNext = false; throw new HttpRequestException("Owned failure before admission"); }
        if (!Messages[id].Any(item => item?["id"]?.GetValue<string>() == messageId))
        {
            Messages[id].Add(new JsonObject { ["id"] = messageId, ["type"] = "user", ["text"] = text, ["time"] = new JsonObject { ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } });
            Messages[id].Add(new JsonObject { ["id"] = messageId + "_reply", ["type"] = "assistant", ["time"] = new JsonObject { ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 1 },
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Продолжение той же сессии: " + text }) });
        }
        if (LoseNextResponse) { LoseNextResponse = false; throw new HttpRequestException("Owned loss after admission"); }
        return Task.CompletedTask;
    }
}
sealed class InboxFixture : IInboxChoiceRequests, IInboxNativePermissions
{
    public bool Available = true;
    public readonly Dictionary<long, InboxChoiceRequest> Choices = new();
    public InboxNativePermission? Permission;
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox outage");
        var existing = Choices.Values.SingleOrDefault(item => item.ExternalId == request.ExternalId);
        if (existing is not null) return Task.FromResult(existing);
        var value = new InboxChoiceRequest(Choices.Count + 1, request.ExternalId, "pending", null); Choices[value.Id] = value; return Task.FromResult(value);
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox outage");
        return Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(Choices.Values.ToArray());
    }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string option, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox outage");
        Choices[id] = Choices[id] with { Status = "answered", Reply = new(option, null, "fixture") }; return Task.FromResult(Choices[id]);
    }
    public Task ResolveAsync(long id, string option, string outcome, string? message, CancellationToken token)
    { Choices[id] = Choices[id] with { Status = "applied" }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { Choices[id] = Choices[id] with { Status = "cancelled" }; return Task.CompletedTask; }
    Task<IReadOnlyList<InboxNativePermission>> IInboxNativePermissions.ListAsync(string sessionId, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox outage");
        return Task.FromResult<IReadOnlyList<InboxNativePermission>>(Permission is not null && Permission.SessionId == sessionId ? [Permission] : []);
    }
    public Task<InboxNativePermission> ReplyAsync(string sessionId, long id, string decision, CancellationToken token)
    {
        if (Permission?.Id != id || Permission.SessionId != sessionId) throw new KeyNotFoundException();
        Permission = Permission with { State = "resolved", Decision = decision }; return Task.FromResult(Permission);
    }
}
sealed class DialogFixture : IDevelopmentDialog
{
    public int Sends;
    public Task<JsonObject> ReadAsync(Guid projectId, Guid? ownerId, string? directory, long? before, Guid? requestId, CancellationToken token) => Task.FromResult(new JsonObject
    {
        ["directory"] = directory, ["canSend"] = true, ["messages"] = new JsonArray(), ["assignments"] = new JsonArray(), ["notifications"] = new JsonArray(), ["runId"] = null
    });
    public Task<JsonObject> SendAsync(Guid projectId, Microsoft.AspNetCore.Http.HttpRequest request, CancellationToken token) { Sends++; throw new Exception("Native input reached coordinator"); }
    public Task<JsonObject> ControlAsync(Guid projectId, DevelopmentDialogControl request, CancellationToken token) => throw new NotSupportedException();
}
