using TodoGraph.Api.OpenCode;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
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
using static Flow;

static class NativeChecks
{
    public static async Task RunAsync(StageRuleFindingRecheckAssignment assignment, Func<CancellationToken, Task> current)
    {
        CancellationFailure.Verify();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = timeout.Token;
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        await using var app = builder.Build(); app.UseWebSockets(); var state = new NativeState(assignment); var wire = new NativeWire(state);
        app.MapGet("/api/session/{id}", (string id, HttpRequest request) =>
        { Check(request.Headers.Authorization == "Basic fixture" && id == "ses_recheck", "Wrong authenticated session read."); return Results.Json(new { data = new { id, permissions = state.Permissions } }); });
        app.MapPatch("/api/session/{id}", async (HttpRequest request) =>
        {
            Check(request.Headers.Authorization == "Basic fixture", "Missing auth on permission update.");
            var body = await request.ReadFromJsonAsync<JsonObject>(token); var rules = body!["permissions"]!.AsArray();
            Check(rules.All(rule => rule?["effect"]?.GetValue<string>() == "deny" || rule?["action"]?.GetValue<string>() is var action &&
                (action == state.Name + "_files" || action == state.Name + "_read")), "Broader tool permissions granted.");
            state.Permissions = rules.DeepClone().AsArray(); return Results.Ok();
        });
        app.MapGet("/api/experimental/client-mcp", async (HttpContext context) =>
        {
            Check(context.Request.Headers.Authorization == "Basic fixture" && context.Request.Query["location[directory]"] == assignment.Inputs.TargetInputs.WorkingDirectory, "Wrong MCP auth/location.");
            using var socket = await context.WebSockets.AcceptWebSocketAsync(); var peer = new NativePeer(socket);
            try
            {
                Check((await peer.Rpc("tools/list", new(), token))["error"] is not null, "Tools exposed before initialize.");
                await peer.Rpc("initialize", new() { ["protocolVersion"] = "2025-11-25" }, token);
                var catalog = (await peer.Rpc("tools/list", new(), token))["result"]!["tools"]!.AsArray();
                Check(catalog.Count == 2 && catalog[0]!["name"]!.GetValue<string>() == "files" && catalog[1]!["name"]!.GetValue<string>() == "read", "Unexpected rechecker tools.");
                await state.Peers.Writer.WriteAsync(peer, token); await peer.Done.Task.WaitAsync(context.RequestAborted);
                await socket.ReceiveAsync(new ArraySegment<byte>(new byte[64]), context.RequestAborted);
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
        });
        await app.StartAsync(token); var transport = new NativeTransport(state, app.Urls.Single()); var adapter = new OpenCodeStageRuleFindingRechecker(transport, wire);
        async Task Demand(CancellationToken ct) { ct.ThrowIfCancellationRequested(); if (!state.Alive) throw new UnauthorizedAccessException("Fixture lease revoked."); await current(ct); }
        foreach (var outcome in Enum.GetValues<StageRuleFindingRecheckOutcome>())
        {
            state.Assignment = assignment with { RecheckId = Guid.NewGuid() }; state.Outcome = outcome;
            var before = wire.Calls; var answer = await adapter.CheckAsync(state.ChatId, state.Assignment, true, Demand, token) ?? throw new Exception("Missing native opinion.");
            Check(answer.Report.Outcome == outcome && wire.Calls == before + 1 && answer.Raw.Length > 0 && state.Permissions.Count == 1, "Native opinion/cleanup mismatch.");
            var saved = await adapter.CheckAsync(state.ChatId, state.Assignment, false, Demand, token);
            Check(saved!.Raw == answer.Raw && wire.Calls == before + 1, "Saved native turn repeated work.");
        }
        var calls = wire.Calls;
        Check(await adapter.CheckAsync(state.ChatId, assignment with { RecheckId = Guid.NewGuid() }, false, Demand, token) is null && wire.Calls == calls, "Unknown send was resubmitted.");
        state.Permissions.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
        try { await adapter.CheckAsync(state.ChatId, assignment, true, Demand, token); throw new Exception("Broad permissions accepted."); }
        catch (UnauthorizedAccessException) { }
        Check(state.Permissions.Count == 2 && wire.Calls == calls, "Broadened permissions silently repaired."); state.ResetPermissions();
        state.Assignment = assignment with { RecheckId = Guid.NewGuid() }; state.ReturnForeign = true;
        try { await adapter.CheckAsync(state.ChatId, state.Assignment, true, Demand, token); throw new Exception("Foreign native opinion accepted."); }
        catch (StageRuleReportException error) when (error.Code == "ForeignIdentity") { }
        calls = wire.Calls;
        try { await adapter.CheckAsync(state.ChatId, state.Assignment, false, Demand, token); throw new Exception("Foreign saved opinion accepted."); }
        catch (StageRuleReportException error) when (error.Code == "ForeignIdentity") { }
        Check(wire.Calls == calls && state.Permissions.Count == 1, "Invalid saved turn was repaired by a new prompt."); state.ReturnForeign = false;
        state.Assignment = assignment with { RecheckId = Guid.NewGuid() };
        state.AfterReads = () => state.Permissions.Add(new JsonObject { ["action"] = "execute", ["resource"] = "*", ["effect"] = "allow" });
        try { await adapter.CheckAsync(state.ChatId, state.Assignment, true, Demand, token); throw new Exception("Post-answer permission drift accepted."); }
        catch (UnauthorizedAccessException) { }
        finally { state.AfterReads = null; }
        Check(state.Permissions.Count == 1, "Permission drift left active grants.");
        for (var repetition = 0; repetition < 3; repetition++)
        {
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token); var requestedByFixture = false;
            state.Assignment = assignment with { RecheckId = Guid.NewGuid() };
            state.AfterReads = () => { state.Alive = false; requestedByFixture = true; cancelled.Cancel(); };
            var interrupted = wire.Interrupts; var beforeCancellation = wire.Calls;
            try { await adapter.CheckAsync(state.ChatId, state.Assignment, true, Demand, cancelled.Token); throw new Exception("Cancelled recheck succeeded."); }
            catch (Exception error) when (CancellationFailure.IsExpected(error, cancelled.Token, requestedByFixture)) { }
            finally { state.AfterReads = null; state.Alive = true; }
            Check(wire.Calls == beforeCancellation + 1 && wire.Interrupts == interrupted + 1 && state.Permissions.Count == 1 &&
                state.Permissions[0]?["action"]?.GetValue<string>() == "*" && state.Permissions[0]?["resource"]?.GetValue<string>() == "*" &&
                state.Permissions[0]?["effect"]?.GetValue<string>() == "deny", "Cancelled turn/permissions not cleaned up.");
            Check(await adapter.CheckAsync(state.ChatId, state.Assignment, false, Demand, token) is null && wire.Calls == beforeCancellation + 1 &&
                wire.Interrupts == interrupted + 1, "Read-only recovery after cancellation created another model turn.");
        }
        state.Assignment = assignment with { RecheckId = Guid.NewGuid() }; state.Disconnect = true;
        try { await adapter.CheckAsync(state.ChatId, state.Assignment, true, Demand, token); throw new Exception("Disconnected bridge accepted."); }
        catch (InvalidOperationException) { }
        finally { state.Disconnect = false; }
        Check(state.Permissions.Count == 1 && state.GuardChecks >= 7 * 3, "Bounded caller guard or cleanup not exercised.");
        await app.StopAsync(token);
        Console.WriteLine("PASS: finding rechecker real authenticated HTTP/WebSocket; exact original finding/claim focus; source/target pagination/fragments; two bounded caller-bound tools; three opinions/saved-only recovery; foreign/broad/revoked/disconnected fail-closed and deny cleanup.");
    }
}

sealed class NativeState(StageRuleFindingRecheckAssignment assignment)
{
    public Guid ChatId { get; } = Guid.NewGuid(); public string Name => "tg_rule_" + ChatId.ToString("N");
    public StageRuleFindingRecheckAssignment Assignment = assignment;
    public StageRuleFindingRecheckOutcome Outcome; public bool Alive = true, ReturnForeign, Disconnect; public Action? AfterReads; public int GuardChecks;
    public JsonArray Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
    public readonly Channel<NativePeer> Peers = Channel.CreateUnbounded<NativePeer>();
    public void ResetPermissions() => Permissions = JsonNode.Parse("""[{"action":"*","resource":"*","effect":"deny"}]""")!.AsArray();
}
sealed class NativeTransport(NativeState state, string address) : ISessionTransport
{
    public string RegistrationPath => "fixture"; public Uri RegisteredAddress() => new(address);
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token)
    { if (id != state.ChatId) throw new Exception("Unregistered chat."); return Task.FromResult<IRegisteredChatConnection>(new Connection(address, id)); }
    private sealed class Connection(string address, Guid chat) : IRegisteredChatConnection
    {
        public Guid ChatId => chat; public string NativeSessionId => "ses_recheck"; public int ProcessId => 1; public string Version => "fixture";
        public HttpClient Client { get; } = Create(address);
        private static HttpClient Create(string address) { var client = new HttpClient { BaseAddress = new(address) }; client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "fixture"); return client; }
        public void Dispose() => Client.Dispose();
    }
}
sealed class NativeWire(NativeState state) : ITextAgentSessions
{
    public int Calls, Interrupts; private readonly Dictionary<string, string> saved = [];
    public Task<string> CreateSessionAsync(Guid process, string role, CancellationToken token) => throw new Exception("No chat creation in this contract.");
    public Task<string?> ReadAnswerAsync(string session, string message, CancellationToken token) => Task.FromResult(saved.GetValueOrDefault(message));
    public Task<bool> IsActiveAsync(string session, CancellationToken token) => Task.FromResult(false);
    public Task InterruptAsync(string session, CancellationToken token) { Interrupts++; return Task.CompletedTask; }
    public async Task<string> AnswerAsync(ProcessDto profile, string session, string message, string contract, string context, CancellationToken token)
    {
        Calls++; var data = JsonNode.Parse(context)!; var assignment = state.Assignment; var input = assignment.Inputs;
        Check(contract.Contains("FINDING RECHECKER", StringComparison.Ordinal) && contract.Contains("MODEL OPINIONS", StringComparison.Ordinal) &&
            data["findingId"]!.GetValue<Guid>() == input.Finding.Id && data["claimId"]!.GetValue<Guid>() == input.Claim.Id && data["recheckId"]!.GetValue<Guid>() == assignment.RecheckId &&
            profile.OpenCodeModel == input.TargetInputs.Model && profile.OpenCodeVariant == input.TargetInputs.Variant && message == OpenCodeStageRuleFindingRechecker.MessageId(assignment.RecheckId), "Wrong recheck focus/model/identity.");
        var peer = await state.Peers.Reader.ReadAsync(token);
        try
        {
            var files = new List<JsonNode>(); var after = 0;
            do { var page = Payload(await peer.Tool("files", new() { ["after"] = after }, session, token)); files.AddRange(page["files"]!.AsArray().Select(item => item!.DeepClone())); after = page["nextAfter"]?.GetValue<int>() ?? -1; } while (after >= 0);
            Check(files.Count == OpenCodeStageRuleFindingRechecker.Files(assignment).Length && files.Count > 20, "Pagination lost source/target material.");
            async Task Reject(string tool, JsonObject args, string? caller)
            { Check((await peer.Tool(tool, args, caller, token))["isError"]?.GetValue<bool>() == true, "Forbidden native tool call accepted."); state.GuardChecks++; }
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, null);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, "ses_foreign");
            await Reject("read", new() { ["fileId"] = 999, ["offset"] = 0, ["length"] = 1 }, session);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 16385 }, session);
            await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1, ["path"] = "C:/live" }, session);
            await Reject("execute", new(), session); state.Alive = false;
            try { await Reject("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 1 }, session); } finally { state.Alive = true; }
            var focus = Payload(await peer.Tool("read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 16384 }, session, token))["text"]!.GetValue<string>();
            Check(focus.Contains(input.Finding.Id.ToString(), StringComparison.OrdinalIgnoreCase) && focus.Contains("sourceMaterialPrefix", StringComparison.Ordinal), "Pinned focus not readable.");
            var fileId = files.Single(file => file["path"]!.GetValue<string>() == "target/files/fix-1.txt")["fileId"]!.GetValue<int>();
            var first = Payload(await peer.Tool("read", new() { ["fileId"] = fileId, ["offset"] = 0, ["length"] = 16384 }, session, token));
            var last = Payload(await peer.Tool("read", new() { ["fileId"] = fileId, ["offset"] = 16384, ["length"] = 16384 }, session, token));
            Check(first["text"]!.GetValue<string>().Length == 16384 && last["end"]!.GetValue<int>() == 20000, "Fragment range changed.");
            if (state.Disconnect) { peer.Abort(); await new TaskCompletionSource().Task.WaitAsync(token); }
            state.AfterReads?.Invoke(); token.ThrowIfCancellationRequested();
            var report = DomainCases.Report(assignment) with { Outcome = state.Outcome, ClaimId = state.ReturnForeign ? Guid.NewGuid() : input.Claim.Id,
                Evidence = state.Outcome == StageRuleFindingRecheckOutcome.Blocked ? [] : [new("target/files/fix-1.txt", 0, 1)] };
            saved[message] = RuleReviewJson.Write(report); return saved[message];
        }
        finally { peer.Done.TrySetResult(); }
    }
    private static JsonObject Payload(JsonObject result)
    { Check(result["isError"]?.GetValue<bool>() != true, result.ToJsonString()); return JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject(); }
}
sealed class NativePeer(WebSocket socket)
{
    private int id; public TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Abort() => socket.Abort();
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
