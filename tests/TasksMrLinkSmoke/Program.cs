using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Plugins;
using TodoGraph.TasksPlugin;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 1) throw new Exception("Use invoke-verify and a NEW output directory.");
var output = Path.GetFullPath(args[0]); if (Directory.Exists(output)) throw new Exception("Use a new output.");
var config = new ConfigurationManager { ["Plugins:DataDirectory"] = output, ["JIRA_BASE_URL"] = "https://jira.example", ["JIRA_TOKEN"] = "fixture-not-a-secret" };
var store = new TaskStore(config); var now = DateTimeOffset.UtcNow; var project = Guid.NewGuid();
var account = new JiraAccount("https://jira.example", "me", "me", "Me");
store.Change(null, state => (state with { Monitor = new(true, 1, now, account,
    [new(new("42", "TASK-42", "Test", "1", "Open", "me", "me", "Me", now), now, now)], "refresh", 0, now, now) }, true));
var handler = new JiraFixture(); using var http = new HttpClient(handler); using var jiraGate = new JiraReadGate(); using var admission = new JiraMrAdmission();
var settings = new JiraSettings(store, config, new EphemeralDataProtectionProvider(), http, jiraGate);
var source = new JiraSource(settings, jiraGate, http); var api = new OwnerFixture();
var service = new JiraMrWorktrees(new(store), source, new(store, api), api, admission);
var checks = new List<string>();
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks.Add(message); }
async Task Reject<T>(Func<Task<T>> action, string message) { try { await action(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or JiraReadFailure or OperationCanceledException or KeyNotFoundException) { checks.Add(message); return; } throw new Exception("Expected rejection: " + message); }
var before = File.ReadAllBytes(Path.Combine(store.Root, "jira-board.json"));
var links = await service.Links(project, "42", default);
Check(links.Urls.SequenceEqual([OwnerFixture.Url, OwnerFixture.Other]), "deduplicated multiple MR links; ignored non-MR/credential/query URLs");
var candidates = await service.Candidates(project, "42", OwnerFixture.Url, default);
Check(candidates.Items.Count == 2 && candidates.Items.All(item => item.Branch == "feature/exact") && candidates.SourceProject == "fork/repo", "exact branch prefilter; source fork retained, not target");
var matched = await service.Verify(project, "42", OwnerFixture.Url, "C:/trees/match", default);
Check(matched.Matches && matched.Worktree?.ProjectId == project && matched.ExpectedRevision == 0, "fork source repository and exact branch verified for explicit existing CAS link");
var wrong = await service.Verify(project, "42", OwnerFixture.Url, "C:/trees/wrong", default);
Check(!wrong.Matches && wrong.Worktree is null, "same branch in wrong repository does not match");
api.SourceStatus = "Unavailable"; candidates = await service.Candidates(project, "42", OwnerFixture.Url, default);
Check(candidates.Items.Count == 0 && candidates.Error is not null && candidates.SourceStatus == "Unavailable", "unavailable source not reported as empty success");
api.SourceStatus = "Unknown"; await Reject(() => service.Verify(project, "42", OwnerFixture.Url, "C:/trees/match", default), "unknown source cannot be verified"); api.SourceStatus = "Available";
await Reject(() => service.Candidates(project, "42", "https://git.example/foreign/-/merge_requests/99", default), "foreign Jira URL rejected before GitLab lookup");
await Reject(() => service.Links(project, "missing", default), "missing observed issue rejected");
api.ChangeRevision = true; await Reject(() => service.Verify(project, "42", OwnerFixture.Url, "C:/trees/match", default), "changed connection revision rejected"); api.ChangeRevision = false;
api.Available = false; await Reject(() => service.Candidates(project, "42", OwnerFixture.Url, default), "disabled optional owner rejects locally, no direct fallback"); api.Available = true;
handler.Status = HttpStatusCode.Forbidden; await Reject(() => service.Links(project, "42", default), "Jira403 preserved as failure, not empty"); handler.Status = HttpStatusCode.OK;
handler.Malformed = true; await Reject(() => service.Links(project, "42", default), "malformed links rejected, not empty"); handler.Malformed = false;
api.Hold = true;
using var cancel = new CancellationTokenSource();
var first = service.Candidates(project, "42", OwnerFixture.Url, cancel.Token); await api.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
var second = service.Candidates(project, "42", OwnerFixture.Other, default); await api.Second.Task.WaitAsync(TimeSpan.FromSeconds(5));
await Reject(() => service.Candidates(project, "42", OwnerFixture.Url, default), "third concurrent call receives bounded backpressure");
cancel.Cancel(); await Reject(() => first, "cancelled work releases its slot");
api.Release.TrySetResult(); await second; api.Hold = false;
Check(api.Maximum == 2, "actual owner-wide maximum concurrency is two across requests");
await service.Candidates(project, "42", OwnerFixture.Url, default); checks.Add("retry succeeds after release/cancellation");
api.OnFind = () => store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 1 }).ToList() } }, true));
await Reject(() => service.Verify(project, "42", OwnerFixture.Url, "C:/trees/match", default), "link revision race rejected after owner read");
api.OnFind = null;
// Restore the fixture's explicit race mutation, not a production action.
store.Change(null, state => (state with { Monitor = state.Monitor! with { Items = state.Monitor.Items.Select(row => row with { WorktreeRevision = 0 }).ToList() } }, true));
Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(store.Root, "jira-board.json"))), "all discovery reads leave saved Jira/link/history unchanged");
Check(handler.Paths.All(path => path is "/rest/api/2/myself" or "/rest/api/2/issue/42/remotelink") && handler.Methods.All(method => method == "GET"), "only selected-issue read and account pinning; no whole import or writes");
await File.WriteAllTextAsync(Path.Combine(output, "checks.json"), System.Text.Json.JsonSerializer.Serialize(checks));
Console.WriteLine("PASS Tasks MR-link production-source fixtures: " + checks.Count);
await RecoveryTests.Run(Path.Combine(output, "recovery"));

sealed class JiraFixture : HttpMessageHandler
{
    public HttpStatusCode Status = HttpStatusCode.OK; public bool Malformed, NoLinks;
    public List<string> Paths = []; public List<string> Methods = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Paths.Add(request.RequestUri!.AbsolutePath); Methods.Add(request.Method.Method);
        var body = request.RequestUri.AbsolutePath.EndsWith("/myself") ? """{"active":true,"key":"me","name":"me","displayName":"Me"}""" : NoLinks ? "[]" : Malformed ? "{}" :
            """[{"object":{"url":"https://git.example/target/repo/-/merge_requests/1"}},{"object":{"url":"https://git.example/target/repo/-/merge_requests/1#note"}},{"object":{"url":"https://git.example/target/repo/-/merge_requests/2"}},{"object":{"url":"https://example.org/doc"}},{"object":{"url":"https://user:pass@git.example/a/-/merge_requests/3"}},{"object":{"url":"https://git.example/a/-/merge_requests/3?x=y"}}]""";
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }
}
sealed class OwnerFixture : IPluginPublicApi
{
    public const string Url = "https://git.example/target/repo/-/merge_requests/1", Other = "https://git.example/target/repo/-/merge_requests/2";
    public string SourceStatus = "Available"; public bool Available = true, ChangeRevision, Hold;
    public Action? OnFind; private int active; public int Maximum; public int Reads;
    public TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously), Second = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
    public Task<JsonObject> CatalogAsync(Guid? project, CancellationToken token) => Task.FromResult(Json("""{"plugins":[{"id":"fixture-worktrees","available":true,"contributionSlots":["repository.content"]},{"id":"fixture-mr","available":true,"contributionSlots":[]}]}"""));
    public Task<JsonObject> DescribeAsync(string id, Guid? project, CancellationToken token)
    {
        var result = id == "fixture-worktrees" ? Json("""{"available":true,"contractVersion":"1.0","api":{"operations":[{"id":"catalog.read","method":"GET","readOnly":true,"responseSchema":{"properties":{"snapshot":{"properties":{"worktrees":{"type":"array"}}}}}}]}}""") :
            Json("""{"available":true,"contractVersion":"1.0","api":{"operations":[{"id":"lookup","method":"GET","context":"project","readOnly":true,"responseSchema":{"properties":{"sourceStatus":{"type":"string"},"sourceProject":{"type":"string"}}}},{"id":"find","method":"GET","context":"worktree","readOnly":true}]}}""");
        if (id == "fixture-mr") result["available"] = Available;
        return Task.FromResult(result);
    }
    public async Task<JsonObject> ReadAsync(string id, string operation, string version, Guid? project, JsonObject arguments, CancellationToken token)
    {
        Reads++;
        if (operation == "lookup")
        {
            if (Hold)
            {
                var count = Interlocked.Increment(ref active); Maximum = Math.Max(Maximum, count); First.TrySetResult(); if (count == 2) Second.TrySetResult();
                try { await Release.Task.WaitAsync(token); } finally { Interlocked.Decrement(ref active); }
            }
            var result = Json("""{"url":"https://git.example/target/repo/-/merge_requests/1","iid":1,"state":"merged","draft":false,"sourceBranch":"feature/exact","sourceProject":"fork/repo","sourceStatus":"Available","connectionRevision":"r1"}"""); result["sourceStatus"] = SourceStatus;
            return new() { ["statusCode"] = 200, ["body"] = result };
        }
        if (operation == "catalog.read") return Json("""{"statusCode":200,"body":{"loaded":true,"snapshot":{"worktrees":[{"path":"C:/trees/match","branch":"feature/exact","exists":true},{"path":"C:/trees/wrong","branch":"feature/exact","exists":true},{"path":"C:/trees/other-branch","branch":"other","exists":true}]}}}""");
        if (operation == "find")
        {
            OnFind?.Invoke(); var path = arguments["directory"]!.GetValue<string>();
            return new() { ["statusCode"] = 200, ["body"] = new JsonObject { ["directory"] = path, ["branch"] = "feature/exact", ["connectionRevision"] = ChangeRevision ? "r2" : "r1", ["projects"] = new JsonArray(path.EndsWith("match") ? "fork/repo" : "target/repo") } };
        }
        throw new Exception("Unexpected operation: " + operation);
    }
}
