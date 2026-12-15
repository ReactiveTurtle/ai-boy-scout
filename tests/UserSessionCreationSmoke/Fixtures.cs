using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using SessionManagement.OpenCode;

sealed class HostFixture(string directory) : IProjectRepository, IPluginProjectAvailability, IPluginProjectContext, IPluginProjectSettings, IGitWorkspaceRegistry, IGitWorktreeSummaryReader
{
    public Project Project { get; } = Project.Create("Проект создания пользовательских сессий", directory);
    public bool Enabled = true, Idle = true, Missing;
    public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([Project]);
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(id == Project.Id ? Project : null);
    public Task AddAsync(Project project, CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([directory]);
    public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlyList<ProjectTask>?>([]);
    public Task SaveChangesAsync(CancellationToken token) => Task.CompletedTask;
    public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken token) => Task.FromResult(Enabled && plugin == "session-manager" && project == Project.Id);
    public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == Project.Id && !Missing ? Task.FromResult(directory) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid project, string path, CancellationToken token) => Idle ? Task.CompletedTask : throw new InvalidOperationException("Активный workflow: остановите его штатно.");
    public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Enabled ? new HashSet<string>() : new HashSet<string> { "session-manager" });
    public Task SetEnabledAsync(Guid project, string plugin, bool enabled, CancellationToken token) => throw new NotSupportedException();
    public Task<GitRegistrySnapshot> ReadAsync(string repository, string consumer, CancellationToken token) => Task.FromResult(new GitRegistrySnapshot(directory, DateTimeOffset.UtcNow,
        [new("Worktree", directory, true, "head", "main", true, false, false, "Existing", null)]));
    public Task<GitResourceConnection> ConnectAsync(string repository, string consumer, ConnectGitResource request, CancellationToken token) => throw new NotSupportedException();
    public Task<GitConnectionHistory> HistoryAsync(string repository, string consumer, long after, CancellationToken token) => throw new NotSupportedException();
    public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token) => Task.FromResult(new GitWorktreeListing(directory, DateTimeOffset.UtcNow,
        [new(directory, true, "head", "main", true, false, false, new("Ready", null, true, false, 0, false, null, "None", null, null, null, DateTimeOffset.UtcNow))]));
}

sealed class NativeFixture : ISessionBackend, IChatModelCatalog
{
    public readonly ConcurrentDictionary<string, JsonObject> Sessions = new();
    public bool LoseNextResponse, CorruptNextResponse, BlockNextResponse;
    public TaskCompletionSource ResponseBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int NewSessions, Creates;
    public JsonObject? LastPayload;
    public Action? AfterModelRead;
    Task<IReadOnlyList<UserChatModel>> IChatModelCatalog.ReadAsync(string directory, CancellationToken token)
    {
        AfterModelRead?.Invoke(); AfterModelRead = null;
        return Task.FromResult<IReadOnlyList<UserChatModel>>([new("fixture/chat", "Проверочная chat-модель", ["high", "fast"])]);
    }
    public async Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        Interlocked.Increment(ref Creates); LastPayload = payload.DeepClone().AsObject();
        var id = payload["id"]?.GetValue<string>() ?? "ses_fixture_" + Guid.NewGuid().ToString("N");
        var created = Sessions.GetOrAdd(id, _ =>
        {
            Interlocked.Increment(ref NewSessions);
            var row = payload.DeepClone().AsObject(); row["id"] = id;
            row["time"] = new JsonObject { ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["idle"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            return row;
        }).DeepClone().AsObject();
        if (LoseNextResponse) { LoseNextResponse = false; throw new HttpRequestException("Owned lost response after actual native creation"); }
        if (CorruptNextResponse) { CorruptNextResponse = false; created["metadata"] = new JsonObject(); }
        if (BlockNextResponse) { BlockNextResponse = false; ResponseBlocked.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        return created;
    }
    public Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token) => Task.FromResult(Sessions.TryGetValue(nativeSessionId, out var row) ? JsonNode.Parse(row.ToJsonString())!.AsObject() : null);
    public Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token) => Task.FromResult<JsonObject?>(Sessions.ContainsKey(nativeSessionId) ? new JsonObject { ["data"] = new JsonArray(), ["cursor"] = new JsonObject() } : null);
}

sealed class InboxFixture : IInboxChoiceRequests
{
    private readonly Dictionary<long, InboxChoiceRequest> entries = new();
    public bool Available = true, LoseNextResolveResponse;
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox unavailable");
        lock (entries)
        {
            var existing = entries.Values.SingleOrDefault(item => item.ExternalId == request.ExternalId);
            if (existing is not null) return Task.FromResult(existing);
            var value = new InboxChoiceRequest(entries.Count + 1, request.ExternalId, "pending", null); entries.Add(value.Id, value); return Task.FromResult(value);
        }
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Owned AInbox unavailable");
        lock (entries) return Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(entries.Values.Where(item => status is null || item.Status == status).ToArray());
    }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    {
        lock (entries) { entries[id] = entries[id] with { Status = "answered", Reply = new(optionId, null, "fixture") }; return Task.FromResult(entries[id]); }
    }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    {
        lock (entries)
        {
            if (entries[id].Reply?.OptionId != optionId) throw new InvalidOperationException(); entries[id] = entries[id] with { Status = "applied" };
            if (LoseNextResolveResponse) { LoseNextResolveResponse = false; Available = false; throw new HttpRequestException("Owned lost resolve response"); }
            return Task.CompletedTask;
        }
    }
    public Task CancelAsync(long id, CancellationToken token) => throw new NotSupportedException();
}

sealed class LostNativeResponseBackend : ISessionBackend
{
    private readonly NativeSessionBackend inner = new();
    public readonly List<(string Id, double? Created)> Results = [];
    public async Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        var result = await inner.CreateAsync(payload, token);
        Results.Add((result["id"]!.GetValue<string>(), result["time"]?["created"]?.GetValue<double>()));
        if (Results.Count == 1) throw new HttpRequestException("Owned lost response after actual native create");
        return result;
    }
    public Task<JsonObject?> ReadAsync(string id, CancellationToken token) => inner.ReadAsync(id, token);
    public Task<JsonObject?> ReadMessagesAsync(string id, int limit, string? cursor, CancellationToken token) => inner.ReadMessagesAsync(id, limit, cursor, token);
}
