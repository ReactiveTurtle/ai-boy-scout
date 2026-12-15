using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.TasksPlugin;

if (args.FirstOrDefault() == "--live-sprints") { await LiveSprints.Run(args); return; }
var output = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/tasks-plugin/jira-reader-017-7d3e61bf-01");
if (Directory.Exists(output)) throw new Exception("Use a new evidence directory; do not overwrite an earlier run.");
Directory.CreateDirectory(output);
var fixture = new AssignmentFixture();
var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
await using var app = builder.Build(); fixture.Map(app);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = budget.Token;
await app.StartAsync(token);
var origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
var configuration = new ConfigurationManager
{
    ["JIRA_BASE_URL"] = origin + "/jira", ["JIRA_TOKEN"] = AssignmentFixture.Secret,
    ["Plugins:DataDirectory"] = Path.Combine(output, "data")
};
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
using var gate = new JiraReadGate();
var settings = new JiraSettings(new TaskStore(configuration), configuration, new EphemeralDataProtectionProvider(), http, gate);
var reader = new JiraSource(settings, gate, http); var project = Guid.NewGuid(); var checks = new List<string>();
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
async Task<JiraReadFailure> Failure(Func<Task> action, string? code = null, int? upstream = null)
{
    try { await action(); throw new Exception("Expected a failed read, not success/empty data."); }
    catch (JiraReadFailure error)
    {
        Check(code is null || error.Code == code, "Unexpected failure code: " + error.Code);
        Check(error.UpstreamStatus == upstream, "Upstream status was lost or manufactured.");
        Check(!error.ToString().Contains(AssignmentFixture.Secret), "Upstream secret/body leaked in exception.");
        // A rejected/aborted body can leave the remote fixture's response frame retiring
        // after the client lease has ended. Observe that exact retirement before changing
        // fixture mode. Do NOT drain for JiraBusy: the held competitor must stay active.
        if (error.Code != "JiraBusy") await fixture.Idle(token);
        return error;
    }
}
async Task Invalid(Func<Task> action)
{
    try { await action(); throw new Exception("Invalid input reached a successful read."); } catch (ArgumentException) { }
}
try
{
    var self = await reader.Account(project, token); var account = self.Account;
    Check(account.Key == "stable-person-1" && account.Name == "person.one" && account.BaseUrl == origin + "/jira" && self.ConnectionRevision == 0, "Account identity/source metadata missing.");
    var first = await reader.Assigned(project, account, 0, token);
    Check(first.Items.Count == 50 && first.NextStartAt == 50 && first.Total == 51 && first.ConnectionRevision == 0, "First page truncated.");
    Check(first.Items[0].UpdatedAt.Offset == TimeSpan.FromHours(3), "Jira +0300 timestamp not parsed.");
    var second = await reader.Assigned(project, account, first.NextStartAt!.Value, token);
    Check(second.Items.Single().Id == "51" && second.NextStartAt is null, "Final page missing.");
    Check(fixture.Searches.All(value => value == "assignee = currentUser() ORDER BY id ASC"), "Sprint/board/history scope leaked into all-assigned discovery.");
    checks.Add("myself identity + 51 assignments in two pages; no sprint/board/changelog filter");
    await SprintTests.Run(reader, fixture, project, account, token); checks.Add("sprint JSON v2: active/future/closed/multiple/none/null; absent/legacy/malformed/duplicate/overflow stay unknown, base issue retained; legacy snapshot");
    fixture.Mode = "success";

    fixture.Mode = "clamped";
    first = await reader.Assigned(project, account, 0, token);
    Check(first.Items.Count == 2 && first.NextStartAt == 2, "Server-clamped page advanced by requested 50 instead of actual count.");
    second = await reader.Assigned(project, account, 2, token); Check(second.Items.Count == 1 && second.NextStartAt is null, "Clamped final page missing.");
    fixture.Mode = "empty"; Check((await reader.Assigned(project, account, 0, token)).Items.Count == 0, "Confirmed empty page not represented.");
    fixture.Mode = "shrunk"; Check((await reader.Assigned(project, account, 50, token)).NextStartAt is null, "Shrunk search must terminate without inferring any task's assignee.");
    fixture.Mode = "capacity"; first = await reader.Assigned(project, account, JiraSource.AssignedMaximumStart, token);
    Check(first.NextStartAt > JiraSource.AssignedMaximumStart, "Capacity edge silently reported as complete.");
    checks.Add("server page clamp, confirmed empty, shrinking total, visible capacity cursor");

    fixture.Mode = "reassigned";
    var retained = await reader.Issue(project, account, "1", token);
    Check(retained.Issue.Id == "1" && retained.Issue.AssigneeKey == "stable-person-2" && retained.Issue.Status == "На проверке", "Known issue was lost after reassignment.");
    fixture.Mode = "unassigned"; Check((await reader.Issue(project, account, "1", token)).Issue.AssigneeKey is null, "Unassigned known issue not readable.");
    fixture.Mode = "renamed"; Check((await reader.Issue(project, account, "1", token)).Account.Name == "renamed.person", "Username rename incorrectly changed stable identity.");
    fixture.Mode = "utc-date"; Check((await reader.Issue(project, account, "1", token)).Issue.UpdatedAt.Offset == TimeSpan.Zero, "Explicit UTC timestamp not parsed as UTC.");
    fixture.Mode = "colon-offset"; Check((await reader.Issue(project, account, "1", token)).Issue.UpdatedAt.Offset == TimeSpan.FromHours(3), "Colon timestamp offset not preserved.");
    foreach (var mode in new[] { "other-account", "same-name-other-key" }) { fixture.Mode = mode; await Failure(() => reader.Assigned(project, account, 0, token), "JiraAccountChanged"); }
    fixture.Mode = "success"; var calls = fixture.Calls;
    await Failure(() => reader.Assigned(project, account with { BaseUrl = "https://foreign.invalid" }, 0, token), "JiraAccountChanged");
    Check(calls == fixture.Calls, "Mismatched pinned URL reached upstream.");
    checks.Add("known issue stays readable after reassignment/unassignment; stable key pin survives username change and rejects account/URL changes");

    foreach (var mode in new[] { "wrong-start", "zero-max", "large-max", "short-progress", "empty-progress", "negative-total", "too-many", "duplicates", "duplicate-key", "wrong-assignee", "missing-assignee", "invalid-id", "numeric-id", "invalid-status", "missing-key", "long-title", "invalid-date", "local-date", "time-only", "invalid-self", "inactive", "missing-user-key", "shape" })
    { fixture.Mode = mode; await Failure(() => reader.Assigned(project, account, 0, token), "JiraTasksCompatibility"); }
    foreach (var mode in new[] { "wrong-issue", "invalid-date", "missing-assignee" })
    { fixture.Mode = mode; await Failure(() => reader.Issue(project, account, "1", token), "JiraTasksCompatibility"); }
    checks.Add("malformed account/issue/page, duplicates, foreign assignee and absent timezone rejected without empty fallback");

    foreach (var (mode, status) in new[] { ("denied", 403), ("unauthorized", 401), ("not-found", 404), ("redirect", 302), ("server-error", 503), ("rate-limit", 429) })
    { fixture.Mode = mode; await Failure(() => reader.Issue(project, account, "1", token), "JiraTasksAccess", status); }
    foreach (var mode in new[] { "html", "oversize", "chunked-oversize", "oversize-self" })
    { fixture.Mode = mode; await Failure(() => reader.Assigned(project, account, 0, token), "JiraTasksCompatibility"); }
    fixture.Mode = "oversize-issue"; await Failure(() => reader.Issue(project, account, "1", token), "JiraTasksCompatibility");
    fixture.Mode = "bad-json"; await Failure(() => reader.Assigned(project, account, 0, token), "JiraTasksCompatibility");
    Check(fixture.Redirects == 0, "Client followed Jira redirect.");
    checks.Add("HTTP401/403/404/429/503 remain failures with upstream status; no redirect, HTML/body/stream bounds and sanitized errors");

    fixture.Mode = "success"; calls = fixture.Calls;
    foreach (var id in new[] { "0", "01", "-1", "1/../../myself", "https://foreign.invalid", "9223372036854775808", "١", "" })
        await Invalid(() => reader.Issue(project, account, id, token));
    foreach (var start in new[] { -1, JiraSource.AssignedMaximumStart + 1 }) await Invalid(() => reader.Assigned(project, account, start, token));
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel(); try { await reader.Account(project, cancelled.Token); throw new Exception("Pre-cancel ignored."); } catch (OperationCanceledException) { }
    }
    Check(calls == fixture.Calls, "Invalid/pre-cancelled read reached Jira."); checks.Add("input/path/cursor and pre-cancel admission before network");

    fixture.Hold();
    var held = reader.Assigned(project, account, 0, token);
    try
    {
        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        await Failure(() => reader.Account(Guid.NewGuid(), token), "JiraBusy");
        await Failure(() => reader.Issue(project, account, "1", token), "JiraBusy");
        await Failure(() => reader.Sprints(project, origin + "/jira/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451", 0, token), "JiraBusy");
        var busy = await Failure(() => settings.Check(project, token), "JiraBusy"); Check(busy.Status == 429, "Admission did not report backpressure.");
        Check(fixture.MaximumActive == 1, "Different callers escaped generation-wide limit.");
    }
    finally { fixture.Release.TrySetResult(); await held; fixture.Mode = "success"; }
    await reader.Account(project, token); checks.Add("one shared slot across projects/account/issue/preview/check; finite zero-queue backpressure and release");

    fixture.Hold();
    using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
    {
        var cancelled = reader.Assigned(project, account, 0, cancellation.Token);
        try
        {
            await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token); cancellation.Cancel();
            try { await cancelled; throw new Exception("Running read ignored cancellation."); } catch (OperationCanceledException) { }
            await fixture.Exited.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        finally { fixture.Release.TrySetResult(); fixture.Mode = "success"; }
    }
    await reader.Account(project, token);
    fixture.Hold();
    using var timeoutHttp = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMilliseconds(250) };
    var timeoutReader = new JiraSource(settings, gate, timeoutHttp);
    try { await Failure(() => timeoutReader.Assigned(project, account, 0, token), "JiraTasksUnavailable"); await fixture.Exited.Task.WaitAsync(TimeSpan.FromSeconds(5), token); }
    finally { fixture.Release.TrySetResult(); fixture.Mode = "success"; }
    await reader.Account(project, token);
    checks.Add("running HTTP cancellation and transport timeout release shared slot; original cancellation not relabelled as compatibility failure");

    Check(fixture.Writes == 0 && fixture.BadAuthorization == 0 && fixture.MaximumActive == 1, "Read-only/auth/concurrency invariants failed.");
    var evidence = new { passed = true, actualLoopbackHttp = true, productionSources = true, checks, fixture.MaximumActive, fixture.Writes, fixture.BadAuthorization, fixture.Redirects,
        realJira = false, monitoringRegistry = false, backgroundWorker = false, installed = false, uiChecked = false };
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }), token);
    Console.WriteLine("PASS bounded Jira account/assignments/retained-issue reader, actual loopback HTTP. " + output);
}
finally
{
    await app.StopAsync(CancellationToken.None);
    await File.WriteAllTextAsync(Path.Combine(output, "request-lifecycle.json"), JsonSerializer.Serialize(fixture.Events.ToArray(), new JsonSerializerOptions { WriteIndented = true }));
}
