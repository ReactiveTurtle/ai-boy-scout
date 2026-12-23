using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;
using TodoGraph.Plugins.Host;

internal static class WorkTurnFactsChecks
{
    internal static async Task Run(string packages)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
        var output = Path.GetFullPath("artifacts/external-chat/workturn-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
        var context = new ContextFixture(root); var backend = new ExternalFixture(root); backend.Seed("ses_workturn");
        var identity = backend.Sessions["ses_workturn"];
        identity["projectID"] = "proj_fixture"; identity["cost"] = 0;
        identity["tokens"] = JsonNode.Parse("""{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}}""");
        identity["time"]!["updated"] = 1; identity["permissions"] = new JsonArray();
        var golden = JsonNode.Parse(await File.ReadAllTextAsync("tests/ExternalChatSessionsSmoke/workturn-schema-golden.json", token))!.AsObject();
        var schema = Environment.GetEnvironmentVariable("WORKTURN_FACTS_OPENAPI_FIXTURE") is { Length: > 0 } schemaPath
            ? JsonNode.Parse(await File.ReadAllTextAsync(schemaPath, token))!.AsObject() : Specification(golden);
        var frozen = schema.DeepClone().AsObject();
        var prefix = GoodPrefix(); var frozenPrefix = prefix.DeepClone().AsObject();
        var lists = new Dictionary<string, JsonObject>(); foreach (var suffix in new[] { "form", "permission", "inbox" }) lists[suffix] = new() { ["data"] = new JsonArray() };
        var assertions = 0; var mutations = 0; var identityReads = 0; var messageReads = 0; var requestCount = 0;
        int messageStatus = 200, schemaStatus = 200, identityStatus = 200;
        string? rawMessage = null, failedList = null; var mediaType = "application/json"; var chunkedOverflow = false;
        string? rawSchema = null, rawIdentity = null, duplicateCase = null;
        var rawLists = new Dictionary<string, string>(); var duplicateFramesServed = 0;
        IResult RawFrame(HttpContext http, string source, string body)
        {
            var bytes = new UTF8Encoding(false).GetBytes(body);
            http.Response.StatusCode = 200; http.Response.ContentType = "application/json";
            if (duplicateCase is not null)
            {
                Interlocked.Increment(ref duplicateFramesServed);
                File.WriteAllBytes(Path.Combine(output, duplicateCase + "-" + source + "-served.json"), bytes);
                File.AppendAllText(Path.Combine(output, "duplicate-native-served.jsonl"), new JsonObject { ["case"] = duplicateCase,
                    ["source"] = source, ["status"] = http.Response.StatusCode, ["contentType"] = http.Response.ContentType,
                    ["bytes"] = bytes.Length, ["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) }.ToJsonString() + Environment.NewLine);
            }
            // Return literal UTF8 bytes. NEVER parse/deduplicate/reserialize the raw frame.
            return Results.Bytes(bytes, "application/json");
        }
        var headers = new Dictionary<string, string>(); var schemaHeaders = new Dictionary<string, string>();
        Action<int, JsonObject>? changeIdentity = null; Action<int, JsonObject>? changePrefix = null;
        var nativeBuilder = WebApplication.CreateBuilder(); nativeBuilder.WebHost.UseUrls("http://127.0.0.1:0"); nativeBuilder.Logging.ClearProviders();
        await using var native = nativeBuilder.Build();
        native.Use(async (http, next) => { Interlocked.Increment(ref requestCount); await next(http); });
        native.MapGet("/openapi.json", (HttpContext http) =>
        { foreach (var h in schemaHeaders) http.Response.Headers[h.Key] = h.Value; return rawSchema is not null ? RawFrame(http, "schema", rawSchema) : Results.Json(schema, statusCode: schemaStatus); });
        native.MapGet("/api/session/{sid}", (HttpContext http, string sid) =>
        { var value = identity.DeepClone().AsObject(); var read = Interlocked.Increment(ref identityReads); changeIdentity?.Invoke(read, value); return rawIdentity is not null ? RawFrame(http, "identity", rawIdentity) : Results.Json(new JsonObject { ["data"] = value }, statusCode: identityStatus); });
        native.MapGet("/api/session/{sid}/{suffix}", (HttpContext http, string sid, string suffix) =>
        {
            if (suffix == "message")
            {
                if (http.Request.QueryString.Value != "?limit=2&order=desc") throw new Exception("Reader changed selection/type/cursor");
                var value = prefix.DeepClone().AsObject(); var read = Interlocked.Increment(ref messageReads); changePrefix?.Invoke(read, value);
                foreach (var h in headers) http.Response.Headers[h.Key] = h.Value;
                if (chunkedOverflow) return Results.Stream(async stream =>
                {
                    var block = new byte[512 * 1024]; Array.Fill(block, (byte)'x');
                    for (var i = 0; i < 5; i++) await stream.WriteAsync(block);
                }, "application/json");
                return duplicateCase is not null && rawMessage is not null ? RawFrame(http, "message", rawMessage)
                    : Results.Content(rawMessage ?? value.ToJsonString(), mediaType, statusCode: messageStatus);
            }
            if (rawLists.TryGetValue(suffix, out var rawList)) return RawFrame(http, suffix, rawList);
            return suffix == failedList ? Results.StatusCode(503) : Results.Json(lists[suffix]);
        });
        native.MapPost("/{**path}", () => { mutations++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var adapter = new ExternalSessionBackend(new FixtureTransport(new Uri(native.Urls.Single())));
        backend.PendingIdentityRead = (id, ct) => adapter.ReadPendingIdentityAsync(id, ct);
        backend.PendingRead = ct => adapter.PendingFactsAsync("ses_workturn", ct);
        backend.WorkTurnRead = ct => adapter.WorkTurnFactsAsync("ses_workturn", ct);
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddSessionManagement(Path.Combine(output, "sessions.db"));
        builder.Services.AddSingleton<IExternalSessionBackend>(backend); builder.Services.AddSingleton<IUserChatContext>(context);
        builder.Services.AddSingleton<IPluginProjectContext>(context); builder.Services.AddSingleton<IPluginProjectSettings>(context);
        builder.Services.AddSingleton<IDevelopmentDialog>(new DialogFixture());
        using var logs = LoggerFactory.Create(_ => { });
        var catalog = PluginCatalog.Discover(builder.Services, Path.GetFullPath(packages), logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app);
        await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
        var service = app.Services.GetRequiredService<IExternalChatSessions>();
        var link = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_workturn", token);
        var path = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/workturn-facts";
        using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        void Check(bool success, string name)
        {
            assertions++; File.AppendAllText(Path.Combine(output, "assertions.jsonl"), new JsonObject { ["number"] = assertions, ["passed"] = success, ["case"] = name }.ToJsonString() + Environment.NewLine);
            if (!success) throw new Exception(name + "; evidence: " + output);
        }
        async Task<ExternalChatWorkTurnFacts> Read()
        {
            identityReads = 0; messageReads = 0; requestCount = 0;
            return (await client.GetFromJsonAsync<ExternalChatWorkTurnFacts>(path, token))!;
        }
        async Task Unknown(string name, bool unsupported = false)
        {
            var value = await Read();
            await File.WriteAllTextAsync(Path.Combine(output, "last-incomplete-dto.json"), JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
            Check(!value.Complete && !value.Pending.Complete && value.Pending.Pending is null && (unsupported ? value.Terminal.State == "NotSupported" || value.Pending.Code == "NativeIdentityCoverageUnknown" : value.Terminal.State != "Observed"), name);
        }
        void RestoreSchema() { schema.Clear(); foreach (var property in frozen) schema[property.Key] = property.Value?.DeepClone(); }
        void RestorePrefix() { prefix = frozenPrefix.DeepClone().AsObject(); }
        Check(golden["schemas"]!.AsObject().Count == 49 && golden["schemas"]!.AsObject().All(entry => JsonNode.DeepEquals(schema["components"]!["schemas"]![entry.Key], entry.Value)), "Independent49 public definitions match fixture");
        if (Environment.GetEnvironmentVariable("WORKTURN_FACTS_OPENAPI_FIXTURE") is { Length: > 0 } saved)
            Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(saved, token))) == golden["fullDocumentSha256"]!.GetValue<string>(), "Saved official bytes match pinned hash");
        var good = await Read();
        Check(good is { Contract: "external-chat-workturn-facts-v1", Complete: true, Pending: { Pending: false, NativeState: "Idle" }, Terminal: { State: "Observed", LatestIdleId: "msg_idle", Outcome: "succeeded", PrecedingAssistantId: "msg_assistant", Finish: "stop" } }, "Actual owned HTTP → owner → bound isolated GET/generated JSON");
        await File.WriteAllTextAsync(Path.Combine(output, "request-bounds.json"), new JsonObject { ["requests"] = requestCount, ["identityReads"] = identityReads, ["messageReads"] = messageReads }.ToJsonString(), token);
        Check(requestCount == 10 && identityReads == 2 && messageReads == 2, "Exactly10 bounded GETs, no repeated history pages or extra identity");
        // Diagnostic-only changes must leave the recognized profile, refusal state,
        // request count and detached JSON shape unchanged. All endpoints here are owned fixtures.
        var diagnosticCases = new (string Name, Action<JsonObject> Change, bool Inbox, string Code)[]
        {
            ("inbox-description", d => d["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["description"] = "PRIVATE_DIAGNOSTIC_MARKER", true, "InboxContract.Description"),
            ("inbox-selection", d => d["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "PRIVATE_DIAGNOSTIC_MARKER" }), true, "InboxContract.Parameters"),
            ("inbox-envelope", d => d["paths"]!["/api/session/{sessionID}/inbox"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["additionalProperties"] = true, true, "InboxContract.ResponseEnvelope"),
            ("inbox-variants", d => d["components"]!["schemas"]!["Session.Inbox.Info"]!["anyOf"]!.AsArray().RemoveAt(0), true, "InboxSchema.Variants"),
            ("inbox-delivery", d => d["components"]!["schemas"]!["Session.Inbox.Delivery"]!["enum"]!.AsArray().Add("PRIVATE_DIAGNOSTIC_MARKER"), true, "InboxSchema.Delivery"),
            ("inbox-time", d => d["components"]!["schemas"]!["Session.Inbox.User"]!["properties"]!["time"]!["properties"]!["created"]!["type"] = "PRIVATE_DIAGNOSTIC_MARKER", true, "InboxSchema.User.time"),
            ("inbox-new-property", d => d["components"]!["schemas"]!["Session.Inbox.User"]!["properties"]!["PRIVATE_DIAGNOSTIC_MARKER"] = new JsonObject(), true, "InboxSchema.User.Shape"),
            ("terminal-description", d => d["paths"]!["/api/session/{sessionID}/message"]!["get"]!["description"] = "PRIVATE_DIAGNOSTIC_MARKER", false, "TerminalContract.Description"),
            ("terminal-selection", d => d["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "PRIVATE_DIAGNOSTIC_MARKER" }), false, "TerminalContract.Parameters"),
            ("terminal-response", d => d["paths"]!["/api/session/{sessionID}/message"]!["get"]!["responses"]!["200"]!["description"] = "PRIVATE_DIAGNOSTIC_MARKER", false, "TerminalContract.Response"),
            ("terminal-outcome", d => d["components"]!["schemas"]!["Session.Message.Idle"]!["properties"]!["outcome"]!["enum"]!.AsArray().Add("PRIVATE_DIAGNOSTIC_MARKER"), false, "TerminalSchema.Session.Message.Idle.outcome"),
            ("terminal-new-property", d => d["components"]!["schemas"]!["Session.Message.Idle"]!["properties"]!["PRIVATE_DIAGNOSTIC_MARKER"] = new JsonObject(), false, "TerminalSchema.Session.Message.Idle.Properties")
        };
        foreach (var item in diagnosticCases)
        {
            item.Change(schema);
            var value = await Read();
            var code = item.Inbox ? value.Pending.QueuedInput.Code : value.Terminal.Code;
            Check(!value.Complete && !value.Pending.Complete && value.Pending.Pending is null && code == item.Code &&
                (item.Inbox ? value.Pending.QueuedInput is { State: "NotSupported", Pending: null, ObservedAt: null } && value.Terminal.State == "Observed"
                    : value.Terminal is { State: "NotSupported", LatestIdleId: null, PrecedingAssistantId: null, ObservedAt: null }),
                "Exact diagnostic with original incomplete refusal: " + item.Name);
            var json = JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(!json.Contains("PRIVATE_DIAGNOSTIC_MARKER", StringComparison.Ordinal) && code.Length <= 128 &&
                requestCount == (item.Inbox ? 9 : 8) && messageReads == (item.Inbox ? 2 : 0),
                "Diagnostic has no provider keys/values or added requests: " + item.Name);
            RestoreSchema();
        }
        Check((await Read()).Complete && requestCount == 10, "Known profile recovers without diagnostic authority or extra requests");
        if (Environment.GetEnvironmentVariable("WORKTURN_DUPLICATE_JSON_ONLY") == "1")
        {
            var valid = frozenPrefix.ToJsonString(); var rows = frozenPrefix["data"]!.ToJsonString();
            string ReplaceOnce(string source, string oldText, string replacement)
            {
                if (source.IndexOf(oldText, StringComparison.Ordinal) < 0 || source.IndexOf(oldText, StringComparison.Ordinal) != source.LastIndexOf(oldText, StringComparison.Ordinal))
                    throw new Exception("Duplicate fixture needs exactly one literal target: " + oldText);
                return source.Replace(oldText, replacement, StringComparison.Ordinal);
            }
            var withTool = frozenPrefix.DeepClone(); withTool["data"]![1]!["content"] = new JsonArray(Tool("completed"));
            withTool["data"]![1]!["content"]![0]!["state"]!["metadata"] = new JsonObject();
            var knownInfo = frozen["components"]!["schemas"]!["Session.Info"]!.ToJsonString();
            var schemaBody = ReplaceOnce(frozen.ToJsonString(), "\"Session.Info\":" + knownInfo,
                "\"Session.Info\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"}}},\"Session.Info\":" + knownInfo);
            const string marker = "fixture_marker_not_for_projection_correction1";
            var rootWithoutMetadata = identity.DeepClone().AsObject(); rootWithoutMetadata.Remove("metadata");
            var cases = new (string Name, string Target, string Body)[]
            {
                ("envelope-empty-then-good", "message", "{\"data\":[],\"data\":" + rows + ",\"cursor\":{\"previous\":null,\"next\":null}}"),
                ("envelope-good-then-empty", "message", "{\"data\":" + rows + ",\"data\":[],\"cursor\":{\"previous\":null,\"next\":null}}"),
                ("idle-outcome-failed-then-succeeded", "message", ReplaceOnce(valid, "\"outcome\":\"succeeded\"", "\"outcome\":\"failed\",\"outcome\":\"succeeded\"")),
                ("idle-type-user-then-idle", "message", ReplaceOnce(valid, "\"type\":\"idle\"", "\"type\":\"user\",\"type\":\"idle\"")),
                ("idle-created-before-completion-then-good", "message", ReplaceOnce(valid, "\"time\":{\"created\":3}", "\"time\":{\"created\":0,\"created\":3}")),
                ("assistant-finish-tool-calls-then-stop", "message", ReplaceOnce(valid, "\"finish\":\"stop\"", "\"finish\":\"tool-calls\",\"finish\":\"stop\"")),
                ("tool-status-running-then-completed", "message", ReplaceOnce(withTool.ToJsonString(), "\"status\":\"completed\"", "\"status\":\"running\",\"status\":\"completed\"")),
                ("form-pending-then-empty", "form", """{"data":[{"id":"form_pending","sessionID":"ses_workturn","title":"owned fixture","fields":[]}],"data":[]}"""),
                ("inbox-pending-then-empty", "inbox", """{"data":[{"id":"msg_pending","sessionID":"ses_workturn","time":{"created":1},"type":"user","delivery":"queue","payload":{}}],"data":[]}"""),
                ("schema-projected-info-then-known-full", "schema", schemaBody),
                ("marker-envelope", "message", valid[..^1] + ",\"" + marker + "\":0,\"" + marker + "\":1}"),
                ("marker-nested-metadata", "message", ReplaceOnce(valid, "\"outcome\":\"succeeded\"", "\"outcome\":\"succeeded\",\"metadata\":{\"nested\":[{\"" + marker + "\":0,\"" + marker + "\":1}]}")),
                ("marker-root-identity", "identity", "{\"data\":" + rootWithoutMetadata.ToJsonString()[..^1] + ",\"metadata\":{\"" + marker + "\":0,\"" + marker + "\":1}}}"),
                ("marker-pending-array", "form", "{\"data\":[{\"id\":\"form_pending\",\"sessionID\":\"ses_workturn\",\"title\":\"fixture\",\"fields\":[],\"metadata\":{\"" + marker + "\":0,\"" + marker + "\":1}}]}")
            };
            static int DuplicateNames(JsonElement value)
            {
                var count = 0;
                if (value.ValueKind == JsonValueKind.Object)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var property in value.EnumerateObject()) { if (!names.Add(property.Name)) count++; count += DuplicateNames(property.Value); }
                }
                else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) count += DuplicateNames(item);
                return count;
            }
            var plan = new JsonArray();
            foreach (var item in cases)
            {
                // Read-only syntax/enumeration proof: JsonDocument preserves duplicate occurrences.
                // Its parsed value is NEVER sent to the server or used as a producer oracle.
                using var document = JsonDocument.Parse(item.Body);
                var duplicateCount = DuplicateNames(document.RootElement);
                if (duplicateCount != 1) throw new Exception("Expected exactly one duplicated property in raw fixture " + item.Name);
                var bytes = new UTF8Encoding(false).GetBytes(item.Body);
                await File.WriteAllBytesAsync(Path.Combine(output, item.Name + "-input.json"), bytes, token);
                plan.Add(new JsonObject { ["name"] = item.Name, ["target"] = item.Target, ["duplicateProperties"] = duplicateCount,
                    ["rawSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), ["status"] = "NotRun" });
            }
            await File.WriteAllTextAsync(Path.Combine(output, "duplicate-case-plan.json"), plan.ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(output, "duplicate-valid-schema-control.json"), frozen.ToJsonString(), token);
            var observations = new JsonArray();
            foreach (var item in cases)
            {
                duplicateCase = item.Name; duplicateFramesServed = 0; identityReads = 0; messageReads = 0; requestCount = 0;
                if (item.Target == "message") rawMessage = item.Body;
                else if (item.Target == "schema") rawSchema = item.Body;
                else if (item.Target == "identity") rawIdentity = item.Body;
                else rawLists[item.Target] = item.Body;
                using var response = await client.GetAsync(path, token);
                var bytes = await response.Content.ReadAsByteArrayAsync(token);
                await File.WriteAllBytesAsync(Path.Combine(output, item.Name + "-core-body.txt"), bytes, token);
                JsonObject? dto = null;
                try { dto = JsonNode.Parse(bytes) as JsonObject; } catch (JsonException) { }
                var authoritative = response.IsSuccessStatusCode && dto?["complete"]?.GetValue<bool>() == true;
                var typedUnknown = response.IsSuccessStatusCode && dto?["complete"]?.GetValue<bool>() == false && dto?["pending"]?["pending"] is null;
                var httpFailure = (int)response.StatusCode is >= 400 and <= 599;
                var classification = authoritative ? "FAIL_AuthoritativeAmbiguousFrame" : typedUnknown ? "PASS_TypedUnconfirmed" : httpFailure ? "FAIL_CLOSED_HTTP_ContractRobustnessUnverified" : "FAIL_UnclassifiedResponse";
                observations.Add(new JsonObject { ["name"] = item.Name, ["httpStatus"] = (int)response.StatusCode,
                    ["responseContentType"] = response.Content.Headers.ContentType?.ToString(), ["servedRawFrames"] = duplicateFramesServed,
                    ["authoritativeComplete"] = authoritative, ["typedUnconfirmed"] = typedUnknown, ["classification"] = classification,
                    ["complete"] = dto?["complete"]?.DeepClone(), ["pending"] = dto?["pending"]?["pending"]?.DeepClone(),
                    ["terminalState"] = dto?["terminal"]?["state"]?.DeepClone(), ["terminalCode"] = dto?["terminal"]?["code"]?.DeepClone() });
                await File.WriteAllTextAsync(Path.Combine(output, "duplicate-observations.json"), observations.ToJsonString(), token);
                Check(duplicateFramesServed > 0 && response.StatusCode == HttpStatusCode.OK && typedUnknown && !authoritative,
                    "Duplicate JSON typed incomplete " + item.Name + ": " + classification + "; HTTP=" + (int)response.StatusCode);
                var facts = JsonSerializer.Deserialize<ExternalChatWorkTurnFacts>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var sources = new[] { facts.Pending.Questions, facts.Pending.Permissions, facts.Pending.QueuedInput };
                Check(!facts.Pending.Complete && !Encoding.UTF8.GetString(bytes).Contains(marker, StringComparison.Ordinal) && dto?["error"] is null,
                    "Static typed response without provider marker/error " + item.Name);
                if (item.Target is "schema" or "identity")
                    Check(facts.Pending is { SessionId: null, ConfirmedDirectory: null, Code: "NativeIdentityCoverageUnknown" } &&
                        facts.Terminal is { State: "Unknown", Code: "NativeIdentityCoverageUnknown", LatestIdleId: null, PrecedingAssistantId: null } &&
                        sources.All(source => source is { State: "Unavailable", Code: "NativeIdentityCoverageUnknown", Pending: null }) && messageReads == 0,
                        "Unconfirmed root/schema never detaches identity or reads foreign boundary " + item.Name);
                else if (item.Target == "message")
                    Check(facts.Pending.Code == "WorkTurnIncomplete" && facts.Terminal is { State: "Unknown", Code: "TerminalCoverageUnknown", LatestIdleId: null, PrecedingAssistantId: null } &&
                        sources.All(source => source is { State: "Observed", Code: "Observed", Pending: false } && source.ObservedAt.HasValue),
                        "Bad boundary retains healthy pending siblings " + item.Name);
                else
                    Check(facts.Pending.Code == "WorkTurnIncomplete" && facts.Terminal is { State: "Observed", Code: "Observed" } &&
                        sources[item.Target == "form" ? 0 : 2] is { State: "Unknown", Code: "ListCoverageUnknown", Pending: null } &&
                        sources.Where((_, index) => index != (item.Target == "form" ? 0 : 2)).All(source => source is { State: "Observed", Code: "Observed", Pending: false } && source.ObservedAt.HasValue),
                        "Only invalid pending source unconfirmed; healthy siblings retained " + item.Name);
                duplicateCase = null; rawMessage = null; rawSchema = null; rawIdentity = null; rawLists.Clear();
                var recovered = await Read();
                Check(recovered is { Complete: true, Pending.Pending: false, Terminal.State: "Observed" }, "Valid200 control recovers after duplicate " + item.Name);
            }
            var requestsBeforeClientErrors = requestCount;
            using (var badAddress = await client.GetAsync(path.Replace(link.LinkId.ToString(), "not-a-guid"), token))
                Check(badAddress.StatusCode == HttpStatusCode.NotFound, "Malformed client link address remains route HTTP404, not native Unknown");
            using (var badDirectory = await client.GetAsync($"/api/plugins/development-chat/projects/{context.ProjectId}/external/preview?directory=relative&sessionId=ses_workturn", token))
                Check(badDirectory.StatusCode == HttpStatusCode.BadRequest, "Invalid client directory remains HTTP400, not native Unknown");
            try { await service.WorkTurnFactsAsync("other-consumer", context.ProjectId, link.LinkId, token); Check(false, "Wrong consumer must reject"); }
            catch (KeyNotFoundException) { Check(true, "Wrong consumer remains missing-link error, not native Unknown"); }
            Check(requestCount == requestsBeforeClientErrors, "Client address/consumer failures never read native frames");
            Check(mutations == 0 && backend.Sends == 0, "Duplicate matrix remains read-only");
            await app.StopAsync(token); await native.StopAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, "duplicate-result.json"), new JsonObject { ["passedSafety"] = true, ["passedTypedContract"] = true,
                ["casesExecuted"] = cases.Length, ["casesUnreached"] = 0, ["assertions"] = assertions, ["nativeMutations"] = mutations,
                ["typedUnconfirmedCases"] = observations.Count(value => value?["typedUnconfirmed"]?.GetValue<bool>() == true),
                ["httpFailClosedCases"] = observations.Count(value => value?["classification"]?.GetValue<string>() == "FAIL_CLOSED_HTTP_ContractRobustnessUnverified"),
                ["installedNativeVerified"] = false }.ToJsonString(), token);
            Console.WriteLine($"PASS duplicate-property typed contract: {cases.Length} raw cases, {assertions} assertions; {output}");
            return;
        }
        prefix["cursor"]!["next"] = "opaque-older"; prefix["cursor"]!["previous"] = "opaque-other-history";
        Check((await Read()).Complete, "Known newest first page permits opaque history cursors; no cursor request"); RestorePrefix();
        headers["X-Ordinary"] = "normal"; headers["Link"] = "</schema>; rel=describedby";
        Check((await Read()).Complete, "Ordinary headers/non-pagination Link accepted"); headers.Clear();
        var wire = await client.GetStringAsync(path, token);
        Check(!wire.Contains("SECRET") && !wire.Contains("toolArguments") && !wire.Contains("reasoning") && !wire.Contains("metadata") && !wire.Contains("canResume") && !wire.Contains("jobDone"), "No native content or invented admission in DTO");
        var old = new LegacyProvider();
        var defaultResult = await ((IExternalSessionBackend)old).WorkTurnFactsAsync("ses_workturn", token);
        Check(defaultResult.Terminal.State == "NotSupported" && old.Calls == 0, "Legacy provider DIM explicit unsupported and zero legacy calls");
        backend.WorkTurnRead = ct => ((IExternalSessionBackend)old).WorkTurnFactsAsync("ses_workturn", ct);
        await Unknown("Actual service legacy provider stays incomplete", true);
        backend.PendingIdentityRead = (id, ct) => ((IExternalSessionBackend)old).ReadPendingIdentityAsync(id, ct);
        var unavailable = await Read(); Check(unavailable.Pending.SessionId is null && unavailable.Terminal.LatestIdleId is null && old.Calls == 0, "Missing identity has no detached foreign boundary and no fallback");
        backend.PendingIdentityRead = (id, ct) => adapter.ReadPendingIdentityAsync(id, ct); backend.WorkTurnRead = ct => adapter.WorkTurnFactsAsync("ses_workturn", ct);
        var oldHost = new LegacyHost();
        try { await ((IExternalChatSessions)oldHost).WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token); throw new Exception("Expected old host DIM refusal"); }
        catch (NotSupportedException) { Check(oldHost.Calls == 0, "Legacy host DIM unsupported without preview/messages/send"); }
        foreach (var name in golden["schemas"]!.AsObject().Select(pair => pair.Key).ToArray())
        {
            schema["components"]!["schemas"]!.AsObject().Remove(name); await Unknown("Missing reference definition " + name, true); RestoreSchema();
            schema["components"]!["schemas"]![name] = new JsonObject { ["not"] = new JsonObject() }; await Unknown("Projected/redefined reference " + name, true); RestoreSchema();
        }
        var get = schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!;
        get["parameters"]!.AsArray().Add(JsonNode.Parse("""{"name":"newer","in":"query","schema":{"type":"string"}}"""));
        await Unknown("Unknown latest selection refused", true); RestoreSchema();
        schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["parameters"]![2]!["description"] = "Unconfirmed order";
        await Unknown("Changed order semantics refused", true); RestoreSchema();
        schema["components"]!["schemas"]!["SessionMessagesResponse"]!["properties"]!.AsObject().Remove("cursor");
        await Unknown("Projected response refused", true); RestoreSchema();
        schema["paths"]!["/api/session/{sessionID}/message"]!["get"]!["responses"]!["200"]!["headers"] = JsonNode.Parse("""{"Content-Range":{"schema":{"type":"string"}}}""");
        await Unknown("Declared partial coverage header refused", true); RestoreSchema();
        foreach (var type in new[] { "agent-switched", "model-switched", "location-switched", "user", "synthetic", "system", "skill", "shell", "assistant", "compaction" })
        { prefix["data"]![0]!["type"] = type; await Unknown("Never skip newer message kind " + type); RestorePrefix(); }
        Check((await Read()).Complete, "Eleventh latest kind idle recognizes immediate assistant pair");
        var bodyCases = new List<(string, Action<JsonObject>)>
        {
            ("empty", p => p["data"] = new JsonArray()), ("single", p => p["data"]!.AsArray().RemoveAt(1)),
            ("third-row", p => p["data"]!.AsArray().Add(p["data"]![0]!.DeepClone())),
            ("no-cursor", p => p.Remove("cursor")), ("bad-cursor", p => p["cursor"]!["next"] = true), ("newer-bound", p => p["cursor"]!["newer"] = "unknown"),
            ("null-id", p => p["data"]![0]!["id"] = null), ("bad-created", p => p["data"]![0]!["time"]!["created"] = "unknown"),
            ("missing-type", p => p["data"]![0]!.AsObject().Remove("type")), ("unknown-outcome", p => p["data"]![0]!["outcome"] = "future"),
            ("duplicate-id", p => p["data"]![1]!["id"] = "msg_idle"), ("missing-completed", p => p["data"]![1]!["time"]!.AsObject().Remove("completed")),
            ("null-completed", p => p["data"]![1]!["time"]!["completed"] = null), ("negative-completed", p => p["data"]![1]!["time"]!["completed"] = -1),
            ("completed-before-created", p => p["data"]![1]!["time"]!["completed"] = 0), ("idle-before-completed", p => p["data"]![0]!["time"]!["created"] = 1),
            ("missing-agent", p => p["data"]![1]!.AsObject().Remove("agent")), ("model-scalar", p => p["data"]![1]!["model"] = true),
            ("unknown-finish", p => p["data"]![1]!["finish"] = "future"), ("finish-tool-calls", p => p["data"]![1]!["finish"] = "tool-calls"),
            ("assistant-error", p => p["data"]![1]!["error"] = JsonNode.Parse("""{"type":"error","message":"SECRET"}""")),
            ("idle-error", p => p["data"]![0]!["error"] = JsonNode.Parse("""{"type":"error","message":"SECRET"}""")),
            ("retry", p => p["data"]![1]!["retry"] = JsonNode.Parse("""{"attempt":1,"at":3,"error":{"type":"error","message":"SECRET"}}""")),
            ("malformed-content", p => p["data"]![1]!["content"] = JsonNode.Parse("""[{"type":"text","text":true}]""")),
            ("untyped-metadata", p => p["data"]![1]!["metadata"] = false)
        };
        foreach (var (name, change) in bodyCases) { change(prefix); await Unknown("Body safety " + name); RestorePrefix(); }
        foreach (var outcome in new[] { "failed", "interrupted" })
        {
            prefix["data"]![0]!["outcome"] = outcome; var value = await Read();
            Check(!value.Complete && value.Pending.Pending is null && value.Terminal.Outcome == outcome && value.Terminal.Code == "TerminalNotSuccessful", "Typed unsuccessful outcome is not success/retry " + outcome); RestorePrefix();
        }
        foreach (var state in new[] { "streaming", "running", "completed", "error" })
        {
            prefix["data"]![1]!["content"] = new JsonArray(Tool(state));
            if (state == "completed") Check((await Read()).Complete, "Completed typed tool content remains supported"); else await Unknown("Unfinished/error tool " + state);
            RestorePrefix();
        }
        foreach (var (status, body) in new[] { (206, "{}"), (404, "{}"), (501, "{}"), (503, "{}"), (200, "{\"data\":["), (200, new string('x', 2 * 1024 * 1024 + 1)) })
        { messageStatus = status; rawMessage = body; await Unknown("HTTP body/status " + status + "/" + body.Length); }
        messageStatus = 200; rawMessage = null;
        chunkedOverflow = true; await Unknown("Streaming body over2MiB without Content-Length refused"); chunkedOverflow = false;
        mediaType = "text/plain"; await Unknown("Unconfirmed content type"); mediaType = "application/json";
        foreach (var (name, value) in new[] { ("Content-Range", "items 0-1/*"), ("X-Next-Cursor", "newer"), ("Link", "</newer>; rel=next"), ("X-Has-More", "true") })
        { headers[name] = value; await Unknown("Unconfirmed frame coverage " + name); headers.Clear(); }
        schemaStatus = 206; await Unknown("Partial installed schema"); schemaStatus = 200;
        schemaHeaders["Content-Range"] = "items 0-1/*"; await Unknown("Schema coverage header"); schemaHeaders.Clear();
        identityStatus = 206; var missing = await Read(); Check(!missing.Complete && missing.Pending.SessionId is null && missing.Terminal.LatestIdleId is null, "Partial identity never detaches boundary"); identityStatus = 200;
        changeIdentity = (_, p) => p["projectID"] = "";
        var emptyProject = await Read(); Check(!emptyProject.Complete && emptyProject.Pending.SessionId is null && emptyProject.Terminal.LatestIdleId is null, "Unconfirmed native project identity never detaches boundary"); changeIdentity = null;
        foreach (var field in new[] { "id", "outcome", "time", "content" })
        {
            changePrefix = (read, p) => { if (read == 2) { if (field == "content") p["data"]![1]![field] = JsonNode.Parse("""[{"type":"text","text":"SECRET changed"}]"""); else if (field == "time") p["data"]![0]![field]!["created"] = 4; else p["data"]![0]![field] = field == "id" ? "msg_changed" : "failed"; } };
            await Unknown("Before/after full bounded prefix witness " + field); changePrefix = null;
        }
        foreach (var field in new[] { "busy", "idle", "updated" })
        { changeIdentity = (read, p) => { if (read == 2) p["time"]![field] = 4; }; await Unknown("Root marker changed " + field); changeIdentity = null; }
        identity["time"]!["busy"] = 5;
        Check(await Read() is { Complete: true, Pending.NativeState: "Running" }, "Factual Running is visible, never defaulted to Idle or called admission"); identity["time"]!.AsObject().Remove("busy");
        identity["time"]!.AsObject().Remove("idle"); var noIdle = await Read(); Check(!noIdle.Complete && noIdle.Pending is { NativeState: "Unknown", Pending: null }, "Missing idle markers do not invent Idle"); identity["time"]!["idle"] = 1;
        foreach (var suffix in lists.Keys)
        {
            lists[suffix]["data"] = suffix == "form" ? JsonNode.Parse("""[{"id":"form_one","sessionID":"ses_workturn","title":"SECRET","fields":[]}]""") :
                suffix == "permission" ? JsonNode.Parse("""[{"id":"per_one","sessionID":"ses_workturn","action":"SECRET","resources":[]}]""") : JsonNode.Parse("""[{"id":"msg_input","sessionID":"ses_workturn","time":{"created":1},"type":"synthetic","delivery":"steer","payload":{}}]""");
            Check(await Read() is { Complete: true, Pending.Pending: true }, "Observed pending not confused with admission " + suffix); lists[suffix]["data"] = new JsonArray();
            failedList = suffix; var value = await Read(); Check(!value.Complete && value.Pending.Pending is null && value.Terminal.State == "Observed", "Source unavailable preserves terminal " + suffix); failedList = null;
            lists[suffix]["data"] = null; var invalid = await Read(); Check(!invalid.Complete && invalid.Pending.Pending is null, "Source unknown not clear " + suffix); lists[suffix]["data"] = new JsonArray();
        }
        foreach (var kind in new[] { "user", "synthetic", "compaction", "move" }) foreach (var mode in new[] { "queue", "steer" })
        { lists["inbox"]["data"] = JsonNode.Parse($$$"""[{"id":"msg_input","sessionID":"ses_workturn","time":{"created":1},"type":"{{{kind}}}","delivery":"{{{mode}}}","payload":{}}]"""); Check(await Read() is { Complete: true, Pending.QueuedInput.Pending: true }, "All inbox kind/delivery " + kind + mode); }
        lists["inbox"]["data"] = new JsonArray();
        context.Enabled = false; Check((await client.GetAsync(path, token)).StatusCode == HttpStatusCode.Forbidden, "Disabled consumer cannot read"); context.Enabled = true;
        await Denied(() => service.WorkTurnFactsAsync("other", context.ProjectId, link.LinkId, token));
        await Denied(() => service.WorkTurnFactsAsync("development-chat", Guid.NewGuid(), link.LinkId, token));
        await Denied(() => service.WorkTurnFactsAsync("development-chat", context.ProjectId, Guid.NewGuid(), token));
        identity["parentID"] = "ses_parent"; await Denied(() => service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token)); identity.Remove("parentID");
        identity["metadata"] = JsonNode.Parse("""{"ainbox":{"createdBy":"todograph"}}"""); await Denied(() => service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token)); identity["metadata"] = new JsonObject();
        foreach (var field in new[] { "id", "projectID", "parentID", "directory", "disabled" })
        {
            identityReads = 0;
            changeIdentity = (read, p) => { if (read != 2) return; if (field == "directory") p["location"]!["directory"] = Path.GetDirectoryName(root); else if (field == "disabled") context.Enabled = false; else p[field] = field == "projectID" ? "proj_changed" : "ses_changed"; };
            await Denied(() => service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token)); changeIdentity = null; context.Enabled = true;
        }
        // Hold the real command gate: reads must remain independent without calling Send/Check.
        var gateType = service.GetType().Assembly.GetType("SessionManagement.SessionCommandGate")!;
        var gate = (SemaphoreSlim)gateType.GetProperty("Gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app.Services.GetRequiredService(gateType))!;
        await gate.WaitAsync(token); try { Check((await Read()).Complete, "Read never acquires SessionCommandGate"); } finally { gate.Release(); }
        var entered = 0; var active = 0; var maximum = 0; var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ExternalSessionPendingSources> Held(CancellationToken ct)
        { Interlocked.Increment(ref entered); var count = Interlocked.Increment(ref active); InterlockedExtensions.Max(ref maximum, count); try { await release.Task.WaitAsync(ct); return Empty(); } finally { Interlocked.Decrement(ref active); } }
        backend.PendingRead = Held; backend.WorkTurnRead = async ct => new(await Held(ct), good.Terminal);
        using var cancelQueued = new CancellationTokenSource();
        var workReads = new List<Task>();
        for (var i = 0; i < 18; i++) workReads.Add(i % 2 == 0 ? service.PendingFactsAsync("development-chat", context.ProjectId, link.LinkId, token) : service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, i == 17 ? cancelQueued.Token : token));
        await Until(() => Volatile.Read(ref entered) == 2, token);
        var full = await service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token);
        Check(full.Pending.Code == "ReadQueueFull" && entered == 2, "Mixed APIs share global2active/16queued and overflow is explicit");
        cancelQueued.Cancel(); await workReads[17]; Check(entered == 2, "Queued cancellation starts no I/O");
        release.SetResult(); await Task.WhenAll(workReads); Check(maximum == 2 && active == 0, "Mixed API maximum2 held until actual completion");
        backend.PendingRead = ct => adapter.PendingFactsAsync("ses_workturn", ct); backend.WorkTurnRead = ct => adapter.WorkTurnFactsAsync("ses_workturn", ct);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        var manifestPath = Path.Combine(Path.GetFullPath(packages), "development-chat", "plugin.json"); var initial = await File.ReadAllTextAsync(manifestPath, token);
        var initialVersion = JsonNode.Parse(initial)!["version"]!.GetValue<string>(); var initialNumber = Version.Parse(initialVersion);
        var heldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var heldRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var heldExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.WorkTurnRead = async ct => { heldEntered.SetResult(); try { await heldRelease.Task; return new(Empty(), good.Terminal); } finally { heldExited.SetResult(); } };
        using (var aborted = new CancellationTokenSource())
        {
            var heldHttp = client.GetAsync(path, aborted.Token); await heldEntered.Task.WaitAsync(token); aborted.Cancel();
            try { using var ignored = await heldHttp; throw new Exception("Expected HTTP cancellation"); } catch (OperationCanceledException) { Check(true, "Owned HTTP cancellation"); }
            var published = false;
            try { await runtime.ReloadAsync("development-chat", initialVersion, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(200), token); throw new Exception("Expected drain timeout"); }
            catch (OperationCanceledException) { Check(!published && !heldExited.Task.IsCompleted, "Actual cancelled HTTP retains private generation until I/O cleanup"); }
            finally { heldRelease.TrySetResult(); }
            await heldExited.Task.WaitAsync(token);
        }
        backend.WorkTurnRead = ct => adapter.WorkTurnFactsAsync("ses_workturn", ct);
        var previousVersion = initialVersion;
        for (var cycle = 1; cycle <= 6; cycle++)
        {
            var nextVersion = $"{initialNumber.Major}.{initialNumber.Minor}.{initialNumber.Build + cycle}";
            var status = await runtime.ReloadAsync("development-chat", previousVersion, async ct => { var next = JsonNode.Parse(initial)!; next["version"] = nextVersion; await File.WriteAllTextAsync(manifestPath, next.ToJsonString(), ct); }, TimeSpan.FromSeconds(15), token);
            Check(status.State == "Running" && status.RetiredGenerations == cycle, "Actual development-chat-feature collection " + cycle);
            Check((await Read()).Complete, "New DTO/generated JSON and bound bridge after collection " + cycle); previousVersion = nextVersion;
        }
        await File.WriteAllTextAsync(Path.Combine(output, "lifecycle-result.json"), new JsonObject { ["passed"] = true, ["retiredGenerations"] = 6, ["actualCatalog"] = true, ["cancelledCallHeldLease"] = true, ["installed"] = false, ["nativeJobsVerified"] = false }.ToJsonString(), token);
        backend.WorkTurnRead = async ct => { await Task.Delay(Timeout.Infinite, ct); throw new Exception("Unreachable"); };
        var watch = System.Diagnostics.Stopwatch.StartNew(); var expired = await service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token);
        Check(expired.Pending.Code == "ReadDeadlineOrStopping" && expired.Pending.Pending is null && watch.Elapsed >= TimeSpan.FromSeconds(23) && watch.Elapsed < TimeSpan.FromSeconds(40), "25-second deadline cancels actual awaited I/O");
        var drainingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var drainingRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.WorkTurnRead = async ct => { drainingEntered.SetResult(); await drainingRelease.Task; return new(Empty(), good.Terminal); };
        var drainingRead = service.WorkTurnFactsAsync("development-chat", context.ProjectId, link.LinkId, token); await drainingEntered.Task.WaitAsync(token);
        var drain = ((IAsyncDisposable)service).DisposeAsync().AsTask(); Check(!drain.IsCompleted && !drainingRead.IsCompleted, "Owner disposal waits for real WorkTurn I/O");
        drainingRelease.SetResult(); await drainingRead; await drain;
        Check(mutations == 0 && backend.Sends == 0 && old.Calls == 0, "No mutation/legacy/native fallback");
        await app.StopAsync(token); await native.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), new JsonObject { ["passed"] = true, ["assertions"] = assertions, ["schemaDefinitions"] = 49, ["nativeMutations"] = mutations,
            ["isolatedBridge"] = true, ["nativeHttpFixture"] = true, ["installedNativeVerified"] = false }.ToJsonString(), token);
        Console.WriteLine($"PASS workturn facts: {assertions} assertions; {output}");

        async Task Denied(Func<Task<ExternalChatWorkTurnFacts>> read)
        { try { await read(); throw new Exception("Expected scope denial"); } catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { Check(true, "Scope/identity refusal: " + error.GetType().Name); } }
    }
    private static JsonObject Specification(JsonObject golden)
    {
        var value = PendingFactsChecks.Specification();
        value["paths"]!["/api/session/{sessionID}/message"] = new JsonObject { ["get"] = golden["get"]!.DeepClone() };
        value["components"]!["schemas"]!["SessionMessagesResponse"] = golden["response"]!.DeepClone();
        foreach (var p in golden["schemas"]!.AsObject()) value["components"]!["schemas"]![p.Key] = p.Value!.DeepClone();
        return value;
    }
    private static JsonObject GoodPrefix() => JsonNode.Parse("""{"data":[{"id":"msg_idle","time":{"created":3},"type":"idle","outcome":"succeeded"},{"id":"msg_assistant","time":{"created":1,"completed":2},"type":"assistant","agent":"fixture","model":{"id":"chat","providerID":"fixture"},"finish":"stop","metadata":{"private":"SECRET"},"content":[{"type":"text","text":"SECRET"},{"type":"reasoning","text":"SECRET"}]}],"cursor":{"previous":null,"next":null}}""")!.AsObject();
    private static JsonObject Tool(string status)
    {
        var tool = JsonNode.Parse("""{"type":"tool","id":"tool_one","name":"SECRET","time":{"created":1,"completed":2},"state":{"status":"completed","input":{"toolArguments":"SECRET"},"content":[{"type":"text","text":"SECRET"}]}}""")!.AsObject();
        var state = tool["state"]!.AsObject(); state["status"] = status;
        if (status == "streaming") { state["input"] = "SECRET"; state.Remove("content"); }
        if (status == "running") { state.Remove("content"); state["metadata"] = new JsonObject(); }
        if (status == "error") { state.Remove("content"); state["error"] = JsonNode.Parse("""{"type":"error","message":"SECRET"}"""); }
        return tool;
    }
    private static ExternalSessionPendingSources Empty() { var e = new ExternalPendingSource("Observed", false, DateTimeOffset.UtcNow, "Observed"); return new(e, e, e); }
    private static async Task Until(Func<bool> ready, CancellationToken token) { while (!ready()) await Task.Delay(10, token); }
    private sealed class FixtureTransport(Uri address) : ISessionTransport
    {
        public string RegistrationPath => throw new NotSupportedException(); public Uri RegisteredAddress() => address;
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => Task.FromResult<INativeSessionConnection>(new Connection(address));
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token) => throw new NotSupportedException();
        public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    }
    private sealed class Connection(Uri address) : INativeSessionConnection
    { public HttpClient Client { get; } = new() { BaseAddress = address }; public string Version => "2.fixture"; public int ProcessId => Environment.ProcessId; public void Dispose() => Client.Dispose(); }
    private sealed class LegacyProvider : IExternalSessionBackend
    {
        public int Calls;
        public Task<JsonObject?> ReadAsync(string id, CancellationToken token) { Calls++; throw new Exception("Forbidden legacy read"); }
        public Task<JsonObject> MessagesAsync(string id, string? cursor, CancellationToken token) { Calls++; throw new Exception("Forbidden history fallback"); }
        public Task<bool> AdmittedAsync(string id, string message, string text, CancellationToken token) { Calls++; throw new Exception("Forbidden receipt"); }
        public Task SendAsync(string id, string message, string text, CancellationToken token) { Calls++; throw new Exception("Forbidden send"); }
    }
    private sealed class LegacyHost : IExternalChatSessions
    {
        public int Calls;
        private Exception Denied() { Calls++; return new Exception("Forbidden old host operation"); }
        public Task<ExternalChatPreview> PreviewAsync(string c, Guid p, string d, string s, CancellationToken t) => throw Denied();
        public Task<ExternalChatLink> AttachAsync(string c, Guid p, string d, string s, CancellationToken t) => throw Denied();
        public Task<ExternalChatLink> ReadAsync(string c, Guid p, Guid l, CancellationToken t) => throw Denied();
        public Task<ExternalChatMessages> MessagesAsync(string c, Guid p, Guid l, string? cursor, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend> SendAsync(string c, Guid p, Guid l, Guid r, string text, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend?> CheckAsync(string c, Guid p, Guid l, Guid r, CancellationToken t) => throw Denied();
        public Task<ExternalChatSend> DecideAsync(string c, Guid p, Guid l, Guid r, long id, string option, CancellationToken t) => throw Denied();
        public Task<IReadOnlyList<ModuleContracts.Inbox.InboxNativePermission>> PermissionsAsync(string c, Guid p, Guid l, CancellationToken t) => throw Denied();
        public Task<ModuleContracts.Inbox.InboxNativePermission> ReplyPermissionAsync(string c, Guid p, Guid l, long id, string d, CancellationToken t) => throw Denied();
    }
    private static class InterlockedExtensions
    { internal static void Max(ref int location, int value) { int old; do { old = Volatile.Read(ref location); if (old >= value) return; } while (Interlocked.CompareExchange(ref location, value, old) != old); } }
}
