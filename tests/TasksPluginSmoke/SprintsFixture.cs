using System.Net.Http.Json;
using System.Text.Json.Nodes;

static class SprintsFixture
{
    internal static async Task Run(HttpClient http, MonitoringFixture jira, Guid project, Guid second, string data, CancellationToken token)
    {
        var path = $"/api/plugins/tasks/projects/{project}/jira/monitor";
        async Task<JsonObject> Read() => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing monitor");
        async Task Command(string action)
        {
            var state = await Read(); using var response = await http.PostAsJsonAsync(path, new { requestId = Guid.NewGuid(), expectedRevision = state["monitor"]?["revision"]?.GetValue<int>() ?? 0, action }, token);
            Check(response.IsSuccessStatusCode, "Sprint monitor command failed");
        }
        async Task<JsonObject> Until(Func<JsonObject, bool> condition)
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(25);
            while (DateTimeOffset.UtcNow < until) { var state = await Read(); if (condition(state)) return state; await Task.Delay(100, token); }
            throw new Exception("Sprint state not reached");
        }
        jira.SprintScenario = true; await Command("start");
        var initial = await Until(value => value["monitor"]?["items"]?.AsArray().Count == 51 && value["monitor"]?["lastCycleAt"] is not null);
        var items = initial["monitor"]!["items"]!.AsArray();
        foreach (var (id, state) in new[] { ("9001", "active"), ("9002", "future"), ("9003", "closed") })
            Check(Issue(items, id)["sprints"]!["items"]![0]!["state"]!.GetValue<string>() == state, "Wrong initial sprint state: " + id);
        Check(Issue(items, "9004")["sprints"]!["items"]!.AsArray().Count == 2, "Sprint history lost");
        Check(Issue(items, "9005")["sprints"]!["error"] is not null && Issue(items, "9006")["sprints"]!["items"]!.AsArray().Count == 0, "Unknown sprint and confirmed absence confused");
        var firstSeen = items[0]!["firstObservedAt"]!.GetValue<string>();
        jira.Reassigned = true; jira.SprintClosed = true; await Command("refresh");
        var refreshed = await Until(value => value["monitor"]!["items"]!.AsArray().Any(row => row!["issue"]!["id"]!.GetValue<string>() == "9001" && row["issue"]!["assigneeKey"]!.GetValue<string>() == "stable-other"));
        items = refreshed["monitor"]!["items"]!.AsArray();
        Check(Issue(items, "9001")["sprints"]!["items"]![0]!["state"]!.GetValue<string>() == "closed" && items[0]!["firstObservedAt"]!.GetValue<string>() == firstSeen, "Sprint state failed to update after reassignment or history lost");
        await Command("pause"); await Until(value => value["active"]?.GetValue<bool>() == false);
        var file = Path.Combine(data, "tasks", project.ToString("N") + ".json");
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!.AsObject();
        Issue(snapshot["monitor"]!["items"]!.AsArray(), "9006").AsObject().Remove("sprints");
        await File.WriteAllTextAsync(file, snapshot.ToJsonString(), token);
        Verify(await Read());
        var other = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/tasks/projects/{second}/jira/monitor", token);
        Check(other?["monitor"] is null, "Sprint metadata leaked between projects");
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(data)!, "sprints-result.json"), "{\"passed\":true,\"actualPrivateWorker\":true,\"reassignmentUpdatesSprintState\":true,\"legacyUnknown\":true}", token);
    }
    internal static void Verify(JsonObject view)
    {
        var items = view["monitor"]!["items"]!.AsArray();
        Check(Issue(items, "9001")["sprints"]!["items"]![0]!["state"]!.GetValue<string>() == "closed", "Reload/restart lost saved sprint state");
        Check(Issue(items, "9006")["sprints"] is null && items.Count == 51, "Legacy unknown lost after reload/restart");
    }
    private static JsonNode Issue(JsonArray items, string id) => items.Single(row => row!["issue"]!["id"]!.GetValue<string>() == id)!["issue"]!;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
