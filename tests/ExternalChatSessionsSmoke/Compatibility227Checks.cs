using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions.Transport;
using SessionManagement.OpenCode;

internal static class Compatibility227Checks
{
    private static readonly string[] changedRoots = ["inbox-description", "message-description", "parameters", "Session.Message.Assistant", "Prompt.AgentAttachment", "Session.Message.Compaction.Completed", "Session.Message.ToolState.Running", "prompt"];

    // Independent oracle: saved public document + authorized bounded ACTUAL metadata.
    // No production profile/constants are read by this fixture builder.
    internal static async Task ApplyObserved(JsonObject schema, CancellationToken token)
    {
        var path = Environment.GetEnvironmentVariable("OPENCODE_227_METADATA_FIXTURE") ?? throw new Exception("Use the saved owner metadata, never a live schema URL.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "8F3DEC81C62B13716F8DD773C15EEEC84A8AB51F868FEDC951D46C18976F04EB") throw new Exception("Observed2.2.7 fixture hash changed");
        var profile = JsonNode.Parse(bytes)!["profile"]!;
        if (profile["sourceVersion"]!.GetValue<string>() != "2.2.7" || profile["nodeDetails"]!["coverage"]!.GetValue<string>() != "Complete" || profile["nodeDetails"]!["nodes"]!.AsArray().Count != 6) throw new Exception("Incomplete actual metadata fixture");
        foreach (var item in profile["nodeDetails"]!["nodes"]!.AsArray())
        {
            var root = item!["path"]!.GetValue<string>() switch
            {
                "/api/session/{sessionID}/message/get/parameters" => "parameters",
                "/api/session/{sessionID}/prompt/requestBody/schema" => "prompt",
                var name when name.StartsWith("/components/schemas/", StringComparison.Ordinal) => name[20..],
                _ => throw new Exception("Unexpected fixture root")
            };
            if (!changedRoots.Contains(root) || item["omittedFields"]!.GetValue<int>() != 0 || !JsonNode.DeepEquals(Get(schema, root), item["expected"])) throw new Exception("Actual metadata does not match independent public fixture");
            Set(schema, root, item["actual"]!.DeepClone());
        }
        Set(schema, "inbox-description", profile["descriptions"]!["inbox"]!.DeepClone());
        Set(schema, "message-description", profile["descriptions"]!["messages"]!.DeepClone());
    }

    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var path = Environment.GetEnvironmentVariable("CONTINUATION_OPENAPI_FIXTURE") ?? throw new Exception("Saved public fixture is required");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04") throw new Exception("Public schema bytes changed");
        var schema = JsonNode.Parse(bytes)!.AsObject(); var original = schema.DeepClone().AsObject();
        await ApplyObserved(schema, token); var observed = schema.DeepClone().AsObject();
        var output = Path.GetFullPath("artifacts/external-chat/compatibility227-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var prefix = GoodPrefix(); int forbidden = 0, requests = 0, schemaReads = 0, assertions = 0; var pending = false; var partial = false;
        var nb = WebApplication.CreateBuilder(); nb.WebHost.UseUrls("http://127.0.0.1:0"); nb.Logging.ClearProviders();
        await using var native = nb.Build();
        native.Use(async (http, next) => { requests++; await next(http); });
        native.MapGet("/openapi.json", () => { schemaReads++; return Results.Json(schema); });
        native.MapGet("/api/session/{sid}", (string sid) => Results.Json(new JsonObject { ["data"] = JsonNode.Parse("""{"id":"ses_227","projectID":"fixture","cost":0,"tokens":{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}},"time":{"created":1,"updated":3,"idle":3},"location":{"directory":"fixture"}}""") }));
        native.MapGet("/api/session/{sid}/message/{id}", (string id) => id == "msg_original227" ? Results.Json(JsonNode.Parse("""{"data":{"id":"msg_original227","time":{"created":4},"type":"user","text":"owned receipt"}}""")) : Results.NotFound());
        native.MapGet("/api/session/{sid}/{suffix}", (HttpContext http, string suffix) =>
        {
            if (suffix == "message")
            {
                if (http.Request.QueryString.Value != "?limit=2&order=desc") { forbidden++; return Results.StatusCode(500); }
                return Results.Json(prefix, statusCode: partial ? 206 : 200);
            }
            return Results.Json(new JsonObject { ["data"] = suffix == "form" && pending ? JsonNode.Parse("""[{"id":"question","sessionID":"ses_227","title":"owned","fields":[]}]""") : new JsonArray() });
        });
        native.MapMethods("/{**path}", ["POST", "PUT", "PATCH", "DELETE"], () => { forbidden++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var transport = new Transport(new(native.Urls.Single())); var adapter = new ExternalSessionBackend(transport);
        void Check(bool success, string name)
        {
            assertions++; File.AppendAllText(Path.Combine(output, "assertions.jsonl"), JsonSerializer.Serialize(new { number = assertions, success, name }) + Environment.NewLine);
            if (!success) throw new Exception(name + "; evidence: " + output);
        }
        void Restore(JsonObject? from = null) { schema.Clear(); foreach (var p in from ?? observed) schema[p.Key] = p.Value?.DeepClone(); prefix = GoodPrefix(); partial = pending = false; transport.Version = "2.2.7"; }
        async Task Denied(string name)
        {
            var value = await adapter.WorkTurnFactsAsync("ses_227", token);
            Check(value.Terminal.State == "NotSupported" && value.Pending.QueuedInput is { State: "NotSupported", Pending: null }, name + ": reader refuses");
            try { await using var unexpected = await adapter.PrepareContinuationAsync("ses_227", token); Check(false, name + ": G1 must refuse"); }
            catch (NotSupportedException) { Check(true, name + ": G1 refuses before any submission"); }
        }
        var startReads = schemaReads;
        var first = await adapter.WorkTurnFactsAsync("ses_227", token);
        Check(first is { Terminal: { State: "Observed", LatestIdleId: "msg_idle", PrecedingAssistantId: "msg_assistant" }, Pending: { Questions.Pending: false, Permissions.Pending: false, QueuedInput.Pending: false } }, "Exact2.2.7 observed schema admits bounded read only");
        Check(schemaReads == startReads + 1, "One schema GET, not a second profile-discovery request");
        Check((await adapter.PendingFactsAsync("ses_227", token)).QueuedInput.Pending == false, "Standalone PendingFacts receives verified connection version");
        await using (var plan = await adapter.PrepareContinuationAsync("ses_227", token))
        {
            Check((await plan.IdentityAsync(token))?["id"]?.GetValue<string>() == "ses_227" && (await plan.WorkTurnAsync(token)).Terminal.State == "Observed", "Prepared227 plan keeps coherent profile through identity/final WorkTurn");
            var before = schemaReads;
            Check((await plan.ObserveAsync("msg_original227", "owned receipt", token)) is { NativeMessageId: "msg_original227", Source: "MessageGet" }, "Prepared227 original receipt is pure exact GET witness");
            Check(await plan.ObserveAsync("msg_original227", "wrong text", token) is null && await plan.ObserveAsync("msg_missing", "owned receipt", token) is null && schemaReads == before, "Wrong/missing original receipt never reconnects, learns or submits");
        }
        Check(transport.Disposals == transport.Connects, "Successful prepared connection released exactly once");
        foreach (var root in changedRoots)
        {
            Set(schema, root, Get(original, root)!.DeepClone());
            await Denied("Mixed known snapshots at " + root); Restore();
        }
        schema["components"]!["schemas"]!["Session.Message.Assistant"]!["properties"]!.AsObject().Remove("rawFinish");
        await Denied("Unobserved extra optional-field removal"); Restore();
        Set(schema, "inbox-description", JsonValue.Create("Familiar but not fixed wording")!);
        await Denied("Descriptions are still exact, not globally ignored"); Restore();
        schema["components"]!["schemas"]!["Prompt.AgentAttachment"]!["description"] = "Unrecognized annotation";
        await Denied("New annotation outside fixed observed shape"); Restore();
        foreach (var version in new[] { "2.2.6", "2.2.8", "2.2.7+unconfirmed", "3.0.0" })
        { transport.Version = version; await Denied("Observed variant under different source version " + version); Restore(); }
        foreach (var name in new[] { "Session.Message.Idle", "Session.Message.Assistant.Tool", "Session.Message.ToolState.Completed", "Credential.ID" })
        {
            schema["components"]!["schemas"]![name] = new JsonObject { ["not"] = new JsonObject() };
            var value = await adapter.WorkTurnFactsAsync("ses_227", token);
            Check(value.Terminal.State == "NotSupported", "Unchanged finite reference closure still checked: " + name);
            try { await using var unexpected = await adapter.PrepareContinuationAsync("ses_227", token); Check(false, "G1 closure must refuse"); }
            catch (NotSupportedException) { Check(true, "G1 closure check retained: " + name); } Restore();
        }
        schema["components"]!["schemas"]!["Session.Info"]!["required"] = new JsonArray("id");
        try { await adapter.ReadPendingIdentityAsync("ses_227", token); Check(false, "Identity closure must refuse"); }
        catch (JsonException) { Check(true, "Full20-definition identity remains mandatory"); }
        try { await using var unexpected = await adapter.PrepareContinuationAsync("ses_227", token); Check(false, "G1 identity must refuse"); }
        catch (NotSupportedException) { Check(true, "G1 never skips identity just because profile227 is known"); } Restore();

        foreach (var field in new[] { "credentialID", "firstToken", "unfinished", "failed", "missing-completed" })
        {
            var assistant = prefix["data"]![1]!;
            switch (field)
            {
                case "credentialID": assistant["credentialID"] = "not-in227-schema"; break;
                case "firstToken": assistant["time"]!["firstToken"] = 1.5; break;
                case "unfinished": assistant["finish"] = "tool-calls"; break;
                case "failed": prefix["data"]![0]!["outcome"] = "failed"; break;
                case "missing-completed": assistant["time"]!.AsObject().Remove("completed"); break;
            }
            Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.State == "Unknown", "Known227 schema never relaxes body boundary: " + field); Restore();
        }
        prefix["data"]![1]!["content"]!.AsArray().Add(JsonNode.Parse("""{"type":"tool","id":"owned","name":"owned","state":{"status":"running","input":{},"metadata":{}},"time":{"created":1}}"""));
        Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.Code == "TerminalCompletionUnknown", "Running tool without data still blocks terminal success");
        prefix["data"]![1]!["content"]![1]!["state"]!["data"] = new JsonObject();
        Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.Code == "PrecedingAssistantUnknown", "Running.data is explicitly outside227 body shape"); Restore();
        partial = true; Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.State == "Unknown", "Partial newest prefix is still Unknown"); Restore();
        pending = true; Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Pending.Questions.Pending == true, "Real fixture question is preserved, not hidden by compatible profile"); Restore();

        Restore(original); transport.Version = "2.2.7";
        Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.State == "Observed", "Whole original public profile also remains supported on2.2.7");
        await using (var oldPlan = await adapter.PrepareContinuationAsync("ses_227", token)) Check((await oldPlan.WorkTurnAsync(token)).Terminal.State == "Observed", "G1 old public profile retained");
        transport.Version = "2.fixture";
        Check((await adapter.WorkTurnFactsAsync("ses_227", token)).Terminal.State == "Observed", "Established public fixture/source path preserved");
        Check(forbidden == 0 && transport.Disposals == transport.Connects, "No POST or native fallback, every prepared/failed connection drained");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { assertions, requests, schemaReads, forbidden, transport.Connects, transport.Disposals, installed = false, actualNative = false }), token);
        await native.StopAsync(token); Console.WriteLine($"PASS compatibility227: {assertions} assertions; {output}");
    }
    private static JsonNode? Get(JsonObject schema, string root) => root switch
    {
        "inbox-description" => schema["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["description"],
        "message-description" => schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["description"],
        "parameters" => schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"],
        "prompt" => schema["paths"]!["/api/session/{sessionID}/prompt"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"],
        _ => schema["components"]!["schemas"]![root]
    };
    private static void Set(JsonObject schema, string root, JsonNode value)
    {
        switch (root)
        {
            case "inbox-description": schema["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["description"] = value; break;
            case "message-description": schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["description"] = value; break;
            case "parameters": schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"] = value; break;
            case "prompt": schema["paths"]!["/api/session/{sessionID}/prompt"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"] = value; break;
            default: schema["components"]!["schemas"]![root] = value; break;
        }
    }
    private static JsonObject GoodPrefix() => JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","content":[{"type":"text","text":"owned"}]}],"cursor":{"previous":null,"next":null}}""")!.AsObject();
    private sealed class Transport(Uri address) : ISessionTransport
    {
        internal string Version = "2.2.7"; internal int Connects, Disposals;
        public string RegistrationPath => throw new Exception("No registration read in fixture"); public Uri RegisteredAddress() => address;
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) { Connects++; return Task.FromResult<INativeSessionConnection>(new Connection(address, Version, () => Disposals++)); }
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token) => throw new Exception("No session creation");
        public HttpMessageHandler CreateProtocolHandler() => throw new Exception("No protocol fallback");
    }
    private sealed class Connection(Uri address, string version, Action disposed) : INativeSessionConnection
    { public HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { BaseAddress = address }; public string Version => version; public int ProcessId => Environment.ProcessId; public void Dispose() { Client.Dispose(); disposed(); } }
}
