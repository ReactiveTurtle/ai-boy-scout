using TodoGraph.Api.OpenCode;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = timeout.Token;
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
await using var app = builder.Build(); app.UseWebSockets();
var state = new State(); var wire = new Wire(state); var transport = new Transport(state);
app.MapGet("/api/session/{id}", (string id, HttpRequest request) =>
{ Check(request.Headers.Authorization == "Basic fixture", "Authenticated session read."); return Results.Json(new { data = new { id, permissions = state.Permissions } }); });
app.MapPatch("/api/session/{id}", async (HttpRequest request) =>
{
    Check(request.Headers.Authorization == "Basic fixture", "Authenticated permission change.");
    var payload = await request.ReadFromJsonAsync<JsonObject>(token); var permissions = payload!["permissions"]!.AsArray();
    Check(permissions.All(rule => rule?["effect"]?.GetValue<string>() == "deny" || rule?["action"]?.GetValue<string>() is var action &&
        (action == state.Name + "_files" || action == state.Name + "_read")), "Only the two read-only grants.");
    state.Permissions = permissions.DeepClone().AsArray(); return Results.Ok();
});
app.MapGet("/api/experimental/client-mcp", async (HttpContext context) =>
{
    Check(context.Request.Headers.Authorization == "Basic fixture", "Authenticated MCP connection.");
    Check(context.Request.Query["location[directory]"] == state.Directory, "Pinned MCP location.");
    using var socket = await context.WebSockets.AcceptWebSocketAsync(); var peer = new Peer(socket);
    try
    {
        Check((await peer.Rpc("tools/list", new(), token))["error"] is not null, "Tools unavailable before initialize.");
        await peer.Rpc("initialize", new() { ["protocolVersion"] = "2025-11-25" }, token);
        var catalog = (await peer.Rpc("tools/list", new(), token))["result"]!["tools"]!.AsArray();
        Check(catalog.Count == 2 && catalog[0]!["name"]!.GetValue<string>() == "files" && catalog[1]!["name"]!.GetValue<string>() == "read", "Only material tools.");
        await state.Peers.Writer.WriteAsync(peer, token); await peer.Done.Task.WaitAsync(context.RequestAborted);
        await socket.ReceiveAsync(new ArraySegment<byte>(new byte[64]), context.RequestAborted);
    }
    catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
});
await app.StartAsync(token); transport.Address = app.Urls.Single();
var input = new ReviewInputSnapshot(state.Directory, "fixture-base", "fixture-inputs", Enumerable.Range(1, 25)
    .Select(i => new ReviewInputFile("after/file-" + i + ".cs", i == 1 ? new string('ж', 20000) : "code", "fixture-sha-" + i)).ToArray(), "fixture/checker", null, ProjectReviewRules.CheckerContractVersion);
var rule = new ProjectReviewRule("A", "One assigned invariant", "AGENTS.md", "Exact source", RuleVerificationKind.Source);
var profile = new ProcessDto(Guid.NewGuid(), "Fixture", false, "fixture/checker", null, null, []);
var agent = new OpenCodeRuleReviewAgent(transport, wire); var attempt = Guid.NewGuid();
Task Demand(CancellationToken ct) { ct.ThrowIfCancellationRequested(); if (!state.Alive) throw new UnauthorizedAccessException("Lease revoked"); return Task.CompletedTask; }
var report = await agent.CheckAsync(state.Chat, attempt, rule, input, profile, Demand, token);
Check(report.RuleId == rule.Id && report.AttemptId == attempt && wire.Calls == 1 && state.GuardChecks == 7, "Result identity and negative tool checks.");
Check(state.Permissions.Count == 1 && state.Permissions[0]!["effect"]!.GetValue<string>() == "deny", "Permissions revoked after review.");
await agent.CheckAsync(state.Chat, attempt, rule, input, profile, Demand, token); Check(wire.Calls == 1, "Restart reads saved turn without repeating work.");
state.Permissions.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
try { await agent.CheckAsync(state.Chat, Guid.NewGuid(), rule, input, profile, Demand, token); throw new Exception("Broad permission accepted."); }
catch (UnauthorizedAccessException) { }
Check(state.Permissions.Any(x => x?["action"]?.GetValue<string>() == "execute"), "Permission drift was not silently repaired.");
try { OpenCodeRuleReviewAgent.Parse(RuleReviewJson.Write(report with { RuleId = "OTHER" }), rule.Id, attempt); throw new Exception("Foreign report accepted."); }
catch (InvalidOperationException) { }
state.Chat = Guid.NewGuid(); state.Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
var definition = TodoGraph.Domain.Processes.Process.Create("Collector process", "Inspect project rules");
definition.SetOpenCodeProfile("fixture/checker", "Fixture", null);
var collectionInput = new RuleCollectionInput(state.Directory, definition.Id, 0, ProcessTextCodec.Write(definition),
    [new("AGENTS.md", ".", new string('ж', 20000), "fixture-source-hash")], "fixture/checker", null, RuleCollection.ContractVersion, "fixture-input");
var collectionId = Guid.NewGuid(); var collector = new OpenCodeRuleCollectionAgent(transport, wire);
var collected = await collector.CollectAsync(collectionId, state.Chat, collectionInput, Demand, token);
Check(collected.CollectionId == collectionId && collected.Rules.Count == 1 && wire.Calls == 2 && state.GuardChecks == 14, "Collector did not use bounded readonly native material tools.");
Check(state.Permissions.Count == 1, "Collector grants were not revoked.");
await collector.CollectAsync(collectionId, state.Chat, collectionInput, Demand, token);
Check(wire.Calls == 2, "Collector replay repeated a saved model turn.");
state.Permissions.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
try { await collector.CollectAsync(Guid.NewGuid(), state.Chat, collectionInput, Demand, token); throw new Exception("Collector accepted broad permissions."); }
catch (UnauthorizedAccessException) { }
state.Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    wire.AfterReads = () => { state.Alive = false; cancelled.Cancel(); };
    var interrupted = wire.Interrupts;
    try { await collector.CollectAsync(Guid.NewGuid(), state.Chat, collectionInput, Demand, cancelled.Token); throw new Exception("Revoked collector completed."); }
    catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
    finally { wire.AfterReads = null; state.Alive = true; }
    Check(wire.Interrupts == interrupted + 1 && state.Permissions.Count == 1, "Cancelled collector did not revoke tools and interrupt its own turn.");
}
state.Chat = Guid.NewGuid(); state.Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
var stageRule = new StageRuleRequirement("stage:A", StageRuleOrigin.Stage, "A", "One stage obligation", null, null, [], null);
var stageInputs = new StageRuleAttemptInputs(StageRuleCheckAttempts.ContractVersion, "fixture-plan", "fixture-state", state.Directory,
    "fixture/stage-checker", "high", JsonSerializer.SerializeToElement(new { description = "Pinned stage task" }),
    Enumerable.Range(1, 23).Select(i => { var text = i == 1 ? new string('ж', 20000) : "pinned"; return new RuleSource("file-" + i + ".cs", text, RuleReviewInputs.Hash(text)); }).ToArray());
var stageAssignment = new StageRuleCheckerAssignment(Guid.NewGuid(), Guid.NewGuid(), stageRule.Key, stageRule, "fixture-stage-hash", stageInputs);
var stageChecker = new OpenCodeStageRuleChecker(transport, wire); var beforeStage = wire.Calls;
var stageAnswer = await stageChecker.CheckAsync(state.Chat, stageAssignment, true, Demand, token);
Check(stageAnswer is not null && wire.Calls == beforeStage + 1 && state.Permissions.Count == 1, "Stage checker readonly turn or cleanup failed.");
await stageChecker.CheckAsync(state.Chat, stageAssignment, false, Demand, token);
Check(wire.Calls == beforeStage + 1, "Stage recovery resubmitted saved work.");
Check(await stageChecker.CheckAsync(state.Chat, stageAssignment with { AttemptId = Guid.NewGuid() }, false, Demand, token) is null && wire.Calls == beforeStage + 1, "Unknown stage turn was blindly submitted.");
try { OpenCodeStageRuleChecker.DemandEnvelope(stageAnswer!, stageAssignment with { CheckId = Guid.NewGuid() }); throw new Exception("Foreign stage envelope accepted."); }
catch (InvalidDataException) { }
state.Permissions.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
try { await stageChecker.CheckAsync(state.Chat, stageAssignment with { AttemptId = Guid.NewGuid() }, true, Demand, token); throw new Exception("Broad stage permission accepted."); }
catch (UnauthorizedAccessException) { }
Check(state.Permissions.Any(item => item?["action"]?.GetValue<string>() == "execute"), "Stage silently repaired broadened permissions.");
state.Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    var interrupted = wire.Interrupts; wire.AfterReads = () => { state.Alive = false; cancelled.Cancel(); };
    try { await stageChecker.CheckAsync(state.Chat, stageAssignment with { AttemptId = Guid.NewGuid() }, true, Demand, cancelled.Token); throw new Exception("Revoked stage checker completed."); }
    catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
    finally { wire.AfterReads = null; state.Alive = true; }
    Check(wire.Interrupts == interrupted + 1 && state.Permissions.Count == 1, "Revoked stage grants/turn not cleaned up.");
}
await app.StopAsync(token);
Console.WriteLine("PASS: production native adapter and authenticated WebSocket MCP; exact one-rule identity; pagination/fragments; foreign caller/path/extra args/oversized read/unknown tools/revoked lease denied; deny cleanup; saved turn; broad permissions rejected.");
Console.WriteLine("PASS: separate collector contract/native adapter; pinned process and source reads; exact stage/citation; negative material tools; saved collector turn; deny cleanup and broad-permission rejection.");
Console.WriteLine("PASS: stage checker native HTTP/WebSocket; one namespaced requirement and unspecified own kind; shared pinned editions; exact envelope; two bounded caller-bound tools; unknown-send read-only recovery; saved-turn replay; broad/revoked permissions fail closed.");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class State
{
    public Guid Chat = Guid.NewGuid(); public string Name => "tg_rule_" + Chat.ToString("N");
    public string Directory = Path.GetFullPath("."); public bool Alive = true; public int GuardChecks;
    public JsonArray Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
    public Channel<Peer> Peers = Channel.CreateUnbounded<Peer>();
}
sealed class Transport(State state) : ISessionTransport
{
    public string Address = ""; public string RegistrationPath => "fixture"; public Uri RegisteredAddress() => new(Address);
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token)
    { if (id != state.Chat) throw new Exception("Unregistered chat."); return Task.FromResult<IRegisteredChatConnection>(new Connection(Address, id)); }
    private sealed class Connection(string address, Guid chat) : IRegisteredChatConnection
    {
        public Guid ChatId => chat; public string NativeSessionId => "ses_fixture"; public int ProcessId => 1; public string Version => "fixture";
        public HttpClient Client { get; } = Create(address);
        private static HttpClient Create(string address) { var client = new HttpClient { BaseAddress = new(address) }; client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "fixture"); return client; }
        public void Dispose() => Client.Dispose();
    }
}
sealed class Wire(State state) : ITextAgentSessions
{
    public int Calls, Interrupts; public Action? AfterReads; private readonly Dictionary<string, string> saved = [];
    public Task<string> CreateSessionAsync(Guid process, string role, CancellationToken token) => throw new Exception("Must use registered chat.");
    public Task<string?> ReadAnswerAsync(string session, string message, CancellationToken token) => Task.FromResult(saved.GetValueOrDefault(message));
    public Task<bool> IsActiveAsync(string session, CancellationToken token) => Task.FromResult(false);
    public Task InterruptAsync(string session, CancellationToken token) { Interrupts++; return Task.CompletedTask; }
    public async Task<string> AnswerAsync(ProcessDto process, string session, string message, string contract, string context, CancellationToken token)
    {
        Calls++; var data = JsonNode.Parse(context)!;
        var collection = data["collectionId"] is not null;
        var stage = data["requirementKey"] is not null;
        if (stage ? !contract.Contains("STAGE RULE CHECKER") || data["requirementKey"]!.GetValue<string>() != "stage:A" || data["requirement"]?["verificationKind"] is not null || process.OpenCodeModel != "fixture/stage-checker" || process.OpenCodeVariant != "high" :
            collection ? !contract.Contains("RULE COLLECTOR") || !contract.Contains("DRAFT") : data["rule"]?["id"]?.GetValue<string>() != "A" || data["rules"] is not null || !contract.Contains("exactly the one assigned")) throw new Exception("Wrong rule-agent focus.");
        var peer = await state.Peers.Reader.ReadAsync(token);
        try
        {
            var files = new List<JsonNode>(); var after = 0;
            do { var page = Payload(await peer.Tool("files", new() { ["after"] = after }, session, token)); files.AddRange(page["files"]!.AsArray().Select(x => x!.DeepClone())); after = page["nextAfter"]?.GetValue<int>() ?? -1; } while (after >= 0);
            if (files.Count != (collection ? 2 : 25)) throw new Exception("Pagination skipped files.");
            async Task Reject(string tool, JsonObject args, string? caller)
            { if ((await peer.Tool(tool, args, caller, token))["isError"]?.GetValue<bool>() != true) throw new Exception("Forbidden call accepted."); state.GuardChecks++; }
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, null);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, "ses_foreign");
            await Reject("read", new() { ["fileId"] = 999, ["offset"] = 0, ["length"] = 1 }, session);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 16385 }, session);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1, ["taskId"] = "foreign" }, session);
            await Reject("execute", new(), session);
            state.Alive = false; await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, session); state.Alive = true;
            var sourceAlias = stage ? 3 : collection ? 2 : 1;
            var first = Payload(await peer.Tool("read", new() { ["fileId"] = sourceAlias, ["offset"] = 0, ["length"] = 16384 }, session, token));
            var second = Payload(await peer.Tool("read", new() { ["fileId"] = sourceAlias, ["offset"] = 16384, ["length"] = 16384 }, session, token));
            if (first["text"]!.GetValue<string>().Length != 16384 || second["end"]!.GetValue<int>() != 20000) throw new Exception("Fragment boundary wrong.");
            AfterReads?.Invoke(); token.ThrowIfCancellationRequested();
            if (stage) saved[message] = RuleReviewJson.Write(new { attemptId = data["attemptId"]!.GetValue<Guid>(), checkId = data["checkId"]!.GetValue<Guid>(),
                requirementKey = "stage:A", inputsSha256 = data["inputsSha256"]!.GetValue<string>(), outcome = "Blocked", summary = "Unvalidated native fixture opinion", evidence = Array.Empty<object>(), findings = Array.Empty<object>() });
            else if (collection)
            {
                var processText = Payload(await peer.Tool("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 16384 }, session, token))["text"]!.GetValue<string>();
                var collectedStage = ProcessTextCodec.Read(processText).Blocks[0].Stages[0].Id;
                saved[message] = RuleReviewJson.Write(new RuleCollectionDraft(data["collectionId"]!.GetValue<Guid>(),
                    [new("A", "Fixture collected obligation", RuleVerificationKind.Execution, ".", [new("AGENTS.md", 0, 1, "ж")], [new(collectedStage, "Fixture stage applicability")], null)],
                    [new("AGENTS.md", "RulesExtracted", "Fixture source examined")], []));
            }
            else saved[message] = RuleReviewJson.Write(new RuleCheckReport("A", data["attemptId"]!.GetValue<Guid>(), RuleCheckOutcome.NoViolation, "Fixture observation", [new("after/file-1.cs", 0, 20000)], []));
            return saved[message];
        }
        finally { peer.Done.TrySetResult(); }
    }
    private static JsonObject Payload(JsonObject result)
    { if (result["isError"]?.GetValue<bool>() == true) throw new Exception(result.ToJsonString()); return JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject(); }
}
sealed class Peer(WebSocket socket)
{
    private int id; public TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<JsonObject> Rpc(string method, JsonObject args, CancellationToken token)
    {
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = args };
        await socket.SendAsync(Encoding.UTF8.GetBytes(request.ToJsonString()), WebSocketMessageType.Text, true, token);
        using var stream = new MemoryStream(); var buffer = new byte[16384]; WebSocketReceiveResult frame;
        do { frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token); stream.Write(buffer, 0, frame.Count); } while (!frame.EndOfMessage);
        return JsonNode.Parse(stream.ToArray())!.AsObject();
    }
    public async Task<JsonObject> Tool(string name, JsonObject args, string? caller, CancellationToken token)
    {
        var parameters = new JsonObject { ["name"] = name, ["arguments"] = args };
        if (caller is not null) parameters["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = caller };
        return (await Rpc("tools/call", parameters, token))["result"]!.AsObject();
    }
}
