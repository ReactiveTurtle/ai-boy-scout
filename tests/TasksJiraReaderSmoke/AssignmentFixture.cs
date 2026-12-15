using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

sealed class AssignmentFixture
{
    internal const string Secret = "fictional-reader-token-017-7d3e61bf-not-a-credential";
    internal string Mode = "success";
    internal int Calls, Writes, BadAuthorization, Active, MaximumActive, Redirects;
    internal List<string> Searches = [];
    internal ConcurrentQueue<object> Events = new();
    internal TaskCompletionSource Entered = Signal(), Release = Signal(), Exited = Signal();
    private readonly object lifecycle = new();
    private TaskCompletionSource idle = Completed();
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource Completed() { var value = Signal(); value.SetResult(); return value; }
    internal Task Idle(CancellationToken token) { lock (lifecycle) return idle.Task.WaitAsync(TimeSpan.FromSeconds(5), token); }
    internal void Hold() { Entered = Signal(); Release = Signal(); Exited = Signal(); Mode = "hold"; }
    internal void Map(WebApplication app)
    {
        app.Use(async (http, next) =>
        {
            if (!http.Request.Path.StartsWithSegments("/jira/rest")) { await next(); return; }
            Interlocked.Increment(ref Calls);
            if (http.Request.Method != "GET") { Interlocked.Increment(ref Writes); http.Response.StatusCode = 405; return; }
            if (http.Request.Headers.Authorization != "Bearer " + Secret) { Interlocked.Increment(ref BadAuthorization); http.Response.StatusCode = 403; return; }
            int active;
            lock (lifecycle) { if (Active == 0) idle = Signal(); active = ++Active; MaximumActive = Math.Max(MaximumActive, active); }
            var mode = Mode; var path = http.Request.Path.ToString(); var trace = http.TraceIdentifier;
            if (Events.Count < 1000) Events.Enqueue(new { trace, mode, path, active, phase = "entered" });
            try { await next(); }
            finally
            {
                lock (lifecycle)
                {
                    var remaining = --Active;
                    if (Events.Count < 1000) Events.Enqueue(new { trace, mode, path, active = remaining, phase = "exited" });
                    if (remaining == 0) idle.TrySetResult();
                }
            }
        });
        app.MapGet("/redirected", () => { Interlocked.Increment(ref Redirects); return Results.Json(new { leaked = Secret }); });
        app.MapGet("/jira/rest/api/2/field", () => Results.Json(Mode == "sprint-field-missing" ? Array.Empty<object>() :
            new object[] { new { id = "customfield_42424", name = "Not an English label", schema = new { custom = "com.pyxis.greenhopper.jira:gh-sprint" } } }));
        app.MapGet("/jira/rest/api/2/myself", () =>
        {
            var user = new JsonObject
            {
                ["key"] = Mode is "other-account" or "same-name-other-key" ? "stable-person-2" : "stable-person-1",
                ["name"] = Mode == "renamed" ? "renamed.person" : "person.one", ["displayName"] = Mode == "invalid-self" ? null : "Одинаковое отображаемое имя",
                ["active"] = Mode != "inactive"
            };
            if (Mode == "missing-user-key") user.Remove("key");
            if (Mode == "oversize-self") user["padding"] = new string('x', 65537);
            return Results.Json(user);
        });
        app.MapGet("/jira/rest/api/2/search", async (HttpContext http) =>
        {
            if (!Projection(http) || http.Request.Query["maxResults"] != "50" ||
                http.Request.Query["jql"] != "assignee = currentUser() ORDER BY id ASC") return Results.BadRequest();
            Searches.Add(http.Request.Query["jql"].ToString());
            if (Mode == "hold")
            {
                Entered.TrySetResult();
                try { await Release.Task.WaitAsync(http.RequestAborted); } finally { Exited.TrySetResult(); }
            }
            if (Mode == "html") return Results.Content("<html>" + Secret + "</html>", "text/html");
            if (Mode == "bad-json") return Results.Content("{ \"body\": \"" + Secret, "application/json");
            if (Mode == "oversize") return Results.Content("{\"padding\":\"" + new string('x', 1024 * 1024 + 1) + "\"}", "application/json");
            if (Mode == "chunked-oversize")
            {
                http.Response.ContentType = "application/json";
                await http.Response.StartAsync(http.RequestAborted);
                // Bounded fixture stream; no Content-Length to bypass the early header check.
                var chunk = new byte[4096]; Array.Fill(chunk, (byte)'x');
                try { for (var index = 0; index < 257; index++) await http.Response.Body.WriteAsync(chunk, http.RequestAborted); }
                catch (OperationCanceledException) { }
                return Results.Empty;
            }
            if (Mode == "shape") return Results.Json(new { secret = Secret });
            var start = int.Parse(http.Request.Query["startAt"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var maximum = Mode == "clamped" ? 2 : 50;
            var total = Mode switch { "clamped" => 3, "empty" or "shrunk" => 0, "negative-total" => -1, "short-progress" => 1, "capacity" => 20000, _ => 51 };
            var count = Mode is "empty" or "shrunk" or "empty-progress" ? 0 : Mode == "too-many" ? 51 : Mode == "short-progress" ? 2 : Math.Min(maximum, Math.Max(0, total - start));
            var issues = new JsonArray(Enumerable.Range(start + 1, count).Select(id => (JsonNode)Issue(id.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray());
            if (Mode == "duplicates") issues[1] = issues[0]!.DeepClone();
            if (Mode == "duplicate-key") issues[1]!["key"] = issues[0]!["key"]!.GetValue<string>();
            return Results.Json(new JsonObject { ["startAt"] = Mode == "wrong-start" ? start + 1 : start, ["maxResults"] = Mode == "zero-max" ? 0 : Mode == "large-max" ? 51 : maximum, ["total"] = total, ["issues"] = issues });
        });
        app.MapGet("/jira/rest/api/2/issue/{id}", (string id, HttpContext http) =>
        {
            if (!Projection(http)) return Results.BadRequest();
            if (Mode == "redirect") return Results.Redirect("/redirected");
            if (Mode == "oversize-issue") return Results.Json(new { body = new string('x', 65537), secret = Secret });
            var status = Mode switch { "denied" => 403, "unauthorized" => 401, "not-found" => 404, "server-error" => 503, "rate-limit" => 429, _ => 200 };
            return status != 200 ? Results.Json(new { secret = Secret }, statusCode: status) : Results.Json(Issue(Mode == "wrong-issue" ? "2" : id));
        });
    }
    private JsonObject Issue(string id)
    {
        var fields = new JsonObject
        {
            ["summary"] = Mode == "long-title" ? new string('x', 1001) : "Задача с длинным русским названием " + id,
            ["status"] = Mode == "invalid-status" ? null : new JsonObject { ["id"] = "3", ["name"] = "На проверке" },
            ["assignee"] = Mode == "unassigned" ? null : new JsonObject { ["key"] = Mode is "reassigned" or "wrong-assignee" ? "stable-person-2" : "stable-person-1", ["name"] = "person.one", ["displayName"] = "Исполнитель" },
            ["updated"] = Mode switch { "invalid-date" => "not-a-date", "local-date" => "2026-12-09T12:15:00", "time-only" => "12:15:00Z", "utc-date" => "2026-12-09T12:15:00.123Z", "colon-offset" => "2026-12-09T12:15:00+03:00", _ => "2026-12-09T12:15:00.123+0300" }
        };
        if (Mode == "missing-assignee") fields.Remove("assignee");
        var issue = new JsonObject { ["id"] = Mode == "invalid-id" ? "../1" : id, ["key"] = "TASK-" + id, ["fields"] = fields };
        if (Mode == "numeric-id") issue["id"] = 1;
        if (Mode == "missing-key") issue.Remove("key");
        if (Mode != "sprint-field-missing")
        {
            issue.Remove("fields");
            var versions = new JsonObject(); foreach (var field in fields) versions[field.Key] = new JsonObject { ["1"] = field.Value?.DeepClone() };
            var sprint = new JsonObject { ["1"] = new JsonArray("legacy Java toString deliberately not parsed"), ["2"] = SprintValues() };
            if (Mode == "sprint-no-v2") sprint.Remove("2");
            versions["customfield_42424"] = sprint;
            if (Mode == "sprint-omitted") versions.Remove("customfield_42424");
            issue["versionedRepresentations"] = versions;
        }
        return issue;
    }
    private bool Projection(HttpContext http) => Mode == "sprint-field-missing" ? http.Request.Query["fields"] == "summary,status,assignee,updated" && !http.Request.Query.ContainsKey("expand") :
        http.Request.Query["fields"] == "summary,status,assignee,updated,customfield_42424" && http.Request.Query["expand"] == "versionedRepresentations";
    private JsonNode? SprintValues()
    {
        if (Mode == "sprint-null") return null;
        if (Mode == "sprint-string") return JsonValue.Create("untrusted sprint string " + Secret);
        var state = Mode switch { "sprint-future" => "future", "sprint-closed" => "closed", "sprint-invalid-state" => "ACTIVE", _ => "active" };
        var sprint = new JsonObject { ["id"] = Mode == "sprint-invalid-id" ? 0 : 7, ["name"] = Mode == "sprint-long-name" ? new string('x', 513) : "Спринт, state=CLOSED [имя]", ["state"] = state };
        if (Mode == "sprint-missing-name") sprint.Remove("name");
        return Mode switch
        {
            "sprint-active" or "sprint-future" or "sprint-closed" or "sprint-invalid-state" or "sprint-invalid-id" or "sprint-long-name" or "sprint-missing-name" => new JsonArray(sprint),
            "sprint-multiple" => new JsonArray(sprint, new JsonObject { ["id"] = 8, ["name"] = "Прошлый", ["state"] = "closed" }),
            "sprint-duplicate" => new JsonArray(sprint, sprint.DeepClone()),
            "sprint-overflow" => new JsonArray(Enumerable.Range(1, 65).Select(_ => sprint.DeepClone()).ToArray()),
            _ => new JsonArray()
        };
    }
}
