using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions.Transport;
using SessionManagement.OpenCode;

internal static class Compatibility267Checks
{
    // Independent official public document, not a production profile or native schema.
    // The earlier pinned public document remains accepted by the existing suites.
    internal static bool KnownPublic(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)) is
        "458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04" or
        "49F93571EB6BB5E4974926A0F9B25DA4C1150D37C61C6BBD03A820409ABCC7B6";

    internal static async Task ApplyObserved(JsonObject schema, CancellationToken token)
    {
        var path = Environment.GetEnvironmentVariable("OPENCODE_267_METADATA_FIXTURE") ?? throw new Exception("Saved bounded owner metadata required");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "D26ED74A216CE4F0EEC786E88DDE11837CE854F63AFC0D7C975F7AB83A5E9A93") throw new Exception("Observed2.6.7 fixture hash changed");
        var profile = JsonNode.Parse(bytes)!["profile"]!;
        var nodes = profile["nodeDetails"]!["nodes"]!.AsArray();
        if (profile["sourceVersion"]!.GetValue<string>() != "2.6.7" || profile["coverage"]!.GetValue<string>() != "Complete" ||
            profile["comparedChecks"]!.GetValue<int>() != 135 || profile["mismatches"]!.AsArray().Count != 1 ||
            profile["nodeDetails"]!["coverage"]!.GetValue<string>() != "Complete" || nodes.Count != 1)
            throw new Exception("Incomplete267 oracle");
        var node = nodes[0]!;
        var get = schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!;
        if (node["path"]!.GetValue<string>() != "/api/session/{sessionID}/message/get/parameters" ||
            node["coverage"]!.GetValue<string>() != "Complete" || node["omittedFields"]!.GetValue<int>() != 0 ||
            node["differenceKind"]!.GetValue<string>() != "AnnotationsOnly" || !JsonNode.DeepEquals(get["parameters"], node["expected"]) ||
            !JsonNode.DeepEquals(get["description"], profile["descriptions"]!["messages"]) ||
            !JsonNode.DeepEquals(schema["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["description"], profile["descriptions"]!["inbox"]))
            throw new Exception("267 metadata does not match independent public oracle");
        get["parameters"] = node["actual"]!.DeepClone(); // Only observed data, no production constants.
    }

    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var path = Environment.GetEnvironmentVariable("CONTINUATION_OPENAPI_FIXTURE") ?? throw new Exception("Pinned public fixture required");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (!KnownPublic(bytes)) throw new Exception("Public schema bytes changed");
        var schema = JsonNode.Parse(bytes)!.AsObject(); var original = schema.DeepClone().AsObject();
        await ApplyObserved(schema, token); var observed = schema.DeepClone().AsObject();
        var output = Path.GetFullPath("artifacts/external-chat/compatibility267-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var prefix = GoodPrefix(); var items = new JsonArray(); int forbidden = 0, requests = 0, schemaReads = 0, assertions = 0;
        var partial = false; var pending = false; var changedBoundary = false; var prefixes = 0;
        var nb = WebApplication.CreateBuilder(); nb.WebHost.UseUrls("http://127.0.0.1:0"); nb.Logging.ClearProviders();
        await using var native = nb.Build();
        native.Use(async (http, next) => { requests++; await next(http); });
        native.MapGet("/openapi.json", () => { schemaReads++; return Results.Json(schema); });
        native.MapGet("/api/session/{sid}", () => Results.Json(JsonNode.Parse("""{"data":{"id":"ses_267","projectID":"fixture","cost":0,"tokens":{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}},"time":{"created":1,"updated":3,"idle":3},"location":{"directory":"fixture"}}}""")));
        native.MapGet("/api/session/{sid}/message/{id}", (string id) => id == "msg_original267" ? Results.Json(JsonNode.Parse("""{"data":{"id":"msg_original267","time":{"created":4},"type":"user","text":"owned receipt"}}""")) : Results.NotFound());
        native.MapGet("/api/session/{sid}/{suffix}", (HttpContext http, string suffix) =>
        {
            if (suffix == "message")
            {
                if (http.Request.QueryString.Value != "?limit=2&order=desc") { forbidden++; return Results.StatusCode(500); }
                var frame = prefix.DeepClone(); if (changedBoundary && ++prefixes % 2 == 0) frame["data"]![0]!["id"] = "msg_otheridle";
                return Results.Json(frame, statusCode: partial ? 206 : 200);
            }
            return Results.Json(new JsonObject { ["data"] = suffix == "inbox" ? items.DeepClone() :
                suffix == "form" && pending ? JsonNode.Parse("""[{"id":"question","sessionID":"ses_267","title":"owned","fields":[]}]""") : new JsonArray() });
        });
        native.MapMethods("/{**path}", ["POST", "PUT", "PATCH", "DELETE"], () => { forbidden++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var transport = new Transport(new(native.Urls.Single())); var adapter = new ExternalSessionBackend(transport);
        void Check(bool success, string name)
        {
            assertions++; File.AppendAllText(Path.Combine(output, "assertions.jsonl"), JsonSerializer.Serialize(new { number = assertions, success, name }) + Environment.NewLine);
            if (!success) throw new Exception(name + "; evidence: " + output);
        }
        void Restore(JsonObject? from = null)
        {
            schema.Clear(); foreach (var p in from ?? observed) schema[p.Key] = p.Value?.DeepClone();
            prefix = GoodPrefix(); items.Clear(); partial = pending = changedBoundary = false; prefixes = 0; transport.Version = "2.6.7";
        }
        async Task Denied(string name)
        {
            Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.State == "NotSupported", name + ": terminal refuses");
            try { await using var plan = await adapter.PrepareContinuationAsync("ses_267", token); Check(false, name + ": G1 must refuse"); }
            catch (NotSupportedException) { Check(true, name + ": G1 refuses"); }
            try { await using var plan = await adapter.PrepareQueuedInputAsync("ses_267", token); Check(false, name + ": queued plan must refuse"); }
            catch (NotSupportedException) { Check(true, name + ": queued plan refuses"); }
        }
        var startReads = schemaReads;
        Check((await adapter.WorkTurnFactsAsync("ses_267", token)) is { Terminal.State: "Observed", Pending.QueuedInput.Pending: false }, "Exact267 bounded read admitted");
        Check(schemaReads == startReads + 1, "Exactly one schema read");
        Check((await adapter.PendingFactsAsync("ses_267", token)).QueuedInput.Pending == false, "Standalone pending retains verified version");
        await using (var plan = await adapter.PrepareContinuationAsync("ses_267", token))
        {
            Check((await plan.IdentityAsync(token))?["id"]?.GetValue<string>() == "ses_267" && (await plan.WorkTurnAsync(token)).Terminal.State == "Observed", "G1 coherent schema/version/identity");
            var before = schemaReads;
            Check((await plan.ObserveAsync("msg_original267", "owned receipt", token))?.Source == "MessageGet", "Pure original message receipt");
            Check(await plan.ObserveAsync("msg_original267", "wrong", token) is null && schemaReads == before, "Wrong receipt never reconnects or submits");
        }
        items.Add(JsonNode.Parse("""{"id":"msg_original267","sessionID":"ses_267","time":{"created":4},"type":"user","payload":{"text":"owned queued input"},"delivery":"steer"}"""));
        await using (var plan = await adapter.PrepareQueuedInputAsync("ses_267", token))
        {
            Check((await plan.IdentityAsync(token))?["id"]?.GetValue<string>() == "ses_267", "Queued plan retains full identity");
            var list = await plan.InputsAsync(token);
            Check(list.Count == 1 && list[0].Item is { Id: "msg_original267", Delivery: "steer" }, "Original queued input read, never woken");
            Check((await plan.WorkTurnAsync(token)).Pending.QueuedInput.Pending == true, "Queued input still blocks ordinary continuation");
        }
        Restore();
        foreach (var version in new[] { "2.6.6", "2.6.8", "2.6.7+unconfirmed", "2.2.7", "3.0.0" })
        { transport.Version = version; await Denied("267 shape under other version " + version); Restore(); }
        foreach (var index in new[] { 1, 2, 3, 4 })
        {
            var p = schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]!;
            p[index] = original["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]![index]!.DeepClone();
            await Denied("Mixed annotation locations " + index); Restore();
        }
        foreach (var mutation in new[] { "description", "required", "enum", "extra-parameter", "prompt", "inbox", "227-body" })
        {
            var p = schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]!;
            switch (mutation)
            {
                case "description": p[1]!["schema"]!["description"] = "Almost the same"; break;
                case "required": p[1]!["required"] = true; break;
                case "enum": p[2]!["schema"]!["anyOf"]![0]!["enum"] = new JsonArray("asc"); break;
                case "extra-parameter": p.AsArray().Add(p[0]!.DeepClone()); break;
                case "prompt": schema["paths"]!["/api/session/{sessionID}/prompt"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!["properties"]!["resume"]!.AsObject().Remove("description"); break;
                case "inbox": schema["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["description"] = "Unknown"; break;
                case "227-body": schema["components"]!["schemas"]!["Session.Message.Assistant"]!["properties"]!.AsObject().Remove("credentialID"); break;
            }
            await Denied(mutation); Restore();
        }
        var terminalDefinitions = JsonNode.Parse(await File.ReadAllTextAsync("tests/ExternalChatSessionsSmoke/workturn-schema-golden.json", token))!["schemas"]!.AsObject();
        foreach (var name in terminalDefinitions.Select(p => p.Key))
        {
            schema["components"]!["schemas"]![name] = new JsonObject { ["not"] = new JsonObject() };
            await Denied("Finite terminal closure " + name); Restore();
        }
        schema["components"]!["schemas"]!["Session.Info"]!["required"] = new JsonArray("id");
        try { await using var plan = await adapter.PrepareContinuationAsync("ses_267", token); Check(false, "Identity must refuse"); }
        catch (NotSupportedException) { Check(true, "Full identity closure still required"); } Restore();
        foreach (var field in new[] { "unfinished", "failed", "interrupted", "missing-completed", "unknown-field", "invalid-credential", "running-tool" })
        {
            var assistant = prefix["data"]![1]!;
            switch (field)
            {
                case "unfinished": assistant["finish"] = "tool-calls"; break;
                case "failed": prefix["data"]![0]!["outcome"] = "failed"; break;
                case "interrupted": prefix["data"]![0]!["outcome"] = "interrupted"; break;
                case "missing-completed": assistant["time"]!.AsObject().Remove("completed"); break;
                case "unknown-field": assistant["unrecognized"] = true; break;
                case "invalid-credential": assistant["credentialID"] = 42; break;
                case "running-tool": assistant["content"]!.AsArray().Add(JsonNode.Parse("""{"type":"tool","id":"owned","name":"owned","state":{"status":"running","input":{},"metadata":{},"data":{}},"time":{"created":1}}""")); break;
            }
            Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.State == "Unknown", "Body remains strict: " + field); Restore();
        }
        prefix["data"]![1]!["credentialID"] = "cred_fixture"; prefix["data"]![1]!["time"]!["firstToken"] = 1.5;
        Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.State == "Observed", "267 preserves public optional credential/firstToken body"); Restore();
        partial = true; Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.State == "Unknown", "Partial newest prefix unknown"); Restore();
        changedBoundary = true; Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.Code == "LatestBoundaryChanged", "Before/after stability retained"); Restore();
        pending = true; Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Pending.Questions.Pending == true, "Real pending question never hidden"); Restore();
        Restore(original);
        Check((await adapter.WorkTurnFactsAsync("ses_267", token)).Terminal.State == "Observed", "Whole public snapshot preserved on267");
        await using (var plan = await adapter.PrepareContinuationAsync("ses_267", token)) Check((await plan.WorkTurnAsync(token)).Terminal.State == "Observed", "Public G1 on267 preserved");
        Check(forbidden == 0 && transport.Connects == transport.Disposals, "No mutation/fallback; every connection released");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { assertions, requests, schemaReads, forbidden, transport.Connects, transport.Disposals, installed = false, actualNative = false }), token);
        await native.StopAsync(token); Console.WriteLine($"PASS compatibility267: {assertions} assertions; {output}");
    }
    private static JsonObject GoodPrefix() => JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","content":[{"type":"text","text":"owned"}]}],"cursor":{"previous":null,"next":null}}""")!.AsObject();
    private sealed class Transport(Uri address) : ISessionTransport
    {
        internal string Version = "2.6.7"; internal int Connects, Disposals;
        public string RegistrationPath => throw new Exception("No registration read"); public Uri RegisteredAddress() => address;
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) { Connects++; return Task.FromResult<INativeSessionConnection>(new Connection(address, Version, () => Disposals++)); }
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token) => throw new Exception("No session creation");
        public HttpMessageHandler CreateProtocolHandler() => throw new Exception("No protocol fallback");
    }
    private sealed class Connection(Uri address, string version, Action disposed) : INativeSessionConnection
    { public HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { BaseAddress = address }; public string Version => version; public int ProcessId => Environment.ProcessId; public void Dispose() { Client.Dispose(); disposed(); } }
}
