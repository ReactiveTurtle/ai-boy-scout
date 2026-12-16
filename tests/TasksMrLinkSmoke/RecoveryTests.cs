using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.TasksPlugin;

static class RecoveryTests
{
    internal static async Task Run(string output)
    {
        var config = new ConfigurationManager { ["Plugins:DataDirectory"] = output, ["JIRA_BASE_URL"] = "https://jira.example", ["JIRA_TOKEN"] = "fixture-not-a-secret" };
        var store = new TaskStore(config); var now = DateTimeOffset.UtcNow; var project = Guid.NewGuid();
        var account = new JiraAccount("https://jira.example", "me", "me", "Me");
        store.Change(null, state => (state with { Monitor = new(true, 1, now, account,
            [new(new("42", "TASK-42", "Test", "1", "Open", "me", "me", "Me", now), now, now)], "refresh", 0, now, now) }, true));
        var jira = new JiraFixture(); using var http = new HttpClient(jira); using var gate = new JiraReadGate(); using var mrBudget = new JiraMrAdmission(); using var budget = new JiraMrRecoveryAdmission();
        var registry = new JiraRegistry(store); var settings = new JiraSettings(store, config, new EphemeralDataProtectionProvider(), http, gate);
        var api = new OwnerFixture { Available = false }; var reads = new JiraMrWorktrees(registry, new(settings, gate, http), new(store, api), api, mrBudget);
        var inbox = new RecoveryInbox(); var preferences = new RecoverySettings();
        JiraMrRecoveryService Service() => new(registry, reads, inbox, preferences, budget);
        var service = Service(); var checks = new List<string>();
        void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks.Add(label); }
        async Task Fail(Func<Task> action, string label)
        {
            try { await action(); } catch (Exception error) when (error is ArgumentException or JiraReadFailure or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException or IOException or OperationCanceledException) { checks.Add(label); return; }
            throw new Exception("Expected failure: " + label);
        }
        void Due() => store.Change(null, state => (state with { MrRecoveries = state.MrRecoveries!.Select(row => row with { NextAt = DateTimeOffset.MinValue }).ToList() }, true));
        StartJiraMrRecovery StartInput() => new(Guid.NewGuid(), 0, new("candidates", OwnerFixture.Url));
        var input = StartInput(); var started = (await service.Start(project, "42", input, default)).Recovery!;
        Check(started.State == "WaitingDecision" && started.Problem?.DecisionId is null && started.Target == input.Target, "context/question is durable and returned before Inbox publication");
        Check((await service.Start(project, "42", input, default)).Recovery!.RequestId == input.RequestId, "same original UUID replay reuses recovery");
        Check((await service.Start(project, "42", StartInput(), default)).Recovery!.RequestId == input.RequestId, "second tab same pending target reuses request instead of duplicate");
        inbox.Offline = true; Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.Problem!.Delivery == "Undelivered", "offline Inbox remains actionable undelivered, never accepted locally");
        inbox.Offline = false; Due(); await service.Tick(default); var waiting = service.Read(project, "42").Recovery!; var id = waiting.Problem!.DecisionId!.Value;
        Check(inbox.Requests.Count == 1 && waiting.State == "WaitingDecision", "delivery retry uses one stable external request");
        Check(inbox.LastPublished!.Message.Contains("не меняет связь") && inbox.LastPublished.Options.Count == 3, "scope/consequences and continue/defer/cancel choices are delivered");
        await Fail(() => service.Reply(project, "42", input.RequestId, new(Guid.NewGuid(), id + 99, "retry"), default), "wrong decision ID rejected before Inbox reply");
        await Fail(() => service.Reply(Guid.NewGuid(), "42", input.RequestId, new(Guid.NewGuid(), id, "retry"), default), "cross-project original rejected");
        // Simulates a response from Telegram/another AInbox client, not local authority.
        inbox.Answer(id, "retry", "telegram"); api.Available = true; Due(); await Service().Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Ready" && api.Reads > 0, "external reply consumed after recreated service; original conditions actually re-read");
        Check(inbox.Outcomes.Last() == "applied", "AInbox receives supported applied outcome");
        api.Available = false; input = StartInput(); await service.Start(project, "42", input, default); Due(); await service.Tick(default);
        waiting = service.Read(project, "42").Recovery!; id = waiting.Problem!.DecisionId!.Value; var beforeCancel = api.Reads;
        await service.Reply(project, "42", input.RequestId, new(Guid.NewGuid(), id, "cancel"), default); Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Canceled" && api.Reads == beforeCancel, "cancel does not re-run original read");
        await Fail(() => service.Command(project, "42", input.RequestId, new(Guid.NewGuid(), "resume"), default), "cancelled request cannot auto-resume");
        input = StartInput(); await service.Start(project, "42", input, default); Due(); await service.Tick(default);
        id = service.Read(project, "42").Recovery!.Problem!.DecisionId!.Value;
        inbox.Answer(id, "defer", "web"); Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Deferred", "defer persists without automatic restart");
        api.Available = true; await service.Command(project, "42", input.RequestId, new(Guid.NewGuid(), "resume"), default);
        Check(service.Read(project, "42").Recovery!.State == "Ready", "explicit deferred resume rechecks original read");
        api.Available = false; input = StartInput(); await service.Start(project, "42", input, default); Due(); await service.Tick(default);
        id = service.Read(project, "42").Recovery!.Problem!.DecisionId!.Value; var reply = new SearchReply(Guid.NewGuid(), id, "retry");
        inbox.LoseReplyAck = true; await Fail(() => service.Reply(project, "42", input.RequestId, reply, default), "lost reply ACK retains original durable reply intent");
        Check(store.Read(null, state => state.MrRecoveries!.Last().ReplyIntent?.RequestId) == reply.RequestId, "unknown reply RequestId survives owner restart");
        api.Available = true; inbox.LoseResolveAck = true; Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "WaitingDecision" && service.Read(project, "42").Recovery!.ReplyPending, "unknown Resolve outcome not represented as applied locally; reply fenced");
        Due(); await Service().Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Ready" && inbox.Requests.Count == 4, "same addressed request reconciles unknown outcome without duplicate");
        api.Available = false; input = StartInput(); await service.Start(project, "42", input, default); Due(); await service.Tick(default);
        id = service.Read(project, "42").Recovery!.Problem!.DecisionId!.Value;
        store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 1 }).ToList() } }, true));
        inbox.Answer(id, "retry", "telegram"); api.Available = true; var beforeStale = api.Reads; Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Blocked" && api.Reads == beforeStale && inbox.Outcomes.Last() == "rejected", "changed link precondition blocks retry before owner read; supported rejected outcome");
        store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 0 }).ToList() } }, true));
        api.Available = false; input = StartInput(); await service.Start(project, "42", input, default);
        preferences.Disabled = true; var published = inbox.PublishCalls; Due(); await Fail(() => service.Tick(default), "disabled tasks guards worker");
        Check(inbox.PublishCalls == published, "disabled project does not publish to Inbox or bypass owner"); preferences.Disabled = false;
        inbox.Hold = true; Due(); using var cancel = new CancellationTokenSource(); var held = service.Tick(cancel.Token); await inbox.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Fail(() => service.Start(project, "42", input, default), "API and worker share one bounded recovery slot");
        cancel.Cancel(); await Fail(() => held, "worker cancellation releases recovery slot"); inbox.Hold = false;
        await service.Start(project, "42", input, default); checks.Add("original request replay succeeds after cancellation");
        Due(); await service.Tick(default); id = service.Read(project, "42").Recovery!.Problem!.DecisionId!.Value;
        inbox.Answer(id, "cancel", "web"); Due(); await service.Tick(default);
        input = StartInput(); await service.Start(project, "42", input, default); var beforeObsoletePublish = inbox.PublishCalls;
        store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 1 }).ToList() } }, true));
        Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Blocked" && inbox.PublishCalls == beforeObsoletePublish, "changed context rechecked before first external publication");
        store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 0 }).ToList() } }, true));
        input = StartInput(); api.Available = false; await service.Start(project, "42", input, default); Due(); await service.Tick(default);
        id = service.Read(project, "42").Recovery!.Problem!.DecisionId!.Value;
        api.Available = true; jira.NoLinks = true; inbox.Answer(id, "retry", "telegram"); Due(); await service.Tick(default);
        Check(service.Read(project, "42").Recovery!.State == "Blocked" && inbox.Outcomes.Last() == "rejected", "removed Jira MR link rejects obsolete retry rather than blaming AInbox delivery");
        jira.NoLinks = false; api.Available = false;
        await Fail(() => service.Start(project, "42", new(Guid.NewGuid(), 0, new("candidates", "https://git.example/document")), default), "non-MR URL rejected before durable request even when owner unavailable");
        await Fail(() => service.Start(project, "42", new(Guid.NewGuid(), 0, new("candidates", "https://git.example/group/repo/-/merge_requests/not-an-id")), default), "non-numeric MR URL rejected before durable request");
        var final = store.Read(null, state => state.Monitor!.Items.Single());
        Check(final.Worktree is null && final.WorktreeRevision == 0, "all recovery decisions leave user link unchanged");
        await File.WriteAllTextAsync(Path.Combine(output, "checks.json"), System.Text.Json.JsonSerializer.Serialize(checks));
        Console.WriteLine("PASS addressed MR recovery production-source fixtures: " + checks.Count);
    }
}
sealed class RecoverySettings : IPluginProjectSettings
{
    internal bool Disabled;
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "tasks" } : new HashSet<string>());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new Exception("Recovery must not enable plugins.");
}
sealed class RecoveryInbox : IInboxChoiceRequests
{
    internal bool Offline, LoseReplyAck, LoseResolveAck, Hold; internal int PublishCalls;
    internal Dictionary<string, InboxChoiceRequest> Requests = []; internal List<string> Outcomes = []; internal PublishChoiceRequest? LastPublished;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        PublishCalls++; LastPublished = request; if (Offline) throw new HttpRequestException("fixture offline");
        if (Hold) { Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); }
        if (!Requests.TryGetValue(request.ExternalId, out var saved)) Requests.Add(request.ExternalId, saved = new(Requests.Count + 1, request.ExternalId, "pending", null));
        return saved;
    }
    internal void Answer(long id, string option, string channel)
    {
        var row = Requests.Values.Single(row => row.Id == id); Requests[row.ExternalId] = row with { Reply = new(option, null, channel), Status = "answered" };
    }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    {
        Answer(id, optionId, "tasks"); if (LoseReplyAck) { LoseReplyAck = false; throw new IOException("fixture lost ACK"); }
        return Task.FromResult(Requests.Values.Single(row => row.Id == id));
    }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    {
        if (outcome is not ("applied" or "rejected")) throw new Exception("Unsupported AInbox outcome.");
        Outcomes.Add(outcome); if (LoseResolveAck) { LoseResolveAck = false; throw new IOException("fixture lost Resolve ACK"); }
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => throw new Exception("No broad list needed.");
    public Task CancelAsync(long id, CancellationToken token)
    {
        var saved = Requests.Values.Single(row => row.Id == id);
        if (saved.Reply is not null) throw new Exception("An existing addressed human reply must not be overwritten by system cancellation.");
        Requests[saved.ExternalId] = saved with { Status = "canceled" }; return Task.CompletedTask;
    }
}
