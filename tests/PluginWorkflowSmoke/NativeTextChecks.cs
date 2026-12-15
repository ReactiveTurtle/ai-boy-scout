using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api.Worktrees;

internal static class NativeTextChecks
{
    public static async Task InspectAsync(string output, CancellationToken token)
    {
        await using var provider = new ServiceCollection().AddLogging().AddSessionManagement(Path.Combine(output, "real-native.db")).BuildServiceProvider();
        var file = Directory.GetFiles(Path.Combine(output, "real-native-state"), "*.ai.json").Single();
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(file, token));
        using var native = await provider.GetRequiredService<ISessionTransport>().ConnectChatAsync(saved.RootElement.GetProperty("chatId").GetGuid(), token);
        var messages = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId + "/message?limit=100&order=asc", token))!;
        await File.WriteAllTextAsync(Path.Combine(output, "real-native-inspection.json"), messages.ToJsonString(), token);
        foreach (var message in messages["data"]!.AsArray().Where(message => message?["type"]?.GetValue<string>() == "assistant")) Console.WriteLine(message?["error"]?.ToJsonString() ?? "Assistant without error");
    }
    public static async Task RunAsync(string output, CancellationToken token)
    {
        var wire = new Wire(); var chats = new Chats(); var agent = new PluginTextAgent(chats, new Transport(wire));
        var id = Guid.NewGuid(); var state = Path.Combine(output, "native-wire");
        var answer = await agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token);
        Check(answer == "Изменить staged значение" && wire.Prompts == 1 && chats.Created == 1, "Native proposal admission failed");
        Check(answer == await agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token) && wire.Prompts == 1, "Native recovery repeated input");
        wire.Instructions = "changed"; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token)); wire.Instructions = PluginTextAgent.Contract;
        wire.Allow = true; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token)); wire.Allow = false;
        wire.Tool = true; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token)); wire.Tool = false;
        wire.Foreign = true; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token)); wire.Foreign = false;
        wire.Failure = true; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token)); wire.Failure = false;
        wire.Input = null; await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "staged-only context", state, token));
        Check(wire.Prompts == 1 && chats.Created == 1, "Unknown native admission created a second input/chat");
        await Reject(() => agent.SuggestAsync(id, output, "fixture/text", "exact", "different context", state, token));
        var interrupted = Guid.NewGuid(); var marker = Path.Combine(state, interrupted.ToString("N") + ".ai.json");
        // A crash after intent but before known chat address must fail closed, not invent a replacement chat.
        await File.WriteAllTextAsync(marker + ".creating", "intent", token);
        await Reject(() => agent.SuggestAsync(interrupted, output, "fixture/text", "exact", "staged-only context", state, token));
        Check(chats.Created == 1, "Unknown native create was repeated");
        var allWire = new Wire { InstructionKey = "plugin-commit-all", ExpectedContract = PluginTextAgent.CommitAllContract };
        var allChats = new Chats(); var allAgent = new PluginTextAgent(allChats, new Transport(allWire));
        var allId = Guid.NewGuid(); var allState = Path.Combine(output, "native-all-wire");
        var allAnswer = await allAgent.ComposeAsync(allId, output, "fixture/text", "exact", "final prepared diff, all changes", allState, token);
        Check(allAnswer == await allAgent.ComposeAsync(allId, output, "fixture/text", "exact", "final prepared diff, all changes", allState, token) && allWire.Prompts == 1 && allChats.Created == 1, "All-commit recovery repeated input");
        allWire.Instructions = PluginTextAgent.Contract;
        await Reject(() => allAgent.ComposeAsync(allId, output, "fixture/text", "exact", "final prepared diff, all changes", allState, token));
        allWire.Instructions = PluginTextAgent.CommitAllContract; allWire.Allow = true;
        await Reject(() => allAgent.ComposeAsync(allId, output, "fixture/text", "exact", "final prepared diff, all changes", allState, token));
        Check(allWire.Prompts == 1, "Changed all-commit instructions/permissions readmitted input");
        var worktreeWire = new Wire { InstructionKey = "plugin-worktree-plan", ExpectedContract = PluginTextAgent.WorktreeContract,
            ResponseText = "{\"kind\":\"question\",\"question\":\"Какая ветка является непосредственной базой?\"}" };
        var worktreeChats = new Chats(); var worktreeAgent = new PluginTextAgent(worktreeChats, new Transport(worktreeWire));
        var worktreeId = Guid.NewGuid(); var worktreeState = Path.Combine(output, "native-worktree-wire");
        var worktreeAnswer = await worktreeAgent.PlanAsync(worktreeId, output, "fixture/text", "exact", "refs and project rules", worktreeState, token);
        Check(worktreeAnswer == worktreeWire.ResponseText && worktreeAnswer == await worktreeAgent.PlanAsync(worktreeId, output, "fixture/text", "exact", "refs and project rules", worktreeState, token) && worktreeWire.Prompts == 1 && worktreeChats.Created == 1, "Worktree planning recovery repeated input/chat");
        worktreeWire.Instructions = PluginTextAgent.CommitAllContract;
        await Reject(() => worktreeAgent.PlanAsync(worktreeId, output, "fixture/text", "exact", "refs and project rules", worktreeState, token));
        worktreeWire.Instructions = PluginTextAgent.WorktreeContract; worktreeWire.Allow = true;
        await Reject(() => worktreeAgent.PlanAsync(worktreeId, output, "fixture/text", "exact", "refs and project rules", worktreeState, token));
        worktreeWire.Allow = false; worktreeWire.Tool = true;
        await Reject(() => worktreeAgent.PlanAsync(worktreeId, output, "fixture/text", "exact", "refs and project rules", worktreeState, token));
        Check(worktreeWire.Prompts == 1, "Worktree recovery re-admitted input after contract/permission/tool rejection");
        Console.WriteLine("PASS production commit-text adapter: exact model, read-back before input/recovery, deny-all, foreign/tool rejection, one input/chat, unknown create/admission never repeated.");
    }
    public static async Task RealAsync(string output, string? selectedModel, CancellationToken token)
    {
        var services = new ServiceCollection().AddLogging().AddSessionManagement(Path.Combine(output, "real-native.db"));
        await using var provider = services.BuildServiceProvider(); await provider.InitializeSessionManagementAsync(token);
        var transport = provider.GetRequiredService<ISessionTransport>(); using var host = await transport.ConnectAsync(token);
        var selected = (await host.Client.GetFromJsonAsync<JsonObject>("api/model/default", token))?["data"] ?? throw new Exception("No selected native model");
        var model = selectedModel ?? selected["providerID"]!.GetValue<string>() + "/" + selected["id"]!.GetValue<string>();
        var context = JsonSerializer.Serialize(new { staged = new { comparison = "Staged", files = new[] { new { path = "fixture.ts", patch = "@@ -1 +1 @@\n-export const value = 1;\n+export const value = 2;" } } } });
        var state = Path.Combine(output, "real-native-state"); var requestId = Guid.NewGuid();
        var agent = new PluginTextAgent(provider.GetRequiredService<IChatSessions>(), transport);
        var answer = await agent.SuggestAsync(requestId, output, model, null, context, state, token);
        Check(answer == await agent.SuggestAsync(requestId, output, model, null, context, state, token), "Real native recovery changed answer");
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(state, requestId.ToString("N") + ".ai.json"), token));
        var chatId = saved.RootElement.GetProperty("chatId").GetGuid(); using var native = await transport.ConnectChatAsync(chatId, token);
        var info = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId, token))!["data"]!;
        Check(info["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Missing native-create provenance");
        await File.WriteAllTextAsync(Path.Combine(output, "real-native-result.json"), JsonSerializer.Serialize(new { passed = true, requestId, chatId, model, answer, denyAll = true, tools = 0, proposalOnly = true, sameInputRecovered = true }), token);
        Console.WriteLine($"PASS real production commit-text adapter: {model}, deny-all, contract read-back, native provenance, no tools or commit, exact recovery; {output}");
    }
    private static async Task Reject(Func<Task> action) { try { await action(); } catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ModuleContracts.Plugins.PluginTextFailureException) { return; } throw new Exception("Invalid native state accepted"); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Chats : IChatSessions
    {
        public int Created;
        public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) { Created++; return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
        public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Transport(Wire wire) : ISessionTransport
    {
        public string RegistrationPath => "fixture";
        public Uri RegisteredAddress() => new("http://fixture/");
        public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => Task.FromResult<IRegisteredChatConnection>(new Connection(id, wire));
        private sealed class Connection(Guid id, Wire wire) : IRegisteredChatConnection
        {
            public Guid ChatId => id; public string NativeSessionId => "ses_commit_fixture"; public string Version => "fixture-v2"; public int ProcessId => 1;
            public HttpClient Client { get; } = new(wire, false) { BaseAddress = new("http://fixture/") };
            public void Dispose() => Client.Dispose();
        }
    }
    private sealed class Wire : HttpMessageHandler
    {
        public string? Instructions; public JsonObject? Input; public bool Allow, Tool, Foreign, Failure; public int Prompts;
        public string InstructionKey = "plugin-commit-message", ExpectedContract = PluginTextAgent.Contract;
        public string? ResponseText;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/instructions/entries/" + InstructionKey) && request.Method == HttpMethod.Put) { Instructions = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!["value"]!.GetValue<string>(); return Ok(new { }); }
            if (path.EndsWith("/instructions/entries")) return Ok(new { data = Instructions is null ? Array.Empty<object>() : new object[] { new { key = InstructionKey, value = Instructions } } });
            if (path.EndsWith("/model")) { var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!; Check(body["model"]?["providerID"]?.GetValue<string>() == "fixture" && body["model"]?["id"]?.GetValue<string>() == "text" && body["model"]?["variant"]?.GetValue<string>() == "exact", "Exact model changed"); return Ok(new { }); }
            if (path.EndsWith("/prompt")) { Check(Instructions == ExpectedContract && !Allow, "Instructions missing before admission"); var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!; Input = new() { ["type"] = "user", ["id"] = body["id"]!.DeepClone(), ["text"] = body["text"]!.DeepClone() }; Prompts++; return Ok(new { }); }
            if (path.EndsWith("/inbox")) return Ok(new { data = Array.Empty<object>() });
            if (path.EndsWith("/message"))
            {
                var messages = new JsonArray();
                if (Input is not null) { messages.Add(Input.DeepClone()); messages.Add(new JsonObject { ["type"] = "assistant", ["time"] = new JsonObject { ["completed"] = 1 }, ["content"] = new JsonArray(new JsonObject { ["type"] = Tool ? "tool" : "text", ["text"] = ResponseText ?? JsonSerializer.Serialize(new { message = "Изменить staged значение" }) }) }); }
                if (Foreign) messages.Add(new JsonObject { ["type"] = "user", ["id"] = "msg_foreign", ["text"] = "foreign" });
                if (Failure && messages.Count > 1) messages[1]!["error"] = new JsonObject { ["type"] = "provider.free-limit", ["message"] = "Fixture quota reached" };
                return Ok(new { data = messages });
            }
            if (path.EndsWith("/interrupt")) return Ok(new { });
            if (request.Method == HttpMethod.Get && path.EndsWith("ses_commit_fixture")) return Ok(new { data = new { id = "ses_commit_fixture", permissions = new[] { new { action = "*", resource = "*", effect = Allow ? "allow" : "deny" } } } });
            throw new Exception("Unexpected native action: " + request.Method + " " + path);
        }
        private static HttpResponseMessage Ok(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
