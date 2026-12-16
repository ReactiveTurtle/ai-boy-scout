using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.TasksPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1) throw new Exception("Use invoke-verify + NEW evidence directory.");
var output = Path.GetFullPath(args[0]); if (Directory.Exists(output)) throw new Exception("Output must be new."); Directory.CreateDirectory(output);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var token = deadline.Token;
var checks = new List<string>();
void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks.Add(label); }
using (var f = new Fixture(Path.Combine(output, "discovery")))
{
    var before = f.State; f.Transport.Ids = ["1", "2", "4"]; f.Only("discover"); await f.Tick(token);
    Check(f.Transport.Trace.SequenceEqual(["myself", "light:0"]), "light discovery omits field catalogue, summaries and sprints");
    Check(f.State.Items.SequenceEqual(before.Items) && f.State.Loading!.PendingIds.SequenceEqual(["4"]), "known IDs are not hydrated or marked fresh; only unknown ID queued");
    Check(f.State.Loading!.LastDiscoveryAt is null, "queued detail work is not reported as completed discovery");
    await f.Tick(token);
    Check(f.Transport.Trace.Last() == "issue:4" && f.State.Items.Count == 4 && f.State.Items.Take(3).SequenceEqual(before.Items), "only new task fully read; prior known data and timestamps unchanged");
    Check(f.State.Loading!.LastDiscoveryAt is not null && f.State.Loading.PendingIds.Count == 0 && f.State.Loading.DiscoveryDueAt > DateTimeOffset.UtcNow.AddMinutes(59), "discovery completion independently schedules next hour");
    Check(f.State.Items.Last().Issue.Id == "4", "discovery includes old ID newly assigned, not just IDs above a high-water mark");
    var due = f.State.Loading!.RefreshDueAt; var input = new MonitorCommand(Guid.NewGuid(), f.State.Revision, "discover");
    f.Service.Command(null, input); var revision = f.State.Revision; f.Service.Command(null, input);
    Check(f.State.Revision == revision && f.State.Loading!.RefreshDueAt == due && f.State.Loading.DiscoveryDueAt <= DateTimeOffset.UtcNow, "addressed discover/replay resets only discovery lane");
    f.Restart(); await f.Tick(token);
    Check(f.Transport.Trace.Count(value => value.StartsWith("issue:")) == 1, "restart/next discovery does not reread known issue details");
}
using (var f = new Fixture(Path.Combine(output, "partial")))
{
    f.Only("refresh"); var old = f.State.Items.ToArray(); await f.Tick(token);
    Check(f.State.Items[0].ReadAt > old[0].ReadAt && f.State.Items[1] == old[1] && f.Transport.Trace.Last() == "issue:1", "first refresh result published before remaining tasks");
    f.Transport.HoldId = "2"; var pending = f.Tick(token); await f.Transport.Entered.Task.WaitAsync(token);
    Check(f.State.Items[0].ReadAt > old[0].ReadAt && f.State.Items[1] == old[1] && f.State.Loading!.RefreshCursor == 1, "held second task does not hide ready first result or advance cursor");
    await f.Tick(token); Check(f.Transport.Maximum == 1, "concurrent worker tick shares owner admission");
    try { await f.Reader.Account(null, token); throw new Exception("Expected shared Jira gate"); } catch (JiraReadFailure error) when (error.Code == "JiraBusy") { checks.Add("API and held monitor read share Jira gate"); }
    f.Transport.Release.TrySetResult(); await pending;
    Check(f.State.Loading!.LastRefreshAt > old[1].ReadAt && f.State.Loading.LastRefreshCompletedAt is null, "confirmed per-issue read advances timestamp, not incomplete cycle completion");
    await f.Tick(token);
    Check(!f.Transport.Trace.Contains("issue:100") && f.State.Items[2] == old[2] && f.State.Loading!.LastRefreshCompletedAt is not null, "terminal known row skipped without freshness change");
}
using (var f = new Fixture(Path.Combine(output, "fairness")))
{
    f.Transport.Ids = ["4"]; f.Only("both"); await f.Tick(token); await f.Tick(token); await f.Tick(token);
    Check(f.Transport.Trace.Where(value => value.StartsWith("light:") || value.StartsWith("issue:")).SequenceEqual(["light:0", "issue:1", "issue:4"]), "two due lanes alternate instead of waiting for all discovery details");
    Check(f.State.Loading!.RefreshCount == 3 && f.State.Items.Count == 4, "new import does not extend refresh cycle already in progress");
    f.Restart(); await f.Tick(token);
    Check(f.Transport.Trace.Last() == "issue:2" && f.State.Items.Count == 4, "restart resumes independent refresh cursor without repeating first task");
}
using (var f = new Fixture(Path.Combine(output, "missing")))
{
    f.Only("refresh"); f.Transport.MissingId = "1"; var old = f.State.Items[0]; await f.Tick(token);
    Check(f.State.Items[0].Issue == old.Issue && f.State.Items[0].ReadAt == old.ReadAt && f.State.Items[0].Error is not null && f.State.Problem is null && f.State.Loading!.LastRefreshAt is null, "missing issue retains history/read time and records local error without stopping whole lane");
    await f.Tick(token); Check(f.State.Items[1].ReadAt > old.ReadAt, "next known task refreshes after previous404");
}
foreach (var mode in new[] { "terminal", "reassigned" })
using (var f = new Fixture(Path.Combine(output, mode)))
{
    f.Only("discover"); f.Transport.Ids = ["4"]; await f.Tick(token); f.Restart();
    Check(f.State.Loading!.PendingIds.SequenceEqual(["4"]), "pending new ID retained across restart: " + mode);
    f.Transport.Mode = mode; await f.Tick(token);
    Check(f.State.Items.Count == 3 && f.State.Loading!.PendingIds.Count == 0, "new task no longer eligible at hydration is not imported: " + mode);
}
using (var f = new Fixture(Path.Combine(output, "stale-policy")))
{
    f.Only("refresh"); var old = f.State.Items.ToArray(); f.Transport.HoldId = "1";
    var pending = f.Tick(token); await f.Transport.Entered.Task.WaitAsync(token);
    var statuses = new JiraStatuses(f.Store); var settings = statuses.Read(null);
    statuses.Save(null, new(Guid.NewGuid(), settings.Revision, settings.Items.Select(row => new JiraStatusInput(row.Id, row.Color, true)).ToArray()));
    f.Transport.Release.TrySetResult(); await pending;
    Check(f.State.Items.SequenceEqual(old) && f.State.Loading is null && f.State.Cursor == 0, "in-flight old-policy response cannot restore invalidated cursors or task data");
}
using (var f = new Fixture(Path.Combine(output, "light-validation")))
{
    foreach (var mode in new[] { "duplicate", "excluded", "foreign", "wrong-start", "empty-progress" })
    {
        f.Transport.Mode = mode;
        try { await f.Reader.Discover(null, f.State.Account!, 0, ["3"], token); throw new Exception("Expected invalid light response: " + mode); }
        catch (JiraReadFailure error) when (error.Code == "JiraTasksCompatibility") { checks.Add("light response rejected without empty fallback: " + mode); }
    }
    var calls = f.Transport.Trace.Count;
    try { await f.Reader.Discover(null, f.State.Account!, 0, ["Done) OR 1=1"], token); throw new Exception("Expected invalid JQL input"); } catch (ArgumentException) { }
    Check(f.Transport.Trace.Count == calls, "light discovery rejects status injection before network");
}
using (var f = new Fixture(Path.Combine(output, "capacity")))
{
    f.Only("discover");
    f.Store.Change(null, s => (s with { Monitor = s.Monitor! with { Loading = s.Monitor.Loading! with { DiscoveryCursor = 10050, PendingIds = ["4"] } } }, true));
    await f.Tick(token);
    Check(f.State.Problem?.Code == "JiraMonitorCapacity" && f.State.Loading!.PendingIds.SequenceEqual(["4"]) && f.Transport.Trace.Count == 0, "capacity cursor preserves queued IDs and addressed blocker before network");
    f.Store.Change(null, s => (s with { Monitor = s.Monitor! with { Problem = null } }, true)); await f.Tick(token);
    Check(f.State.Problem?.Code == "JiraMonitorCapacity" && f.Transport.Trace.Count == 0, "capacity retry cannot bypass source limit or become unhandled cursor error");
}
using (var f = new Fixture(Path.Combine(output, "legacy")))
{
    Check(f.State.Loading is null, "legacy durable monitor remains readable without eager migration"); await f.Tick(token);
    Check(f.State.Loading!.PendingIds.SequenceEqual(["4"]) && f.State.Items.Count == 3, "legacy due monitor initializes independent cursors without replacing history");
    var before = f.State; var input = new MonitorCommand(Guid.NewGuid(), before.Revision, "refresh");
    var receipt = f.Service.Command(null, input); Check(f.Service.Command(null, input) == receipt && f.State.Revision == before.Revision + 1, "legacy refresh command/receipt remains replay-compatible");
}
await File.WriteAllTextAsync(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }), token);
Console.WriteLine("PASS independent Jira loading: " + checks.Count + " checks; production sources/synthetic HTTP, no live writes.");

sealed class Fixture : IDisposable
{
    readonly ConfigurationManager configuration; readonly HttpClient http; readonly JiraReadGate gate = new(); readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
    internal readonly Transport Transport = new(); internal TaskStore Store = null!; internal JiraSource Reader = null!; internal JiraMonitoring Service = null!;
    internal JiraMonitor State => Store.Read(null, s => s.Monitor!);
    internal Fixture(string path)
    {
        configuration = new() { ["Plugins:DataDirectory"] = path, ["JIRA_BASE_URL"] = "https://jira.invalid", ["JIRA_TOKEN"] = "fictional-loading-token" }; http = new(Transport); Restart(); Store.InitializeBoard(null);
        var old = DateTimeOffset.UtcNow.AddDays(-1); var account = new JiraAccount("https://jira.invalid", "me", "me", "Fixture");
        var items = Enumerable.Range(1, 3).Select(id => new ObservedJiraTask(new((id == 3 ? 100 : id).ToString(), "TASK-" + (id == 3 ? 100 : id), "OLD " + id, id == 3 ? "3" : "1", id == 3 ? "Done" : "Open", "me", "me", "Fixture", old), old, old)).ToList();
        Store.Change(null, s => (s with { Monitor = new(true, 1, old, account, items, "discover", 0, old, old), Statuses = new(1, [new("1", "Open", "#64748b"), new("3", "Done", "#64748b", true)]) }, true));
    }
    internal void Restart()
    {
        Store = new(configuration); var settings = new JiraSettings(Store, configuration, new EphemeralDataProtectionProvider(), http, gate); Reader = new(settings, gate, http); var work = new MonitorWork();
        Service = new(Store, settings, Reader, work, null!, null!, null!, null!, services, new(Store, new BoardApi(), null!, null!, null!, work));
    }
    internal void Only(string lane) => Store.Change(null, s => {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1); var future = now.AddHours(2);
        return (s with { Monitor = s.Monitor! with { Loading = new(0, [], null, lane is "discover" or "both" ? now : future, 0, null, lane is "refresh" or "both" ? now : future), NextAt = now } }, true);
    });
    internal Task Tick(CancellationToken token) => Service.Tick(null, token);
    public void Dispose() { http.Dispose(); gate.Dispose(); services.Dispose(); }
}
sealed class BoardApi : IPluginPublicApi
{
    public Task<JsonObject> DescribeAsync(string plugin, Guid? project, CancellationToken token) => Task.FromResult(new JsonObject { ["available"] = true });
    public Task<JsonObject> CatalogAsync(Guid? project, CancellationToken token) => throw new Exception("Unexpected catalog");
    public Task<JsonObject> ReadAsync(string plugin, string operation, string version, Guid? project, JsonObject input, CancellationToken token) => throw new Exception("Unexpected read");
}
sealed class Transport : HttpMessageHandler
{
    internal string[] Ids = ["1", "2", "4"]; internal string Mode = "success"; internal string? HoldId, MissingId;
    internal readonly List<string> Trace = []; internal int Active, Maximum;
    internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var active = Interlocked.Increment(ref Active); Maximum = Math.Max(Maximum, active);
        try
        {
            if (request.Method != HttpMethod.Get || request.RequestUri!.Host != "jira.invalid") throw new Exception("Unexpected request");
            var path = request.RequestUri.AbsolutePath; object body;
            if (path.EndsWith("/myself")) { Trace.Add("myself"); body = new { key = "me", name = "me", displayName = "Fixture", active = true }; }
            else if (path.EndsWith("/field")) { Trace.Add("fields"); body = Array.Empty<object>(); }
            else if (path.EndsWith("/search"))
            {
                var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
                if (query["fields"] != "status,assignee" || query.ContainsKey("expand") || query["maxResults"] != "50") throw new Exception("Discovery requested full task fields");
                var start = int.Parse(query["startAt"].ToString()); Trace.Add("light:" + start);
                var ids = Mode == "duplicate" ? new[] { "4", "4" } : Ids;
                body = new { startAt = Mode == "wrong-start" ? 1 : start, maxResults = 50, total = ids.Length, issues = Mode == "empty-progress" ? Array.Empty<object>() : ids.Select(id => (object)new { id, key = "TASK-" + id, fields = new { status = new { id = Mode == "excluded" ? "3" : "1" }, assignee = new { key = Mode == "foreign" ? "other" : "me" } } }).ToArray() };
            }
            else if (path.Contains("/issue/"))
            {
                var id = request.RequestUri.Segments.Last(); Trace.Add("issue:" + id);
                if (HoldId == id) { Entered.TrySetResult(); await Release.Task.WaitAsync(token); }
                if (MissingId == id) return new(HttpStatusCode.NotFound) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
                body = new { id, key = "TASK-" + id, fields = new { summary = "NEW " + id, status = new { id = Mode == "terminal" ? "3" : "1", name = Mode == "terminal" ? "Done" : "Open" }, assignee = new { key = Mode == "reassigned" ? "other" : "me", name = "me", displayName = "Fixture" }, updated = "2026-12-16T10:00:00Z" } };
            }
            else throw new Exception("Unexpected path " + path);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
        }
        finally { Interlocked.Decrement(ref Active); }
    }
}
