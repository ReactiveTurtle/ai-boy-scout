using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.TasksPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1) throw new Exception("Use invoke-verify.ps1 + NEW output.");
var output = Path.GetFullPath(args[0]); if (Directory.Exists(output)) throw new Exception("Output must be new."); Directory.CreateDirectory(output);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var token = deadline.Token;
var results = new List<string>();
await using (var f = new Fixture(Path.Combine(output, "normal")))
{
    var id = Guid.NewGuid(); var input = f.Input(id);
    await f.Start("1", input); await f.Start("1", input);
    await MustFail<InvalidOperationException>(() => f.Start("1", input with { ExpectedRevision = 1 }));
    await MustFail<UnauthorizedAccessException>(() => f.Start("1", input, f.Other));
    await MustFail<KeyNotFoundException>(() => f.Use(search => Task.FromResult(search.Read(f.Other, "1", id))));
    Check(f.Chats.Creates == 0 && f.Runs.Submits == 0, "Enqueue started AI.");
    await f.Tick(token); var status = f.Read("1");
    Check(status.State == "Completed" && status.Candidates.Count == 1 && status.Candidates[0].Directory == f.TreePath, "Candidate mapping failed.");
    Check(f.Chats.Creates == 1 && f.Runs.Submits == 1 && f.Runs.Last!.Tools.Count == 0 && f.Runs.Last.InterruptOnFailure, "No-tools/fences not transmitted.");
    Check(!f.Runs.Last!.Context.Contains("stable-account") && !f.Runs.Last.Context.Contains("jira.invalid") && !f.Runs.Last.Context.Contains("other-issue-secret"), "Unneeded Jira context leaked.");
    Check(f.Runs.Last!.Instructions == WorktreeSearchService.Instructions && f.Runs.Last.Context.Contains("TASK-1") && f.Runs.Last.Context.Contains("feature/TASK-1"), "Instructions/context not passed before input.");
    Check(f.Store.Read(null, s => s.Monitor!.Items[0].Worktree is null && s.Monitor.Items[0].WorktreeRevision == 0), "Search linked automatically.");
    await f.Link("1", 0); await MustFail<InvalidOperationException>(() => f.Link("1", status.ExpectedRevision));
    f.Catalog.TreeAvailable = false; await MustFail<InvalidOperationException>(() => f.Link("1", 1));
    results.Add("explicit enqueue/replay/foreign project/no-tools/context/candidate mapping/no auto-link/catalog+CAS");
}
foreach (var answer in new[] { "{\"candidates\":[{\"id\":999,\"reason\":\"foreign\"}]}", "{\"candidates\":[{\"id\":0,\"reason\":\"one\"},{\"id\":0,\"reason\":\"duplicate\"}]}", "{\"candidates\":[],\"link\":true}", "{\"candidates\":[],\"candidates\":[]}", "{\"candidates\":[{\"id\":0,\"reason\":\"ok\",\"directory\":\"foreign\"}]}", "not JSON" })
{
    await using var f = new Fixture(Path.Combine(output, "invalid-" + Guid.NewGuid().ToString("N"))); f.Runs.Answer = answer;
    await f.Start("1", f.Input()); await f.Tick(token);
    Check(f.Read("1").State == "Failed" && f.Read("1").Candidates.Count == 0 && f.Runs.Submits == 1, "Invalid AI output accepted/retried.");
}
results.Add("strict JSON/unknown IDs/duplicate IDs/unknown or duplicate fields rejected");
await using (var f = new Fixture(Path.Combine(output, "empty")))
{
    f.Runs.Answer = "{\"candidates\":[]}"; await f.Start("1", f.Input()); await f.Tick(token);
    Check(f.Read("1").State == "Completed" && f.Read("1").Candidates.Count == 0, "Empty answer treated as failure.");
    f.Catalog.TreeAvailable = false; await f.Start("2", f.Input()); await f.Tick(token);
    Check(f.Read("2").State == "Completed" && f.Chats.Creates == 1, "Empty catalog started AI.");
    results.Add("empty candidates and empty catalog distinct from source failure");
}
await using (var f = new Fixture(Path.Combine(output, "recovery")))
{
    f.Runs.LoseSubmitAck = true; var original = f.Input(); await f.Start("1", original); await f.Tick(token);
    Check(f.Read("1").State == "WaitingDecision" && f.Chats.Creates == 1 && f.Runs.Submits == 1, "Uncertain submission not retained.");
    var firstRun = f.Runs.Last!; var p = f.Read("1").Problem!;
    f.Inbox.LoseReplyAck = true; f.Inbox.LoseResolveAck = true;
    var reply = new SearchReply(Guid.NewGuid(), p.DecisionId!.Value, "retry");
    await MustFail<HttpRequestException>(() => f.Use(search => search.Reply(f.Project, "1", original.RequestId, reply, token)));
    f.Restart(); f.Profiles.Model = "fixture/other-model";
    await f.Tick(token); Check(f.Read("1").State == "WaitingDecision", "Lost resolve ACK applied locally early.");
    await f.Tick(token); Check(f.Read("1").State == "Queued", "Saved decision did not reconcile.");
    await f.Use(search => search.Reply(f.Project, "1", original.RequestId, reply, token));
    await f.Tick(token);
    Check(f.Read("1").State == "Completed" && f.Chats.Creates == 1 && f.Runs.Submits == 1 && f.Inbox.Replies == 1, "Recovery resent create/prompt/reply.");
    Check(f.Runs.Last!.MaySubmit == false && f.Runs.Last.Model == firstRun.Model && f.Runs.Last.ChatId == firstRun.ChatId && f.Runs.Last.InputId == firstRun.InputId && f.Runs.Last.Context == firstRun.Context, "Recovery changed pinned input/model/context.");
    Check(f.Inbox.Applied == 1 && f.Inbox.ResolveCalls == 2, "Addressed applied resolution not idempotent.");
    results.Add("lost submit/reply/resolve ACK + service/store restart: same chat/input/model, no replacement submit/reply");
}
await using (var f = new Fixture(Path.Combine(output, "unknown-create")))
{
    f.Chats.LoseAck = true; var input = f.Input(); await f.Start("1", input); await f.Tick(token);
    var external = f.Inbox.LastExternal; await f.Decide("1", "retry", token); await f.Tick(token); await f.Tick(token);
    Check(f.Chats.Creates == 1 && f.Runs.Submits == 0 && f.Read("1").State == "WaitingDecision", "Unknown create spawned replacement.");
    Check(f.Inbox.LastExternal != external, "New blockage reused immutable AInbox request with changed content.");
    await f.Decide("1", "cancel", token); await f.Tick(token); Check(f.Read("1").State == "Canceled", "Addressed cancellation not applied.");
    results.Add("unknown create never replaced; separate incidents keep immutable addressed payloads; cancel");
}
await using (var f = new Fixture(Path.Combine(output, "disabled")))
{
    await f.Start("1", f.Input()); f.Availability.Enabled = false; await f.Tick(token);
    Check(f.Chats.Creates == 0 && f.Inbox.Publishes == 0 && f.Read("1").State == "WaitingDecision", "Disabled plugin bypassed admission.");
    f.Availability.Enabled = true; await f.Tick(token); await f.Decide("1", "defer", token); await f.Tick(token);
    Check(f.Read("1").State == "Deferred", "Defer not retained.");
    await f.Use(search => search.Command(f.Project, "1", f.Read("1").RequestId, new(Guid.NewGuid(), "resume"), token)); await f.Tick(token);
    Check(f.Read("1").State == "Completed", "Explicit resume did not continue.");
    results.Add("disabled admission/no AInbox bypass; pending/defer/explicit resume");
}
await using (var f = new Fixture(Path.Combine(output, "source")))
{
    f.Catalog.Loaded = false; await f.Start("1", f.Input()); await f.Tick(token);
    Check(f.Read("1").State == "WaitingDecision" && f.Chats.Creates == 0 && f.Read("1").Candidates.Count == 0, "Missing catalog reported empty success.");
    f.Catalog.Loaded = true; await f.Decide("1", "retry", token); await f.Tick(token); await f.Tick(token);
    Check(f.Read("1").State == "Completed", "Catalog recovery failed.");
    results.Add("source failure preserved as addressed wait, recovery rechecks source");
}
await using (var f = new Fixture(Path.Combine(output, "concurrency")))
{
    f.Runs.Hold = true; await f.Start("1", f.Input()); var tick = f.Tick(token);
    await f.Runs.Entered.Task.WaitAsync(token);
    // Independent API requests and explicit ticks share a single resource owner.
    var queued = Enumerable.Range(2, 8).Select(n => Task.Run(() => f.Start(n.ToString(), f.Input()), token)).ToArray();
    await Task.WhenAll(queued); await MustFail<InvalidOperationException>(() => f.Start("10", f.Input()));
    await f.Tick(token); Check(f.Runs.Active == 1 && f.Runs.MaxActive == 1 && f.Chats.Creates == 1, "Concurrent tick bypassed shared admission.");
    Check(f.Read("2").State == "Queued", "Waiting request displayed as running.");
    var cancel = new SearchCommand(Guid.NewGuid(), "cancel"); var id = f.Read("1").RequestId;
    await f.Use(search => search.Command(f.Project, "1", id, cancel, token)); await tick;
    Check(f.Read("1").State == "Canceled" && f.Runs.Active == 0 && f.Runs.Interrupted == 1, "Active cancellation did not drain before slot release.");
    await f.Use(search => search.Command(f.Project, "1", id, cancel, token));
    var queuedOrder = f.Store.Read(null, s => s.Searches!.Where(row => row.State == "Queued").OrderBy(row => row.CreatedAt).Select(row => row.IssueId).ToArray());
    f.Runs.Hold = false; await f.Tick(token); Check(f.Read(queuedOrder[0]).State == "Completed" && queuedOrder.Skip(1).All(id => f.Read(id).State == "Queued"), "First completed portion hidden behind queued batch or FIFO order changed.");
    Check(f.Runs.MaxActive == 1, "Active limit exceeded.");
    results.Add("one active across API/worker ticks/eight queued/backpressure/cancel/drain/early per-job result");
}
await using (var f = new Fixture(Path.Combine(output, "stale-link")))
{
    f.Runs.Hold = true; await f.Start("1", f.Input()); var tick = f.Tick(token); await f.Runs.Entered.Task.WaitAsync(token);
    await f.Link("1", 0); f.Runs.Release.TrySetResult(); await tick;
    Check(f.Read("1").State == "WaitingDecision" && f.Read("1").Candidates.Count == 0 && f.Store.Read(null, s => s.Monitor!.Items[0].WorktreeRevision == 1), "Stale AI result replaced newer link.");
    results.Add("late AI result cannot replace new manual link");
}
await using (var f = new Fixture(Path.Combine(output, "paging")))
{
    f.Store.Change(null, state =>
    {
        var source = state.Monitor!.Items[0]; var rows = Enumerable.Range(1, 67).Select(n => source with
        { Issue = source.Issue with { Id = n.ToString(), Key = "TASK-" + n, Title = n == 60 ? "Needle beyond first page" : "Title " + n,
            StatusId = n % 2 == 0 ? "open" : "done", Status = n % 2 == 0 ? "Открыто" : "Закрыто", AssigneeKey = n > 62 ? "other" : source.Issue.AssigneeKey } }).ToList();
        return (state with { Monitor = state.Monitor with { Items = rows }, Statuses = new(1, [new("open", "Открыто", "#123456"), new("done", "Закрыто", "#654321")]) }, true);
    });
    var pages = new JiraBoardPage(f.Store, new MonitorWork());
    f.Store.Change(null, state => (state with { Searches = [
        new(Guid.NewGuid(), f.Project, "2", "TASK-2", "Title", "stable-account", "https://jira.invalid", 0, "PRIVATE-CONTEXT-PATH", "private-model", "high", "digest", DateTimeOffset.UtcNow, State: "Completed", Trees: [new(0, "PRIVATE-CONTEXT-PATH", "private-branch")], ChatId: Guid.NewGuid(), Candidates: [new("PRIVATE-CONTEXT-PATH", "private-branch", "Private reason")]),
        new(Guid.NewGuid(), f.Project, "61", "TASK-61", "Title", "stable-account", "https://jira.invalid", 0, "PRIVATE-CONTEXT-PATH", "private-model", "high", "digest2", DateTimeOffset.UtcNow, State: "Queued") ] }, true));
    var first = pages.Read(null, "mine", "", "", 0, 25); var second = pages.Read(null, "mine", "", "", 1, 25); var third = pages.Read(null, "mine", "", "", 2, 25);
    Check(first.Monitor!.Items.Count == 25 && second.Monitor!.Items.Count == 25 && third.Monitor!.Items.Count == 12 && first.Page.Total == 62 && first.Page.Mine == 62 && first.Page.Previous == 5, "Server paging/counts incorrect.");
    Check(first.Monitor.Items.Concat(second.Monitor!.Items).Concat(third.Monitor!.Items).Select(row => row.Issue.Id).Distinct().Count() == 62, "Pages duplicated/lost rows.");
    Check(first.Monitor.Items[0].Issue.Key == "TASK-2" && first.Monitor.Items[1].Issue.Key == "TASK-4", "Status priority/natural key order lost.");
    var needle = pages.Read(null, "mine", "Needle", "", 0, 25); Check(needle.Page.Total == 1 && needle.Monitor!.Items[0].Issue.Key == "TASK-60", "Search limited to fetched page.");
    var closed = pages.Read(null, "mine", "", "done", 0, 25); Check(closed.Page.Total == 31 && closed.Monitor!.Items.All(row => row.Issue.StatusId == "done"), "Status filter applied after paging.");
    Check(closed.Page.Statuses.Single(row => row.Id == "open").Count == 31, "Status options count limited to selected status.");
    Check(pages.Read(null, "previous", "", "", 0, 25).Page.Total == 5 && pages.Read(null, "mine", "no match", "", 99, 25).Page.Index == 0, "Assignment/empty page clamp incorrect.");
    Check(pages.Read(null, "mine", "", "done", 99, 25).Monitor!.Items.Count == 6, "Last page not clamped.");
    await MustFail<ArgumentException>(() => Task.FromResult(pages.Read(null, "mine", "", "", 0, 2000)));
    Check(JsonSerializer.Serialize(first, TaskJson.Default.MonitorPageView).Contains("\"total\":62"), "Page serialization failed.");
    Check(first.Searches.Count == 1 && first.Searches[0].IssueId == "2" && first.Searches[0].State == "Completed" && first.Searches[0].CandidateCount == 1 && third.Searches.Single().IssueId == "61", "Search summaries escaped the visible page or lost state/count.");
    var pageJson = JsonSerializer.Serialize(first, TaskJson.Default.MonitorPageView);
    Check(!pageJson.Contains("PRIVATE-CONTEXT-PATH") && !pageJson.Contains("private-model") && !pageJson.Contains("Private reason") && !pageJson.Contains("chatId"), "Board progress exposed native/context/candidate details.");
    results.Add("server25/25/12 pages + global search/status before paging/natural order/full counts/limits/clamp");
}
await using (var f = new Fixture(Path.Combine(output, "terminal-old-queue")))
{
    var input = f.Input(); await f.Start("1", input);
    new JiraStatuses(f.Store).Save(null, new(Guid.NewGuid(), 0, [new("3", "#64748b", true)]));
    await f.Tick(token); Check(f.Read("1").State == "Deferred" && f.Chats.Creates == 0 && f.Runs.Submits == 0 && f.Inbox.Publishes == 0, "Old terminal search was automatically executed or opened a new setup question.");
    var resume = new SearchCommand(Guid.NewGuid(), "resume"); await f.Use(search => search.Command(f.Project, "1", input.RequestId, resume, token));
    f.Restart(); await f.Use(search => search.Command(f.Project, "1", input.RequestId, resume, token)); await f.Tick(token);
    Check(f.Read("1").State == "Deferred" && f.Chats.Creates == 0, "Restart/replay restored a terminal manual permit.");
    await f.Use(search => search.Command(f.Project, "1", input.RequestId, new(Guid.NewGuid(), "resume"), token)); await f.Tick(token);
    Check(f.Read("1").State == "Completed" && f.Chats.Creates == 1 && f.Runs.Submits == 1, "Fresh explicit terminal resume was blocked.");
    results.Add("terminal policy pauses old queued search; restart/control replay cannot restore generation permit; explicit resume works");
}
await using (var f = new Fixture(Path.Combine(output, "terminal-new-start")))
{
    new JiraStatuses(f.Store).Save(null, new(Guid.NewGuid(), 0, [new("3", "#64748b", true)]));
    var input = f.Input(); await f.Start("1", input); await f.Tick(token);
    Check(f.Read("1").State == "Completed" && f.Runs.Submits == 1, "New explicit search for terminal task did not run.");
    await f.Start("2", f.Input()); f.Restart(); await f.Tick(token);
    Check(f.Read("2").State == "Deferred" && f.Chats.Creates == 1 && f.Runs.Submits == 1, "Queued terminal manual start auto-resumed after restart.");
    results.Add("new manual terminal Start allowed only current generation; host restart pauses pending original");
}
await using (var f = new Fixture(Path.Combine(output, "terminal-inflight")))
{
    f.Runs.Hold = true; var input = f.Input(); await f.Start("1", input); var running = f.Tick(token); await f.Runs.Entered.Task.WaitAsync(token);
    var chat = f.Runs.Last!.ChatId;
    new JiraStatuses(f.Store).Save(null, new(Guid.NewGuid(), 0, [new("3", "#64748b", true)]));
    f.Runs.Release.TrySetResult(); await running;
    Check(f.Read("1").State == "Deferred" && f.Inbox.Publishes == 0 && f.Store.Read(null, s => s.Searches!.Single().ChatId) == chat, "In-flight policy change lost chat/history or created a setup question.");
    f.Runs.Hold = false; await f.Use(search => search.Command(f.Project, "1", input.RequestId, new(Guid.NewGuid(), "resume"), token)); await f.Tick(token);
    Check(f.Read("1").State == "Completed" && f.Chats.Creates == 1 && f.Runs.Submits == 1 && !f.Runs.Last!.MaySubmit, "Manual terminal continuation replaced original prompt/chat.");
    results.Add("in-flight terminal policy rechecked by guard; manual continuation retains exact chat/input without duplicate prompt");
}
await using (var f = new Fixture(Path.Combine(output, "terminal-old-decision")))
{
    f.Catalog.Loaded = false; var input = f.Input(); await f.Start("1", input); await f.Tick(token);
    Check(f.Read("1").State == "WaitingDecision", "Expected saved setup decision.");
    new JiraStatuses(f.Store).Save(null, new(Guid.NewGuid(), 0, [new("3", "#64748b", true)]));
    f.Catalog.Loaded = true; await f.Decide("1", "retry", token); await f.Tick(token);
    Check(f.Read("1").State == "Deferred" && f.Chats.Creates == 0 && f.Runs.Submits == 0, "Old setup reply resumed terminal search without fresh manual action.");
    results.Add("old addressed setup retry does not override terminal search policy");
}
await using (var f = new Fixture(Path.Combine(output, "terminal-held-catalog")))
{
    await f.Start("1", f.Input()); f.Catalog.Hold = true;
    var pending = f.Tick(token); await f.Catalog.Entered.Task.WaitAsync(token);
    new JiraStatuses(f.Store).Save(null, new(Guid.NewGuid(), 0, [new("3", "#64748b", true)]));
    f.Catalog.Release.TrySetResult(); await pending;
    Check(f.Read("1").State == "Deferred" && f.Chats.Creates == 0 && f.Runs.Submits == 0, "Policy change during async guard catalog read passed final admission.");
    results.Add("terminal policy rechecked after delayed catalog guard before native execution");
}
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, productionSource = true, fakeCapabilities = true, installed = false, liveLlm = false, scenarios = results }, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS worktree search: " + results.Count + " scenario groups. " + output);

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task MustFail<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }

sealed class Fixture : IAsyncDisposable
{
    readonly string data; ServiceProvider provider = null!;
    internal readonly Guid Project = Guid.NewGuid(), Other = Guid.NewGuid();
    internal string TreePath => Path.Combine(data, "worktrees", "TASK-1");
    internal readonly Catalog Catalog = new(); internal readonly Chats Chats = new(); internal readonly Runs Runs = new();
    internal readonly Inbox Inbox = new(); internal readonly Availability Availability = new(); internal readonly Profiles Profiles = new();
    internal TaskStore Store => provider.GetRequiredService<TaskStore>();
    internal Fixture(string path)
    {
        data = path; Catalog.Path = TreePath; Restart(); Store.InitializeBoard(null);
        var now = DateTimeOffset.UtcNow; var account = new JiraAccount("https://jira.invalid", "stable-account", "fixture-user", "User");
        Store.Change(null, s => (s with { Monitor = new(true, 1, now, account, Enumerable.Range(1, 12).Select(n => new ObservedJiraTask(
            new(n.ToString(), "TASK-" + n, n == 1 ? "Match existing feature" : "other-issue-secret", "3", "Active", account.Key, account.Name, account.DisplayName, now), now, now)).ToList(), "discover", 0, now, now) }, true));
    }
    internal void Restart()
    {
        provider?.Dispose();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationManager { ["Plugins:DataDirectory"] = data });
        services.AddSingleton<TaskStore>(); services.AddScoped<JiraRegistry>(); services.AddScoped<TaskService>(); services.AddScoped<WorktreeSearchService>();
        services.AddSingleton<SearchAdmission>(); services.AddSingleton<WorktreeAdmission>(); services.AddScoped<JiraWorktrees>();
        services.AddSingleton<IPluginPublicApi>(Catalog); services.AddSingleton<IChatSessions>(Chats); services.AddSingleton<IReadOnlyChatRuns>(Runs);
        services.AddSingleton<IInboxChoiceRequests>(Inbox); services.AddSingleton<IPluginProjectAvailability>(Availability); services.AddSingleton<IPluginAiProfiles>(Profiles);
        services.AddSingleton<IPluginProjectContext>(new Projects(data)); services.AddSingleton<IPluginProjectSettings>(new Settings()); provider = services.BuildServiceProvider();
    }
    internal StartWorktreeSearch Input(Guid? id = null) => new(id ?? Guid.NewGuid(), 0, Profiles.Model, "high");
    internal async Task<T> Use<T>(Func<WorktreeSearchService, Task<T>> action) { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<WorktreeSearchService>()); }
    internal async Task Start(string issue, StartWorktreeSearch input, Guid? project = null) => await Use(search => search.Start(project ?? Project, issue, input, CancellationToken.None));
    internal async Task Tick(CancellationToken token) { await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<WorktreeSearchService>().Tick(token); }
    internal WorktreeSearchStatus Read(string issue) { using var scope = provider.CreateScope(); return scope.ServiceProvider.GetRequiredService<WorktreeSearchService>().Read(Project, issue).Search!; }
    internal async Task Link(string issue, int revision)
    { await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<JiraWorktrees>().Link(Project, issue, new(Guid.NewGuid(), revision, new("catalog-fixture", TreePath, "feature/TASK-1", Project)), CancellationToken.None); }
    internal Task<WorktreeSearchView> Decide(string issue, string option, CancellationToken token)
    { var status = Read(issue); return Use(search => search.Reply(Project, issue, status.RequestId, new(Guid.NewGuid(), status.Problem!.DecisionId!.Value, option), token)); }
    public async ValueTask DisposeAsync() => await provider.DisposeAsync();
}
sealed class Projects(string directory) : IPluginProjectContext
{ public Task<string> RepositoryAsync(Guid id, CancellationToken ct) => Task.FromResult(directory); public Task DemandIdleAsync(Guid id, string path, CancellationToken ct) => Task.CompletedTask; }
sealed class Settings : IPluginProjectSettings
{ public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken ct) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()); public Task SetEnabledAsync(Guid id, string plugin, bool on, CancellationToken ct) => Task.CompletedTask; }
sealed class Availability : IPluginProjectAvailability
{ internal bool Enabled = true; public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken ct) => Task.FromResult(Enabled); }
sealed class Profiles : IPluginAiProfiles
{
    internal string Model = "fixture/model";
    public Task<PluginAiProfile> ReadAsync(Guid project, string plugin, string purpose, string? directory, CancellationToken ct) => Task.FromResult(new PluginAiProfile(new(Model, "high"), "project", false, 0));
    public Task<PluginAiProfile> WriteAsync(Guid project, string plugin, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken ct) => throw new Exception("Search must not write profiles.");
}
sealed class Catalog : IPluginPublicApi
{
    internal string Path = ""; internal bool Loaded = true, TreeAvailable = true;
    internal bool Hold;
    internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<JsonObject> CatalogAsync(Guid? project, CancellationToken ct) => Task.FromResult(JsonNode.Parse("""{"plugins":[{"id":"catalog-fixture","available":true,"contributionSlots":["repository.content"]}]}""")!.AsObject());
    public Task<JsonObject> DescribeAsync(string plugin, Guid? project, CancellationToken ct) => Task.FromResult(JsonNode.Parse("""{"available":true,"contractVersion":"1.0","api":{"operations":[{"id":"catalog.read","method":"GET","readOnly":true,"responseSchema":{"properties":{"snapshot":{"properties":{"worktrees":{"type":"array"}}}}}}]}}""")!.AsObject());
    public async Task<JsonObject> ReadAsync(string plugin, string operation, string version, Guid? project, JsonObject args, CancellationToken ct)
    {
        if (plugin != "catalog-fixture" || operation != "catalog.read") throw new Exception("Unexpected public API read.");
        if (Hold) { Entered.TrySetResult(); await Release.Task.WaitAsync(ct); }
        var trees = new JsonArray(); if (TreeAvailable) trees.Add(new JsonObject { ["path"] = Path, ["branch"] = "feature/TASK-1", ["exists"] = true, ["prunable"] = false });
        return new JsonObject { ["statusCode"] = 200, ["body"] = new JsonObject { ["loaded"] = Loaded, ["error"] = null, ["observedAt"] = DateTimeOffset.UtcNow.ToString("O"), ["snapshot"] = new JsonObject { ["worktrees"] = trees } } };
    }
}
sealed class Chats : IChatSessions
{
    internal int Creates; internal bool LoseAck;
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken ct) { Creates++; if (LoseAck) throw new HttpRequestException("Lost create ACK"); return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken ct) => throw new Exception("Unexpected read.");
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken ct) => throw new Exception("Unexpected raw history access.");
}
sealed class Runs : IReadOnlyChatRuns
{
    internal string Answer = "{\"candidates\":[{\"id\":0,\"reason\":\"Ключ задачи совпадает с веткой и папкой\"}]}";
    internal int Submits, Active, MaxActive, Interrupted; internal bool LoseSubmitAck, Hold; internal ReadOnlyChatRunRequest? Last;
    internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly HashSet<(Guid, string)> inputs = [];
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> before, Func<Task> guard, CancellationToken ct)
    {
        Last = request; var active = Interlocked.Increment(ref Active); MaxActive = Math.Max(active, MaxActive);
        try
        {
            await guard();
            if (request.MaySubmit)
            {
                if (!inputs.Add((request.ChatId, request.InputId))) throw new Exception("Duplicate native input.");
                await before(); Submits++;
            }
            else if (!inputs.Contains((request.ChatId, request.InputId))) throw new InvalidOperationException("Original input not found; replacement forbidden.");
            if (LoseSubmitAck) { LoseSubmitAck = false; throw new HttpRequestException("Lost submit ACK"); }
            Entered.TrySetResult(); if (Hold) await Release.Task.WaitAsync(ct);
            await guard(); return Answer;
        }
        catch (OperationCanceledException) { if (request.InterruptOnFailure) Interrupted++; throw; }
        finally { Interlocked.Decrement(ref Active); }
    }
}
sealed class Inbox : IInboxChoiceRequests
{
    readonly Dictionary<string, (PublishChoiceRequest Payload, InboxChoiceRequest Request)> requests = []; long next;
    internal int Publishes, Replies, ResolveCalls, Applied; internal bool LoseReplyAck, LoseResolveAck; internal string? LastExternal;
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest input, CancellationToken ct)
    {
        Publishes++; LastExternal = input.ExternalId;
        if (requests.TryGetValue(input.ExternalId, out var saved))
        { if (JsonSerializer.Serialize(input) != JsonSerializer.Serialize(saved.Payload)) throw new Exception("Immutable AInbox payload changed."); return Task.FromResult(saved.Request); }
        var request = new InboxChoiceRequest(++next, input.ExternalId, "pending", null); requests.Add(input.ExternalId, (input, request)); return Task.FromResult(request);
    }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string option, CancellationToken ct)
    {
        Replies++; var row = requests.Single(row => row.Value.Request.Id == id); var current = row.Value.Request with { Status = "answered", Reply = new(option, null, "consumerApi") }; requests[row.Key] = (row.Value.Payload, current);
        if (LoseReplyAck) { LoseReplyAck = false; throw new HttpRequestException("Lost reply ACK"); } return Task.FromResult(current);
    }
    public Task ResolveAsync(long id, string option, string outcome, string? message, CancellationToken ct)
    {
        ResolveCalls++; if (outcome is not ("applied" or "rejected")) throw new Exception("Invalid AInbox outcome.");
        var row = requests.Single(row => row.Value.Request.Id == id); if (row.Value.Request.Reply?.OptionId != option) throw new Exception("Wrong option.");
        if (row.Value.Request.Status != outcome) { if (outcome == "applied") Applied++; requests[row.Key] = (row.Value.Payload, row.Value.Request with { Status = outcome }); }
        if (LoseResolveAck) { LoseResolveAck = false; throw new HttpRequestException("Lost resolve ACK"); } return Task.CompletedTask;
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken ct) => throw new Exception("No broad inbox enumeration.");
    public Task CancelAsync(long id, CancellationToken ct) => throw new Exception("No silent decision cancellation.");
}
