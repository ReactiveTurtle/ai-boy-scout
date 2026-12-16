using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ModuleContracts.Inbox;

sealed class MonitoringFixture
{
    internal bool OtherAccount, HoldSecondPage, Reassigned;
    internal bool StatusScenario;
    internal bool TerminalScenario;
    internal int StatusGeneration;
    internal bool SprintScenario;
    internal bool SprintClosed;
    internal int Searches, Batches;
    internal int? HoldIssueId;
    internal TaskCompletionSource Entered = Signal(), Release = Signal(), Cancelled = Signal();
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Hold() { HoldSecondPage = true; Entered = Signal(); Release = Signal(); Cancelled = Signal(); }
    internal void Map(WebApplication jira, string secret)
    {
        jira.MapGet("/jira/rest/api/2/field", () => Results.Json(new[] { new { id = "customfield_42424", name = "Sprint fixture", schema = new { custom = "com.pyxis.greenhopper.jira:gh-sprint" } } }));
        jira.MapGet("/jira/rest/api/2/search", async (HttpContext http) =>
        {
            if (http.Request.Headers.Authorization != "Bearer " + secret) return Results.Unauthorized();
            var light = http.Request.Query["fields"] == "status,assignee" && !http.Request.Query.ContainsKey("expand");
            if ((!light && (http.Request.Query["fields"] != "summary,status,assignee,updated,customfield_42424" || http.Request.Query["expand"] != "versionedRepresentations")) || http.Request.Query["maxResults"] != "50") return Results.BadRequest();
            var jql = http.Request.Query["jql"].ToString(); var start = int.Parse(http.Request.Query["startAt"].ToString());
            int[] ids;
            if (jql == "assignee = currentUser() ORDER BY id ASC")
            {
                Interlocked.Increment(ref Searches);
                ids = Enumerable.Range(9001, 51).Where(id => !Reassigned || id is not (9001 or 9002 or 9003)).ToArray();
                if (start == 50 && HoldSecondPage)
                {
                    Entered.TrySetResult();
                    try { await Release.Task.WaitAsync(http.RequestAborted); }
                    catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
                }
            }
            else if (TerminalScenario && jql == "assignee = currentUser() AND status NOT IN (3,4) ORDER BY id ASC")
            {
                Interlocked.Increment(ref Searches); ids = [];
            }
            else if (jql.StartsWith("id in (", StringComparison.Ordinal) && jql.EndsWith(") ORDER BY id ASC", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref Batches);
                ids = jql[7..jql.IndexOf(')')].Split(',').Select(int.Parse).Where(id => !Reassigned || id != 9002).ToArray();
            }
            else return Results.BadRequest();
            return Results.Json(new { startAt = start, maxResults = 50, total = ids.Length, issues = ids.Skip(start).Take(50).Select(id => light ? LightIssue(id) : Issue(id)).ToArray() });
        });
        jira.MapGet("/jira/rest/api/2/issue/{id:int}", async (HttpContext http, int id) =>
        {
            if (http.Request.Headers.Authorization != "Bearer " + secret) return Results.Unauthorized();
            if (http.Request.Query["fields"] != "summary,status,assignee,updated,customfield_42424" || http.Request.Query["expand"] != "versionedRepresentations") return Results.BadRequest();
            Interlocked.Increment(ref Batches);
            if (HoldIssueId == id) { Entered.TrySetResult(); await Release.Task.WaitAsync(http.RequestAborted); }
            return Reassigned && id == 9002 ? Results.NotFound() : Results.Json(Issue(id));
        });
    }
    private object LightIssue(int id)
    {
        var issue = System.Text.Json.JsonSerializer.SerializeToNode(BaseIssue(id))!.AsObject();
        var fields = issue["fields"]!.AsObject(); fields.Remove("summary"); fields.Remove("updated"); return issue;
    }
    private object Issue(int id)
    {
        var issue = System.Text.Json.JsonSerializer.SerializeToNode(BaseIssue(id))!.AsObject();
        var fields = issue["fields"]!.AsObject(); var versions = new JsonObject();
        foreach (var field in fields) versions[field.Key] = new JsonObject { ["1"] = field.Value?.DeepClone() };
        var sprints = new JsonArray();
        if (SprintScenario && id % 6 is 1 or 2 or 3 or 4)
        {
            var state = id % 6 == 1 ? SprintClosed ? "closed" : "active" : id % 6 == 2 ? "future" : "closed";
            sprints.Add(new JsonObject { ["id"] = 4000 + id, ["name"] = id % 6 == 4 ? "Спринт с очень длинным русским названием без потери текста и без уменьшения шрифта — планирование следующего этапа разработки" : "TL Sprint " + id, ["state"] = state });
            if (id % 6 == 4) sprints.Add(new JsonObject { ["id"] = 5000 + id, ["name"] = "Текущий спринт", ["state"] = "active" });
        }
        var sprint = new JsonObject { ["2"] = sprints };
        if (SprintScenario && id % 6 == 5) sprint.Remove("2");
        versions["customfield_42424"] = sprint; issue.Remove("fields"); issue["versionedRepresentations"] = versions;
        return issue;
    }
    private object BaseIssue(int id) => new
    {
        id = id.ToString(System.Globalization.CultureInfo.InvariantCulture), key = "MONITOR-" + id,
        fields = new
        {
            summary = Reassigned && id == 9001 ? "Изменённая задача после переназначения" : "Задача наблюдения с длинным русским названием " + id,
            status = new { id = StatusScenario ? StatusGeneration >= 4 && id == 9005 ? "10" : StatusGeneration > 0 && id == 9001 ? "9" : id % 2 == 0 && StatusGeneration != 2 ? "4" : "3" : "3",
                name = StatusScenario ? StatusGeneration >= 4 && id == 9005 ? "Ещё новый статус" : StatusGeneration > 0 && id == 9001 ? "Новый статус" : id % 2 == 0 && StatusGeneration != 2 ? StatusGeneration >= 3 ? "Завершено (переименовано)" : "Завершено" : "В работе" : Reassigned && id == 9001 ? "Готово" : "В работе" },
            assignee = Reassigned && id == 9003 ? null : new { key = Reassigned && id == 9001 ? "stable-other" : "stable-person", name = "person", displayName = Reassigned && id == 9001 ? "Другой исполнитель" : "Пользователь тестовой Jira" },
            updated = "2026-12-09T12:15:00.123+0300"
        }
    };
    internal async Task Run(HttpClient http, Guid project, Guid second, Settings settings, ChoicesFixture choices, string data, CancellationToken token)
    {
        var path = $"/api/plugins/tasks/projects/{project}/jira/monitor";
        async Task<JsonObject> Read() => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing monitor state");
        async Task<JsonObject> Post(string url, object body, int expected = 200)
        {
            using var response = await http.PostAsJsonAsync(url, body, token); var text = await response.Content.ReadAsStringAsync(token);
            Check((int)response.StatusCode == expected, $"Monitor expected {expected}, got {response.StatusCode}: {text}");
            Check(!text.Contains("owned-fixture-token-not-a-real-credential-7d3e61bf"), "Monitor leaked secret");
            return JsonNode.Parse(text)!.AsObject();
        }
        async Task<JsonObject> Until(Func<JsonObject, bool> condition, int seconds = 20)
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(seconds); JsonObject? last = null;
            while (DateTimeOffset.UtcNow < until) { last = await Read(); if (condition(last)) return last; await Task.Delay(100, token); }
            throw new Exception("Monitor did not reach expected state: " + last);
        }
        async Task Command(string action)
        {
            var current = await Read(); await Post(path, new { requestId = Guid.NewGuid(), expectedRevision = current["monitor"]?["revision"]?.GetValue<int>() ?? 0, action });
        }
        Check((await Read())["monitor"] is null && Searches == 0, "GET implicitly began observation");
        Hold(); var startId = Guid.NewGuid(); var start = new { requestId = startId, expectedRevision = 0, action = "start" };
        await Post(path, start); await Post(path, start);
        await Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        var partial = await Read(); Check(partial["monitor"]!["items"]!.AsArray().Count == 50, "Ready page hidden by a delayed second page");
        Check(partial["monitor"]!["lastCycleAt"] is null, "Incomplete cycle reported complete");
        using (var busy = await http.PostAsJsonAsync($"/api/plugins/tasks/projects/{second}/jira/check", (object?)null, token)) Check((int)busy.StatusCode == 429, "Worker and API bypass shared Jira gate");
        await Command("pause"); HoldSecondPage = false; Release.TrySetResult();
        var paused = await Until(value => value["active"]?.GetValue<bool>() == false);
        Check(paused["monitor"]!["items"]!.AsArray().Count == 50 && !paused["monitor"]!["enabled"]!.GetValue<bool>(), "Late page overwrote pause");
        await Command("resume");
        var discovered = await Until(value => value["monitor"]!["items"]!.AsArray().Count == 51 && value["monitor"]!["lastCycleAt"] is not null);
        var firstSeen = discovered["monitor"]!["items"]![0]!["firstObservedAt"]!.GetValue<string>();
        var schedule = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(data, "tasks", project.ToString("N") + ".json"), token))!["monitor"]!;
        var completed = DateTimeOffset.Parse(schedule["lastCycleAt"]!.GetValue<string>());
        var nextAt = DateTimeOffset.Parse(schedule["nextAt"]!.GetValue<string>());
        Check(nextAt - completed == TimeSpan.FromHours(1), "Automatic Jira cycle is not scheduled one hour after completion");
        Check(DateTimeOffset.Parse(schedule["cycleStartedAt"]!.GetValue<string>()) == nextAt, "Next cycle start disagrees with durable schedule");
        var idleCalls = Searches + Batches;
        for (var read = 0; read < 5; read++) await Read();
        await Task.Delay(2500, token);
        Check(Searches + Batches == idleCalls, "Local monitor GET or idle worker tick contacted Jira before next hour");
        Reassigned = true;
        await Command("refresh"); // Explicit refresh bypasses the pending hourly schedule.
        var changed = await Until(value => value["monitor"]!["items"]!.AsArray().Any(row => row!["issue"]!["id"]!.GetValue<string>() == "9001" && row["issue"]!["assigneeKey"]!.GetValue<string>() == "stable-other"));
        Check(DateTimeOffset.UtcNow < nextAt && Searches + Batches > idleCalls, "Manual refresh waited for the automatic hourly schedule");
        var items = changed["monitor"]!["items"]!.AsArray();
        Check(items.Count == 51 && items[0]!["firstObservedAt"]!.GetValue<string>() == firstSeen && items[0]!["issue"]!["status"]!.GetValue<string>() == "Готово", "Reassignment lost identity/history/current status");
        Check(items.Single(row => row!["issue"]!["id"]!.GetValue<string>() == "9002")!["error"] is not null, "Unavailable issue deleted or shown fresh");
        Check(items.Single(row => row!["issue"]!["id"]!.GetValue<string>() == "9003")!["issue"]!["assigneeKey"] is null, "Unassignment not updated");
        OtherAccount = true; choices.Available = false; await Command("refresh");
        await Until(value => value["monitor"]!["problem"]?["delivery"]?.GetValue<string>() == "Undelivered");
        Check((await Read())["monitor"]!["items"]!.AsArray().Count == 51, "Account mismatch or AInbox outage lost observations");
        OtherAccount = false; choices.Available = true; await Command("publish");
        var blocked = await Until(value => value["monitor"]!["problem"]?["decisionId"] is not null);
        var reply = new { requestId = Guid.NewGuid(), expectedRevision = blocked["monitor"]!["revision"]!.GetValue<int>(), decisionId = blocked["monitor"]!["problem"]!["decisionId"]!.GetValue<long>(), optionId = "retry" };
        await Post(path + "/reply", reply); await Post(path + "/reply", reply);
        Check((await Read())["monitor"]!["problem"] is null, "Addressed retry did not continue existing monitoring");
        OtherAccount = true; await Command("refresh");
        blocked = await Until(value => value["monitor"]!["problem"]?["decisionId"] is not null);
        await choices.ReplyAsync(blocked["monitor"]!["problem"]!["decisionId"]!.GetValue<long>(), "defer", token);
        await Until(value => value["monitor"]!["enabled"]?.GetValue<bool>() == false && value["monitor"]!["problem"] is null, 25);
        OtherAccount = false;
        var calls = Searches + Batches;
        await settings.SetEnabledAsync(project, "tasks", false, token);
        await Task.Delay(1500, token);
        Check(calls == Searches + Batches, "Disabled/paused plugin continued reading Jira");
        using (var forbidden = await http.GetAsync(path, token)) Check((int)forbidden.StatusCode == 403, "Disabled monitor was accessible");
        await settings.SetEnabledAsync(project, "tasks", true, token);
        var prior = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/tasks/projects/{project}/receipts/{startId}", token);
        Check(prior?["state"]?.GetValue<string>() == "Completed", "Monitor receipt unavailable");
        using var isolated = await http.GetAsync($"/api/plugins/tasks/projects/{second}/receipts/{startId}", token); Check((int)isolated.StatusCode == 404, "Monitor receipt leaked across projects");
        await File.WriteAllTextAsync(Path.Combine(data, "..", "hourly-result.json"), System.Text.Json.JsonSerializer.Serialize(new { passed = true, actualPrivateHttp = true, intervalSeconds = (nextAt - completed).TotalSeconds, localReadsDoNotCallJira = true, idleTicksDoNotCallJira = true, manualRefreshBeforeDue = true, wallClockHourWaited = false }), token);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}

sealed class ChoicesFixture : IInboxChoiceRequests
{
    internal bool Available = true;
    private long next;
    private readonly ConcurrentDictionary<string, InboxChoiceRequest> requests = new();
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest input, CancellationToken token)
    {
        if (!Available) throw new IOException("Owned AInbox fixture unavailable");
        return Task.FromResult(requests.GetOrAdd(input.ExternalId, key => new(Interlocked.Increment(ref next), key, "Pending", null)));
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(requests.Values.Where(row => status is null || row.Status == status).ToArray());
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    {
        var pair = requests.Single(row => row.Value.Id == id);
        var updated = requests.AddOrUpdate(pair.Key, pair.Value, (_, row) => row with { Reply = new(optionId, null, "OwnedFixture") }); return Task.FromResult(updated);
    }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    {
        var pair = requests.Single(row => row.Value.Id == id); requests[pair.Key] = pair.Value with { Status = "Resolved" }; return Task.CompletedTask;
    }
    public Task CancelAsync(long id, CancellationToken token) => Task.CompletedTask;
}
