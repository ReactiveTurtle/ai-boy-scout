using System.Net.Http.Json;
using System.Text.Json.Nodes;

static class StatusesFixture
{
    internal static async Task Run(HttpClient http, MonitoringFixture jira, Guid project, Guid second, Settings settings, CancellationToken token)
    {
        var prefix = $"/api/plugins/tasks/projects/{project}";
        async Task<JsonObject> Get(string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing status settings JSON");
        async Task<JsonObject> Post(string path, object input, int status = 200)
        {
            using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token);
            Check((int)response.StatusCode == status, $"Status settings expected {status}, got {response.StatusCode}: {text}");
            return JsonNode.Parse(text)!.AsObject();
        }
        async Task<JsonObject> View() => await Get(prefix + "/jira/statuses");
        async Task<JsonObject> Until(Func<JsonObject, bool> condition)
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(20); JsonObject? last = null;
            while (DateTimeOffset.UtcNow < until) { last = await View(); if (condition(last)) return last; await Task.Delay(100, token); }
            throw new Exception("Status catalogue did not reach expected state: " + last);
        }
        async Task Monitor(string action)
        {
            var state = await Get(prefix + "/jira/monitor");
            await Post(prefix + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = state["monitor"]?["revision"]?.GetValue<int>() ?? 0, action });
        }
        var initial = await View(); Check(initial["revision"]!.GetValue<int>() == 0 && initial["items"]!.AsArray().Count == 0, "Empty legacy status preferences unreadable");
        jira.StatusScenario = true;
        await Monitor("start");
        var two = await Until(value => value["items"]!.AsArray().Count == 2);
        var revision = two["revision"]!.GetValue<int>();
        var input = new { requestId = Guid.NewGuid(), expectedRevision = revision, rules = new[] { new { id = "4", color = "#0000FF" }, new { id = "3", color = "#ffff00" } } };
        var receipt = await Post(prefix + "/jira/statuses", input); await Post(prefix + "/jira/statuses", input);
        Check(receipt["statusRevision"]!.GetValue<int>() == revision + 1, "Status receipt revision missing");
        var saved = await View(); Check(Ids(saved) == "4,3" && saved["items"]![0]!["color"]!.GetValue<string>() == "#0000ff", "Order/color not persisted/canonicalized");
        await Post(prefix + "/jira/statuses", input with { rules = new[] { new { id = "4", color = "#ff0000" }, new { id = "3", color = "#ffff00" } } }, 409);
        foreach (var color in new[] { "#fff", "red", "#00zz00", "#ffffff;url(x)" })
            await Post(prefix + "/jira/statuses", new { requestId = Guid.NewGuid(), expectedRevision = revision + 1, rules = new[] { new { id = "4", color }, new { id = "3", color = "#ffffff" } } }, 400);
        await Post(prefix + "/jira/statuses", new { requestId = Guid.NewGuid(), expectedRevision = revision + 1, rules = new[] { new { id = "4", color = "#ffffff" } } }, 409);
        await Post(prefix + "/jira/statuses", new { requestId = Guid.NewGuid(), expectedRevision = revision + 1, rules = new[] { new { id = "3", color = "#ffffff" }, new { id = "3", color = "#000000" } } }, 400);
        await Post(prefix + "/jira/statuses", new { requestId = Guid.NewGuid(), expectedRevision = revision + 1, rules = new[] { new { id = "4", color = "#ffffff" }, new { id = "foreign", color = "#000000" } } }, 400);

        jira.StatusGeneration = 1; await Monitor("refresh");
        var three = await Until(value => value["items"]!.AsArray().Count == 3);
        Check(Ids(three) == "9,4,3", "New status did not prepend without changing known order");
        Check(three["items"]![1]!["color"]!.GetValue<string>() == "#0000ff" && three["items"]![2]!["color"]!.GetValue<string>() == "#ffff00", "Discovery reset user colors");
        await Post(prefix + "/jira/statuses", input); Check(Ids(await View()) == "9,4,3", "Receipt replay erased newly discovered status");
        await Post(prefix + "/jira/statuses", input with { requestId = Guid.NewGuid(), expectedRevision = revision + 1 }, 409);
        var monitor = await Get(prefix + "/jira/monitor");
        Check(string.Join(',', monitor["statuses"]!.AsArray().Select(row => row!["id"]!.GetValue<string>())) == "9,4,3", "Monitor doesn't expose sorting/color rules");
        jira.StatusGeneration = 2; await Monitor("refresh");
        await Until(value => value["items"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "4")!["count"]!.GetValue<int>() == 0);
        Check(Ids(await View()) == "9,4,3", "Status with no tasks forgotten");
        jira.StatusGeneration = 3; await Monitor("refresh");
        var renamed = await Until(value => value["items"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "4")!["name"]!.GetValue<string>().Contains("переименовано"));
        Check(Ids(renamed) == "9,4,3" && renamed["items"]![1]!["color"]!.GetValue<string>() == "#0000ff", "Returning/renamed known status treated as new");
        await Monitor("pause");
        Check((await Get($"/api/plugins/tasks/projects/{second}/jira/statuses"))["items"]!.AsArray().Count == 0, "Status preferences leaked between projects");
        using (var isolated = await http.GetAsync($"/api/plugins/tasks/projects/{second}/receipts/{input.requestId}", token)) Check((int)isolated.StatusCode == 404, "Status receipt leaked between projects");
        await settings.SetEnabledAsync(project, "tasks", false, token);
        using (var disabled = await http.GetAsync(prefix + "/jira/statuses", token)) Check((int)disabled.StatusCode == 403, "Disabled preferences accessible");
        await Post(prefix + "/jira/statuses", input with { requestId = Guid.NewGuid() }, 403);
        await settings.SetEnabledAsync(project, "tasks", true, token);
        Check(Ids(await View()) == "9,4,3", "Enable/disable lost configured status order");
    }
    internal static string Ids(JsonObject view) => string.Join(',', view["items"]!.AsArray().Select(row => row!["id"]!.GetValue<string>()));
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
