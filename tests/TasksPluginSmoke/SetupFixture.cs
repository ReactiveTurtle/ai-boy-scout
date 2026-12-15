using System.Net.Http.Json;
using System.Text.Json.Nodes;

static class SetupFixture
{
    internal static async Task Run(HttpClient http, SourceFixture fixture, Guid first, Guid second, string jiraUrl, CancellationToken token)
    {
        var prefix = $"/api/plugins/tasks/projects/{second}";
        var sourceUrl = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451";
        async Task<JsonObject> Get(string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing setup JSON");
        async Task<JsonObject> Post(string path, object input, int status = 200)
        {
            using var response = await http.PostAsJsonAsync(path, input, token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check((int)response.StatusCode == status, $"Setup {path} expected {status}, got {response.StatusCode}: {text}");
            Check(!text.Contains("owned-fixture-token-not-a-real-credential-7d3e61bf"), "Setup leaked credential");
            return JsonNode.Parse(text)!.AsObject();
        }
        var initial = await Get(prefix + "/jira");
        Check(initial["setupCompleted"]?.GetValue<bool>() == false && initial["sourceUrl"] is null, "Missing durable setup state or environment credentials incorrectly complete onboarding");
        var revision = initial["revision"]!.GetValue<int>();
        var input = new { requestId = Guid.NewGuid(), expectedRevision = revision, sourceUrl };
        await Post(prefix + "/jira/setup", input with { sourceUrl = "https://foreign.invalid/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" }, 400);
        fixture.Mode = "denied";
        try { await Post(prefix + "/jira/setup", input, 502); }
        finally { fixture.Mode = "success"; }
        Check((await Get(prefix + "/jira"))["setupCompleted"]!.GetValue<bool>() == false, "Failed validation marked setup complete");

        fixture.Mode = "hold"; fixture.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); fixture.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = Post(prefix + "/jira/setup", input, 409);
        try
        {
            await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await Post(prefix + "/jira", new { requestId = Guid.NewGuid(), expectedRevision = revision, baseUrl = jiraUrl, token = (string?)null });
        }
        finally { fixture.Release.TrySetResult(); await held; fixture.Mode = "success"; }
        Check((await Get(prefix + "/jira"))["setupCompleted"]!.GetValue<bool>() == false, "Concurrent credential edit bypassed setup CAS");
        revision++;
        input = input with { requestId = Guid.NewGuid(), expectedRevision = revision };
        await Post(prefix + "/jira/setup", input);
        var configured = await Get(prefix + "/jira");
        Check(configured["setupCompleted"]!.GetValue<bool>() && configured["sourceUrl"]!.GetValue<string>() == sourceUrl && configured["revision"]!.GetValue<int>() == revision + 1, "Validated setup/source was not persisted");
        var calls = fixture.ConfigCalls;
        await Post(prefix + "/jira/setup", input);
        Check(fixture.ConfigCalls == calls, "Completed setup replay performed upstream reads again");
        Check((await Get(prefix + "/receipts/" + input.requestId))["state"]!.GetValue<string>() == "Completed", "Setup receipt unavailable");
        await Post(prefix + "/jira/setup", input with { sourceUrl = sourceUrl.Replace("quickFilter=3451", "quickFilter=3452") }, 409);
        using (var response = await http.GetAsync($"/api/plugins/tasks/projects/{first}/receipts/{input.requestId}", token)) Check((int)response.StatusCode == 404, "Setup receipt leaked across projects");
        await Post(prefix + "/jira", new { requestId = Guid.NewGuid(), expectedRevision = revision + 1, baseUrl = jiraUrl, token = (string?)null });
        configured = await Get(prefix + "/jira");
        Check(configured["setupCompleted"]!.GetValue<bool>() && configured["sourceUrl"]!.GetValue<string>() == sourceUrl, "Ordinary settings edit reset onboarding/source");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
