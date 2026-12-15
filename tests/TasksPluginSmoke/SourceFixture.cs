using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

sealed class SourceFixture
{
    internal string Mode = "success";
    internal int Active, MaximumActive, ConfigCalls, Writes;
    internal bool ShapeDiagnosticsVerified;
    internal bool EditmodelParserVerified;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource OwnerFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Map(WebApplication jira, string secret)
    {
        jira.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/jira/rest")) { await next(); return; }
            if (context.Request.Method != "GET") { Interlocked.Increment(ref Writes); context.Response.StatusCode = 405; return; }
            var active = Interlocked.Increment(ref Active); int before;
            do { before = MaximumActive; } while (active > before && Interlocked.CompareExchange(ref MaximumActive, active, before) != before);
            try { await next(); } finally { Interlocked.Decrement(ref Active); }
        });
        jira.MapGet("/jira/rest/api/2/serverInfo", (HttpContext http) => http.Request.Headers.Authorization != "Bearer " + secret ? Results.Unauthorized() :
            Results.Json(new { deploymentType = "Server", versionNumbers = new[] { Mode == "version" ? 9 : 8, 20, 28 } }));
        jira.MapGet("/jira/rest/greenhopper/1.0/rapidviewconfig/editmodel.json", async (HttpContext http) =>
        {
            Interlocked.Increment(ref ConfigCalls);
            if (http.Request.Headers.Authorization != "Bearer " + secret) return Results.Unauthorized();
            if (Mode == "hold")
            {
                Entered.TrySetResult();
                try { await Release.Task.WaitAsync(http.RequestAborted); }
                catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
            }
            if (Mode == "denied") return Results.Json(new { secret }, statusCode: 403);
            if (Mode == "redirect") return Results.Redirect("/redirected");
            if (Mode == "html") return Results.Content("<html>login</html>", "text/html");
            if (Mode == "shape") return Results.Json(new { unexpected = secret });
            if (Mode == "shape-config") return Results.Json(new Dictionary<string, object?>
            {
                [secret] = "unknown-field-value-not-for-output",
                ["id"] = 58,
                ["quickFilterConfig"] = new { quickFilters = new[] { new { id = 3451, name = secret, jql = secret, jqlQuery = secret, valid = false } } },
                ["errorMessages"] = new[] { secret }
            });
            if (Mode == "shape-types") return Results.Json(new { id = secret, quickFilters = new[] { new { id = secret, name = new { hidden = secret }, jql = (object?)null, valid = true } }, quickFilterConfig = secret, model = (object?)null });
            if (Mode == "shape-wide")
            {
                var item = new[] { new { id = secret, name = secret, jql = secret, jqlQuery = secret, valid = false } };
                var container = new Dictionary<string, object?> { ["id"] = item, ["rapidViewId"] = item, ["quickFilters"] = item, ["quickFilterConfig"] = item, ["quickFiltersConfig"] = item };
                return Results.Json(new { quickFilters = new { quickFilters = (object?)null }, quickFilterConfig = container, quickFiltersConfig = container, model = container, data = container });
            }
            if (Mode == "oversize") return Results.Json(new { padding = new string('x', 1024 * 1024 + 1) });
            if (Mode == "legacy") return Results.Json(new { rapidViewId = 58, quickFilters = new { rapidViewId = 58, quickFilters = new[] { new { id = 3451, name = "Legacy", jql = "must-not-be-selected" } } } });
            var filterId = Mode == "missing" ? 3452 : 3451;
            var entry = new JsonObject { ["id"] = filterId, ["name"] = "Точный фильтр с длинным русским названием", ["query"] = "assignee in (\"person-a\", \"person-b\") AND labels = \"sprint-source\"", ["description"] = "Fixture", ["position"] = 1 };
            if (Mode == "query-missing") { entry.Remove("query"); entry["jql"] = "must-not-be-used"; }
            if (Mode == "query-type") entry["query"] = 123;
            if (Mode == "query-null") entry["query"] = null;
            if (Mode == "query-empty") entry["query"] = "  ";
            if (Mode == "query-long") entry["query"] = new string('x', 16001);
            if (Mode == "filter-string") entry["id"] = "3451";
            if (Mode == "invalid") entry["valid"] = false;
            var entries = new JsonArray(new JsonObject { ["id"] = 3450, ["name"] = "Не выбранный фильтр", ["query"] = "must-not-be-selected" }, entry);
            if (Mode == "duplicate") entries.Add(entry.DeepClone());
            var model = new JsonObject { ["rapidViewId"] = Mode == "model-board" ? 59 : 58, ["quickFilters"] = entries };
            var config = new JsonObject { ["id"] = Mode == "board" ? 59 : 58, ["quickFilterConfig"] = model };
            if (Mode == "board-missing") config.Remove("id");
            if (Mode == "board-string") config["id"] = "58";
            if (Mode == "model-board-missing") model.Remove("rapidViewId");
            if (Mode == "model-board-string") model["rapidViewId"] = "58";
            return Results.Json(config);
        });
        jira.MapGet("/jira/rest/agile/1.0/board/{boardId:int}/sprint", (HttpContext http, int boardId, int startAt) =>
        {
            if (http.Request.Headers.Authorization != "Bearer " + secret) return Results.Unauthorized();
            if (boardId != 58 || http.Request.Query["state"] != "active" || http.Request.Query["maxResults"] != "20") return Results.BadRequest();
            if (Mode == "sprint-error") return Results.StatusCode(503);
            var count = Mode == "pages" && startAt == 0 ? 20 : Mode == "empty" ? 0 : 1;
            return Results.Json(new { startAt, isLast = Mode != "pages" || startAt > 0, values = Enumerable.Range(startAt + 1, count).Select(id => new { id = 1000 + id, name = "Активный спринт с длинным названием " + id, state = "active" }).ToArray() });
        });
    }
    internal async Task Run(HttpClient http, Guid first, Guid second, string jiraUrl, CancellationToken token)
    {
        var source = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451";
        string Path(Guid project, string area, string? url = null) => $"/api/plugins/tasks/projects/{project}/jira/source/{area}?sourceUrl=" + Uri.EscapeDataString(url ?? source);
        async Task<JsonObject> Read(string path, int status = 200)
        {
            using var response = await http.GetAsync(path, token); var text = await response.Content.ReadAsStringAsync(token);
            Check((int)response.StatusCode == status, $"Source {path} expected {status}, got {response.StatusCode}: {text}");
            Check(!text.Contains("owned-fixture-token-not-a-real-credential-7d3e61bf"), "Source leaked fake credential");
            return JsonNode.Parse(text)!.AsObject();
        }
        var filter = await Read(Path(first, "filter"));
        Check(filter["quickFilterId"]!.GetValue<int>() == 3451 && filter["jql"]!.GetValue<string>().Contains("person-b"), "Filter was replaced with currentUser or another condition");
        foreach (var mode in new[] { "legacy", "model-board", "board-missing", "board-string", "model-board-missing", "model-board-string", "query-missing", "query-type", "query-null", "query-empty", "query-long", "duplicate", "filter-string", "invalid" })
        { Mode = mode; await Read(Path(first, "filter"), 422); }
        Mode = "success"; EditmodelParserVerified = true;
        var sprints = await Read(Path(first, "sprints") + "&startAt=0"); Check(sprints["items"]!.AsArray().Count == 1, "Active sprint missing");
        var calls = ConfigCalls;
        foreach (var url in new[] { "https://foreign.invalid/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451", source + "&quickFilter=1", source + "&token=must-not-be-sent", source.Replace("rapidView=58", "rapidView=-1"), source.Replace("secure/RapidBoard.jspa", "rest/api/2/myself") })
            await Read(Path(first, "filter", url), 400);
        Check(calls == ConfigCalls, "Invalid source reached Jira");
        foreach (var mode in new[] { "version", "shape", "board", "missing", "oversize", "html" }) { Mode = mode; await Read(Path(first, "filter"), 422); }
        Mode = "shape-config"; var diagnostics = await Read(Path(first, "filter"), 422); var message = diagnostics["error"]!.GetValue<string>();
        Check(diagnostics["code"]!.GetValue<string>() == "JiraSourceCompatibility" && message.Contains("jira-editmodel-shape-v1") &&
            message.Contains("$.quickFilters=Missing") && message.Contains("$.quickFilterConfig.quickFilters=Array(1)") &&
            message.Contains("$.quickFilterConfig.quickFilters[0].id=Number") && message.Contains("$.quickFilterConfig.quickFilters[0].jql=String") &&
            message.Contains("$.quickFilterConfig.quickFilters[0].valid=Boolean") && message.Contains("$.errorMessages=Array(1)"), "Known-field shape projection missing: " + diagnostics);
        Check(!message.Contains("3451") && !message.Contains("unknown-field-value-not-for-output") && !message.Contains("False") && !message.Contains("True") && message.Length < 4096,
            "Shape diagnostics exposed scalar values or exceeded finite projection budget");
        Mode = "shape-types"; message = (await Read(Path(first, "filter"), 422))["error"]!.GetValue<string>();
        Check(message.Contains("$.quickFilters[0].id=String") && message.Contains("$.quickFilters[0].name=Object(1)") &&
            message.Contains("$.quickFilters[0].jql=Null") && message.Contains("$.quickFilterConfig=String") && message.Contains("$.model=Null") && !message.Contains("hidden"), "Shape projection did not handle scalar/null/container safely");
        Mode = "shape-wide"; message = (await Read(Path(first, "filter"), 422))["error"]!.GetValue<string>();
        Check(message.Length < 4096 && message.Contains("[projection-limit]"), "Large allowlisted shape was not explicitly bounded");
        ShapeDiagnosticsVerified = true;
        foreach (var mode in new[] { "denied", "redirect" }) { Mode = mode; await Read(Path(first, "filter"), 502); }
        Mode = "pages"; sprints = await Read(Path(first, "sprints") + "&startAt=0"); Check(sprints["items"]!.AsArray().Count == 20 && sprints["nextStartAt"]!.GetValue<int>() == 20, "Pagination truncated");
        sprints = await Read(Path(first, "sprints") + "&startAt=20"); Check(sprints["items"]!.AsArray().Count == 1 && sprints["nextStartAt"] is null, "Last page missing");
        await Read(Path(first, "sprints") + "&startAt=1", 400);
        Mode = "empty"; Check((await Read(Path(first, "sprints") + "&startAt=0"))["items"]!.AsArray().Count == 0, "Confirmed empty not represented");
        Mode = "sprint-error"; await Read(Path(first, "sprints") + "&startAt=0", 502);
        Mode = "hold"; Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); Release = new(TaskCreationOptions.RunContinuationsAsynchronously); MaximumActive = 0;
        var held = Read(Path(first, "filter"));
        try
        {
            await Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Read(Path(second, "filter"), 429); await Read(Path(first, "sprints") + "&startAt=0", 429);
            using var check = await http.PostAsJsonAsync($"/api/plugins/tasks/projects/{second}/jira/check", (object?)null, token);
            Check(check.StatusCode == HttpStatusCode.TooManyRequests && MaximumActive == 1, "Check/source/project requests bypassed shared Jira admission");
        }
        finally { Release.TrySetResult(); await held; Mode = "success"; }
        await Read(Path(first, "filter")); Check(Writes == 0, "Source attempted to mutate Jira");
        Mode = "hold"; Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); Release = new(TaskCreationOptions.RunContinuationsAsynchronously); Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously); OwnerFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Path(first, "filter")); request.Headers.Add("X-Owned-Observe-Cancel", "source-cancel");
            var cancelled = http.SendAsync(request, cancellation.Token);
            try
            {
                await Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token); cancellation.Cancel();
                try { using var unexpected = await cancelled; throw new Exception("Source request did not cancel"); } catch (OperationCanceledException) { }
                await Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                // Client cancellation/upstream abort precede the owner's finally. Observe the
                // actual root request-frame exit before asserting that its private lease retired.
                await OwnerFinished.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            finally { Release.TrySetResult(); Mode = "success"; }
        }
        await Read(Path(first, "filter"));
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
