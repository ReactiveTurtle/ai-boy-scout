using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.TasksPlugin;

internal static class ResolutionScenario
{
    internal static async Task Run(string relativeOutput)
    {
        var output = Path.GetFullPath(relativeOutput); if (Directory.Exists(output)) throw new Exception("Output must be new.");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20)); var token = budget.Token;
        using var schemaClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        var schema = await schemaClient.GetFromJsonAsync<JsonObject>("http://127.0.0.1:5218/api-docs/openapi.json", token) ?? throw new Exception("Missing active AInbox schema");
        var outcomes = schema["components"]?["schemas"]?["ChoiceOutcome"]?["enum"]?.AsArray().Select(row => row!.GetValue<string>()).ToArray() ?? throw new Exception("ChoiceOutcome schema missing");
        if (!outcomes.SequenceEqual(["applied", "rejected"])) throw new Exception("Runtime contract changed; inspect it before running the fixture.");
        var configuration = new ConfigurationManager { ["Plugins:DataDirectory"] = Path.Combine(output, "scratch") };
        var store = new TaskStore(configuration); var now = DateTimeOffset.UtcNow;
        store.InitializeBoard(null);
        store.Change(null, state => (state with { Monitor = new(true, 1, now, null, [], "discover", 0, now, now,
            Problem: new("JiraTasksAccess", "Owned fixture incident", "owned-fixture-problem", 7)) }, true));
        using var handler = new SchemaHandler(outcomes);
        var choices = new AInboxChoiceRequests(() => new HttpClient(handler, false) { BaseAddress = new("http://owned-ainbox-fixture.invalid/") });
        using var services = new ServiceCollection().AddSingleton<IInboxChoiceRequests>(choices).BuildServiceProvider();
        var work = new MonitorWork(); var board = new BoardLifecycle(store, new Catalog(), null!, null!, null!, work);
        var monitoring = new JiraMonitoring(store, null!, null!, work, null!, null!, null!, null!, services, board);
        // The real worker path consumes an already recorded answer; no live reply/resolve is sent.
        await monitoring.Tick(null, token);
        var state = store.Read(null, value => value);
        if (handler.Outcome != "RetryRequested" || handler.ResolveStatus != 422 || handler.ReplyCalls != 0 || state.Monitor?.Problem?.Delivery != "Undelivered" || state.Monitor.Revision != 1)
            throw new Exception("The suspected resolution mismatch did not reproduce.");
        var result = new { reproduced = true, productionMonitoringAndClient = true, activeAInboxSchema = outcomes,
            wireOutcome = handler.Outcome, schemaFixtureHttp = handler.ResolveStatus, liveAInboxWrites = 0,
            fixtureReplyCalls = handler.ReplyCalls, previouslyRecordedAnswer = "retry", monitorRevision = state.Monitor.Revision,
            monitorProblem = state.Monitor.Problem.Code, delivery = state.Monitor.Problem.Delivery, resumed = false };
        Directory.CreateDirectory(output); var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), json, token); Console.WriteLine(json);
    }
    private sealed class Catalog : IPluginPublicApi
    {
        public Task<JsonObject> DescribeAsync(string id, Guid? projectId, CancellationToken token) => Task.FromResult(new JsonObject { ["available"] = true, ["ownerProjectId"] = null });
        public Task<JsonObject> CatalogAsync(Guid? projectId, CancellationToken token) => throw new Exception("Not part of this fixture");
        public Task<JsonObject> ReadAsync(string id, string operation, string version, Guid? projectId, JsonObject arguments, CancellationToken token) => throw new Exception("Not part of this fixture");
    }
    internal static async Task Verify(string relativeOutput)
    {
        var output = Path.GetFullPath(relativeOutput); if (Directory.Exists(output)) throw new Exception("Output must be new.");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var token = budget.Token;
        using var schemaClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        var schema = await schemaClient.GetFromJsonAsync<JsonObject>("http://127.0.0.1:5218/api-docs/openapi.json", token) ?? throw new Exception("Missing active AInbox schema");
        var outcomes = schema["components"]?["schemas"]?["ChoiceOutcome"]?["enum"]?.AsArray().Select(row => row!.GetValue<string>()).ToArray() ?? throw new Exception("ChoiceOutcome schema missing");
        if (!outcomes.SequenceEqual(["applied", "rejected"])) throw new Exception("Runtime contract changed");
        var results = new List<object>();
        foreach (var (option, lostAck) in new (string?, bool)[] { ("retry", false), ("defer", false), ("cancel", false), (null, false), ("retry", true) })
        {
            var name = option is null ? "pending" : lostAck ? "retry-lost-ack" : option;
            var configuration = new ConfigurationManager { ["Plugins:DataDirectory"] = Path.Combine(output, name) };
            var store = new TaskStore(configuration); store.InitializeBoard(null); var now = DateTimeOffset.UtcNow;
            var account = new JiraAccount("https://owned-jira-fixture.invalid", "fixture-user", "fixture", "Fixture user");
            var issue = new JiraAssignedIssue("9001", "FIXTURE-1", "Preserved history", "3", "In progress", account.Key, account.Name, account.DisplayName, now);
            store.Change(null, state => (state with { Receipts = [new(Guid.NewGuid(), "monitor", "previous-receipt", null, null, 1)],
                Statuses = new(1, [new("3", "In progress", "#123456")]),
                Monitor = new(true, 1, now, account, [new(issue, now, now)], "discover", 0, now, now,
                    Problem: new("JiraTasksAccess", "Owned fixture incident", "owned-fixture-problem", 7)) }, true));
            var before = store.Read(null, value => value);
            using var handler = new SchemaHandler(outcomes, option, lostAck);
            var choices = new AInboxChoiceRequests(() => new HttpClient(handler, false) { BaseAddress = new("http://owned-ainbox-fixture.invalid/") });
            using var services = new ServiceCollection().AddSingleton<IInboxChoiceRequests>(choices).BuildServiceProvider();
            async Task Tick(TaskStore current)
            {
                var work = new MonitorWork(); var board = new BoardLifecycle(current, new Catalog(), null!, null!, null!, work);
                var monitoring = new JiraMonitoring(current, null!, null!, work, null!, null!, null!, null!, services, board);
                await monitoring.Tick(null, token);
            }
            await Tick(store);
            if (lostAck)
            {
                var uncertain = store.Read(null, value => value);
                Check(handler.AppliedCount == 1 && uncertain.Monitor is { Revision: 1, Problem.Delivery: "Undelivered" }, "Lost resolve ACK cleared the original problem or lost the receipt");
                // Only the scratch fixture advances its due time; the new store models a restart.
                store.Change(null, value => (value with { Monitor = value.Monitor! with { NextAt = DateTimeOffset.UtcNow.AddSeconds(-1) } }, true));
                store = new TaskStore(configuration); await Tick(store);
                Check(handler.ResolveBodies.Count == 2 && handler.ResolveBodies[0] == handler.ResolveBodies[1], "Recovery changed the addressed resolve payload");
            }
            var after = store.Read(null, value => value);
            Check(handler.ReplyCalls == 0 && before.Receipts.SequenceEqual(after.Receipts) && before.Monitor!.Items.SequenceEqual(after.Monitor!.Items) && before.Statuses!.Revision == after.Statuses!.Revision && before.Statuses.Rules.SequenceEqual(after.Statuses.Rules), "Recovery resent reply or changed history/settings");
            if (option is null)
                Check(handler.ResolveBodies.Count == 0 && after.Monitor is { Revision: 1, Problem.Delivery: "pending" }, "Pending without an answer must not resume");
            else
                Check(handler.Outcome == "applied" && handler.ResolveStatus == 200 && handler.AppliedCount == 1 && after.Monitor is { Revision: 2, Problem: null } && after.Monitor.Enabled == (option == "retry"), $"{name}: expected applied resolution and exact monitor transition; got {handler.Outcome}/{handler.ResolveStatus}/{after.Monitor?.Problem?.Delivery}");
            results.Add(new { scenario = name, passed = true, liveAInboxWrites = 0, replyCalls = handler.ReplyCalls, resolveCalls = handler.ResolveBodies.Count, appliedCount = handler.AppliedCount, monitorRevision = after.Monitor!.Revision, enabled = after.Monitor.Enabled, historyPreserved = true });
        }
        Directory.CreateDirectory(output); var json = JsonSerializer.Serialize(new { passed = true, productionMonitoringAndClient = true, activeAInboxSchema = outcomes, scenarios = results }, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), json, token); Console.WriteLine(json);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class SchemaHandler(string[] outcomes, string? option = "retry", bool loseFirstAck = false) : HttpMessageHandler
    {
        internal string? Outcome;
        internal int ResolveStatus, ReplyCalls, AppliedCount;
        internal readonly List<string> ResolveBodies = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host != "owned-ainbox-fixture.invalid") throw new Exception("Fixture cannot reach a live origin");
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/reply", StringComparison.Ordinal)) { ReplyCalls++; throw new Exception("Already answered; must not reply"); }
            if (path == "/v1/requests") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new InboxChoiceRequest(7, "owned-fixture-problem", option is null ? "pending" : AppliedCount == 1 ? "applied" : "answered", option is null ? null : new(option, null, "consumerApi"))) };
            if (path != "/v1/requests/7/resolve") throw new Exception("Unexpected fixture call");
            var text = await request.Content!.ReadAsStringAsync(token); ResolveBodies.Add(text);
            var body = JsonNode.Parse(text); Outcome = body!["outcome"]!.GetValue<string>();
            ResolveStatus = outcomes.Contains(Outcome, StringComparer.Ordinal) ? 200 : 422;
            if (ResolveStatus == 200)
            {
                Check(body["optionId"]!.GetValue<string>() == option, "Wrong addressed option");
                if (AppliedCount == 0) { AppliedCount = 1; if (loseFirstAck) throw new HttpRequestException("Owned fixture lost resolve acknowledgement after recording it"); }
            }
            return new((HttpStatusCode)ResolveStatus) { Content = ResolveStatus == 200
                ? JsonContent.Create(new InboxChoiceRequest(7, "owned-fixture-problem", "applied", new(option!, null, "consumerApi")))
                : JsonContent.Create(new { error = "ChoiceOutcome schema validation fixture" }) };
        }
    }
}
