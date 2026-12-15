using System.Text.Json;
using TodoGraph.TasksPlugin;

static class SprintTests
{
    internal static async Task Run(JiraSource reader, AssignmentFixture fixture, Guid project, JiraAccount account, CancellationToken token)
    {
        foreach (var state in new[] { "active", "future", "closed" })
        {
            fixture.Mode = "sprint-" + state;
            var value = (await reader.Issue(project, account, "1", token)).Issue;
            Check(value.Sprints is { Error: null } && value.Sprints.Items.Single().State == state && value.Sprints.Items[0].Name == "Спринт, state=CLOSED [имя]", "Sprint state/name incorrectly parsed: " + state);
        }
        foreach (var mode in new[] { "success", "sprint-null" })
        {
            fixture.Mode = mode; var issue = (await reader.Issue(project, account, "1", token)).Issue;
            Check(issue.Sprints is { Error: null, Items.Count: 0 }, "Confirmed empty/null sprint not represented");
        }
        foreach (var mode in new[] { "sprint-field-missing", "sprint-no-v2", "sprint-omitted", "sprint-string", "sprint-invalid-state", "sprint-invalid-id", "sprint-long-name", "sprint-missing-name", "sprint-duplicate", "sprint-overflow" })
        {
            fixture.Mode = mode; var issue = (await reader.Issue(project, account, "1", token)).Issue;
            Check(issue.Title.Length > 0 && issue.Sprints is { Error: not null, Items.Count: 0 }, "Unknown sprint damaged base issue or became no-sprint: " + mode);
            Check(!JsonSerializer.Serialize(issue, TaskJson.Default.JiraAssignedIssue).Contains(AssignmentFixture.Secret), "Unknown sprint leaked raw value");
        }
        fixture.Mode = "sprint-multiple";
        var page = await reader.Assigned(project, account, 0, token);
        Check(page.Items.Count == 50 && page.Items.All(value => value.Sprints is { Error: null, Items.Count: 2 }), "Sprint metadata lost in assignment page");
        var original = page.Items[0];
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(original, TaskJson.Default.JiraAssignedIssue))!.AsObject(); json.Remove("sprints");
        var legacy = JsonSerializer.Deserialize(json.ToJsonString(), TaskJson.Default.JiraAssignedIssue)!;
        Check(legacy.Id == original.Id && legacy.Sprints is null, "Legacy absence became confirmed no-sprint");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
