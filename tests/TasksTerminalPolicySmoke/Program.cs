using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.TasksPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1) throw new Exception("Use invoke-verify + NEW evidence directory.");
var output = Path.GetFullPath(args[0]); if (Directory.Exists(output)) throw new Exception("Output must be new.");
var checks = new List<string>();
void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks.Add(label); }
void Reject<T>(Action action, string label) where T : Exception { try { action(); } catch (T) { checks.Add(label); return; } throw new Exception(label); }
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var token = deadline.Token;
var configuration = new ConfigurationManager { ["Plugins:DataDirectory"] = output, ["JIRA_BASE_URL"] = "https://jira.invalid", ["JIRA_TOKEN"] = "fictional-terminal-fixture" };
var store = new TaskStore(configuration); store.InitializeBoard(null);
var now = DateTimeOffset.UtcNow.AddDays(-1); var account = new JiraAccount("https://jira.invalid", "me", "me", "Fixture");
var rows = new List<ObservedJiraTask> {
    new(new("1", "TASK-1", "Already terminal", "3", "Done", "me", "me", "Fixture", now), now, now),
    new(new("2", "TASK-2", "Still active", "1", "Open", "me", "me", "Fixture", now), now, now) };
store.Change(null, state => (state with { Monitor = new(true, 1, now, account, rows, "refresh", 0, now, now),
    Statuses = new(1, [new("1", "Open", "#64748b"), new("3", "Done", "#64748b")]) }, true));
var statuses = new JiraStatuses(store);
Check(statuses.Read(null).Items.All(row => !row.Terminal), "legacy rules default false; Done name does not imply terminal");
var id = Guid.NewGuid(); var legacy = new SaveJiraStatuses(id, 1, [new("1", "#64748b"), new("3", "#64748b")]);
var oldJson = $$"""{"requestId":"{{id}}","expectedRevision":1,"rules":[{"id":"1","color":"#64748b"},{"id":"3","color":"#64748b"}]}""";
Check(JsonSerializer.Serialize(legacy, TaskJson.Default.SaveJiraStatuses) == oldJson, "omitted terminal preserves legacy serialized digest");
var receipt = statuses.Save(null, legacy); var monitorRevision = store.Read(null, s => s.Monitor!.Revision);
Check(statuses.Save(null, legacy) == receipt && monitorRevision == 1, "legacy receipt replay remains idempotent and colors do not reset monitor");
var selected = new SaveJiraStatuses(Guid.NewGuid(), 2, [new("1", "#64748b", false), new("3", "#64748b", true)]);
statuses.Save(null, selected);
Check(store.Read(null, s => s.Monitor!.Revision == 2 && s.Monitor.Cursor == 0 && s.Monitor.Phase == "discover" && s.Monitor.Items.SequenceEqual(rows)), "policy change invalidates monitor revision/cursor without removing history");
Reject<InvalidOperationException>(() => statuses.Save(null, selected with { RequestId = Guid.NewGuid(), ExpectedRevision = 2 }), "stale policy CAS rejected");
Reject<InvalidOperationException>(() => statuses.Save(null, selected with { Rules = [new("1", "#64748b"), new("3", "#64748b", false)] }), "request replay with changed terminal value rejected");
statuses.Save(null, new(Guid.NewGuid(), 3, [new("1", "#112233"), new("3", "#445566")]));
Check(statuses.Read(null).Items.Single(row => row.Id == "3").Terminal && store.Read(null, s => s.Monitor!.Revision) == 2, "legacy color-only writer preserves terminal policy");
var reopened = new TaskStore(configuration);
Check(new JiraStatuses(reopened).Read(null).Items.Single(row => row.Id == "3").Terminal && new JiraStatuses(reopened).Save(null, legacy) == receipt, "restart retains terminal policy and old receipt digest");
Check(!JiraStatuses.NumericId("3) OR 1=1") && !JiraStatuses.NumericId("03") && !JiraStatuses.NumericId("9223372036854775808"), "JQL status IDs reject injection/noncanonical/overflow values");

using var handler = new JiraFixture(); using var http = new HttpClient(handler); using var gate = new JiraReadGate();
var settings = new JiraSettings(store, configuration, new EphemeralDataProtectionProvider(), http, gate); var jira = new JiraSource(settings, gate, http);
await jira.Assigned(null, account, 0, token, ["3", "5"]);
Check(handler.Searches.Last() == "assignee = currentUser() AND status NOT IN (3,5) ORDER BY id ASC", "assignment JQL excludes numeric selected terminal IDs");
var calls = handler.Calls;
await RejectAsync<ArgumentException>(() => jira.Assigned(null, account, 0, token, ["Done"]));
await RejectAsync<ArgumentException>(() => jira.Assigned(null, account, 0, token, Enumerable.Range(1, 129).Select(n => n.ToString()).ToArray()));
Check(handler.Calls == calls, "invalid and over-capacity exclusions rejected before network");
handler.ReturnExcluded = true;
await RejectAsync<JiraReadFailure>(() => jira.Assigned(null, account, 0, token, ["3"])); handler.ReturnExcluded = false;
Check(true, "upstream ignoring status predicate rejected, not a confirmed empty result");
using var services = new ServiceCollection().BuildServiceProvider(); var work = new MonitorWork();
var board = new BoardLifecycle(store, new BoardApi(), null!, null!, null!, work);
var monitoring = new JiraMonitoring(store, settings, jira, work, null!, null!, null!, null!, services, board);
void Refresh() => store.Change(null, s => (s with { Monitor = s.Monitor! with { Phase = "refresh", Cursor = 0, NextAt = DateTimeOffset.UtcNow.AddSeconds(-1), Loading = new(0, [], null, DateTimeOffset.UtcNow.AddHours(1), 0, null, DateTimeOffset.UtcNow.AddSeconds(-1)) } }, true));
Refresh(); await monitoring.Tick(null, token);
Check(handler.Reads.Last() == "2", "refresh skips known terminal task but reads active task once");
Check(store.Read(null, s => s.Monitor!.Items[0] == rows[0] && s.Monitor.Items[1].Issue.StatusId == "3" && s.Monitor.Items[1].ReadAt > now), "active to terminal transition observed while terminal history/timestamp retained");
calls = handler.Calls; Refresh(); await monitoring.Tick(null, token);
Check(handler.Calls == calls && store.Read(null, s => s.Monitor!.Items.Count == 2), "subsequent terminal-only refresh does no Jira work and retains both tasks");
// Re-enable one stored active row, then change policy while its Jira read is held.
store.Change(null, s => (s with { Monitor = s.Monitor! with { Items = rows } }, true)); Refresh();
handler.Hold = true; var pending = monitoring.Tick(null, token); await handler.Entered.Task.WaitAsync(token);
statuses.Save(null, new(Guid.NewGuid(), 4, [new("1", "#112233", true), new("3", "#445566", true)]));
handler.Release.TrySetResult(); await pending;
Check(store.Read(null, s => s.Monitor!.Items.SequenceEqual(rows) && s.Monitor.Phase == "discover" && s.Monitor.Cursor == 0), "in-flight old-policy response cannot replace saved history or new cursor");
await File.WriteAllTextAsync(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS terminal policy: " + checks.Count + " production-source checks; synthetic HTTP transport, no live Jira.");

static async Task RejectAsync<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
sealed class BoardApi : IPluginPublicApi
{
    public Task<JsonObject> DescribeAsync(string plugin, Guid? project, CancellationToken token) => Task.FromResult(new JsonObject { ["available"] = true });
    public Task<JsonObject> CatalogAsync(Guid? project, CancellationToken token) => throw new Exception("Unexpected catalog");
    public Task<JsonObject> ReadAsync(string plugin, string operation, string version, Guid? project, JsonObject input, CancellationToken token) => throw new Exception("Unexpected read");
}
sealed class JiraFixture : HttpMessageHandler
{
    internal readonly List<string> Searches = []; internal int Calls; internal bool ReturnExcluded, Hold;
    internal readonly List<string> Reads = [];
    internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++; if (request.Method != HttpMethod.Get || request.RequestUri!.Host != "jira.invalid") throw new Exception("Unexpected request");
        object body;
        if (request.RequestUri.AbsolutePath.EndsWith("/myself")) body = new { key = "me", name = "me", displayName = "Fixture", active = true };
        else if (request.RequestUri.AbsolutePath.EndsWith("/field")) body = Array.Empty<object>();
        else if (request.RequestUri.AbsolutePath.EndsWith("/search"))
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query); var jql = query["jql"].ToString(); Searches.Add(jql);
            if (Hold) { Entered.TrySetResult(); await Release.Task.WaitAsync(token); }
            var tracked = jql.StartsWith("id in (");
            object[] issues = !tracked && !ReturnExcluded ? [] : [new { id = tracked ? "2" : "1", key = tracked ? "TASK-2" : "TASK-1", fields = new { summary = "Returned terminal", status = new { id = "3", name = "Done" }, assignee = new { key = "me", name = "me", displayName = "Fixture" }, updated = "2026-12-15T12:00:00Z" } }];
            body = new { startAt = 0, maxResults = 50, total = issues.Length, issues };
        }
        else if (request.RequestUri.AbsolutePath.StartsWith("/rest/api/2/issue/"))
        {
            var id = request.RequestUri.Segments.Last(); Reads.Add(id);
            if (Hold) { Entered.TrySetResult(); await Release.Task.WaitAsync(token); }
            body = new { id, key = "TASK-" + id, fields = new { summary = "Returned terminal", status = new { id = "3", name = "Done" }, assignee = new { key = "me", name = "me", displayName = "Fixture" }, updated = "2026-12-15T12:00:00Z" } };
        }
        else throw new Exception("Unexpected URL " + request.RequestUri.AbsolutePath);
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
    }
}
