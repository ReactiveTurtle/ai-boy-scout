using System.Net;
using System.Net.Http.Json;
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

internal static class PendingFactsChecks
{
    internal static async Task Run(string packages)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var output = Path.GetFullPath("artifacts/external-chat/pending-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
        var context = new ContextFixture(root); var backend = new ExternalFixture(root); backend.Seed("ses_pending");
        backend.Sessions["ses_pending"]["projectID"] = "proj_fixture";
        CompleteIdentity(backend.Sessions["ses_pending"]);
        var specification = Environment.GetEnvironmentVariable("PENDING_FACTS_OPENAPI_FIXTURE") is { Length: > 0 } schemaPath
            ? JsonNode.Parse(await File.ReadAllTextAsync(schemaPath, token))!.AsObject() : Specification();
        var responses = new Dictionary<string, JsonObject>();
        foreach (var suffix in new[] { "form", "permission", "inbox" }) responses[suffix] = new() { ["data"] = new JsonArray() };
        string? failedSource = null; var mutations = 0;
        string? rawSource = null, rawBody = null; int rawStatus = 200;
        var rawHeaders = new Dictionary<string, string>(); var schemaStatus = 200;
        var schemaHeaders = new Dictionary<string, string>();
        var identityHeaders = new Dictionary<string, string>(); int identityStatus = 200, identityTarget = 0, identityReads = 0;
        string? identitySchemaCase = null;
        JsonObject? identityBodyOverride = null; int identityBodyTarget = 0; string? identityBodyCase = null;
        var nativeBuilder = WebApplication.CreateBuilder(); nativeBuilder.WebHost.UseUrls("http://127.0.0.1:0"); nativeBuilder.Logging.ClearProviders();
        await using var native = nativeBuilder.Build();
        native.MapGet("/openapi.json", (HttpContext request) =>
        {
            foreach (var header in schemaHeaders) request.Response.Headers[header.Key] = header.Value;
            return Results.Json(specification, statusCode: schemaStatus);
        });
        native.MapGet("/api/session/{sid}", (HttpContext request, string sid) =>
        {
            var read = Interlocked.Increment(ref identityReads); var value = backend.Sessions[sid].DeepClone().AsObject();
            if (read == identityBodyTarget && identityBodyOverride is not null)
            {
                value = identityBodyOverride.DeepClone().AsObject();
                File.AppendAllText(Path.Combine(output, "identity-body-served.jsonl"), new JsonObject { ["case"] = identityBodyCase,
                    ["read"] = read, ["status"] = 200, ["body"] = new JsonObject { ["data"] = value.DeepClone() } }.ToJsonString() + Environment.NewLine);
            }
            if (identitySchemaCase is not null)
            {
                // A legitimate full root value with OPTIONAL safety fields absent.
                // Shape comes from the saved official schema, not the production validator.
                value = new JsonObject { ["id"] = value["id"]!.DeepClone(), ["projectID"] = value["projectID"]!.DeepClone(),
                    ["location"] = value["location"]!.DeepClone(), ["time"] = value["time"]!.DeepClone(), ["cost"] = 0,
                    ["tokens"] = JsonNode.Parse("""{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}}""") };
                value["time"]!["updated"] = 1;
                File.AppendAllText(Path.Combine(output, "identity-schema-" + identitySchemaCase + "-served.jsonl"), new JsonObject
                { ["read"] = read, ["status"] = 200, ["body"] = new JsonObject { ["data"] = value.DeepClone() } }.ToJsonString() + Environment.NewLine);
                return Results.Json(new JsonObject { ["data"] = value });
            }
            if (identityTarget == read)
            {
                foreach (var header in identityHeaders) request.Response.Headers[header.Key] = header.Value;
                // A partial frame can contain all essential address/time fields while omitting safety metadata.
                value.Remove("parentID"); value.Remove("metadata");
                File.AppendAllText(Path.Combine(output, "identity-coverage-served.jsonl"), new JsonObject { ["read"] = read,
                    ["status"] = identityStatus, ["headers"] = new JsonObject(identityHeaders.Select(header => KeyValuePair.Create<string, JsonNode?>(header.Key, JsonValue.Create(header.Value)))),
                    ["body"] = new JsonObject { ["data"] = value.DeepClone() } }.ToJsonString() + Environment.NewLine);
                return Results.Json(new JsonObject { ["data"] = value }, statusCode: identityStatus);
            }
            return Results.Json(new JsonObject { ["data"] = value });
        });
        native.MapGet("/api/session/{sid}/{suffix}", (HttpContext request, string sid, string suffix) =>
        {
            if (suffix == rawSource)
            {
                foreach (var header in rawHeaders) request.Response.Headers[header.Key] = header.Value;
                File.AppendAllText(Path.Combine(output, "coverage-served.jsonl"), new JsonObject { ["source"] = suffix, ["sessionId"] = sid,
                    ["status"] = rawStatus, ["headers"] = new JsonObject(rawHeaders.Select(header => KeyValuePair.Create<string, JsonNode?>(header.Key, JsonValue.Create(header.Value)))),
                    ["body"] = rawBody }.ToJsonString() + Environment.NewLine);
                return Results.Content(rawBody, "application/json", statusCode: rawStatus);
            }
            return suffix == failedSource ? Results.StatusCode(503) : Results.Json(responses[suffix]);
        });
        native.MapPost("/{**path}", () => { mutations++; return Results.StatusCode(500); });
        await native.StartAsync(token);
        var adapter = new ExternalSessionBackend(new FixtureTransport(new Uri(native.Urls.Single())));
        backend.PendingRead = ct => adapter.PendingFactsAsync("ses_pending", ct);
        backend.PendingIdentityRead = (id, ct) => adapter.ReadPendingIdentityAsync(id, ct);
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
        var link = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_pending", token);
        backend.Seed("ses_second"); backend.Sessions["ses_second"]["projectID"] = "proj_fixture";
        CompleteIdentity(backend.Sessions["ses_second"]);
        var secondLink = await service.AttachAsync("development-chat", context.ProjectId, root, "ses_second", token);
        var path = $"/api/plugins/development-chat/projects/{context.ProjectId}/external/links/{link.LinkId}/pending-facts";
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        var assertions = 0;
        void Check(bool success, string message)
        {
            assertions++;
            File.AppendAllText(Path.Combine(output, "assertions.jsonl"), new JsonObject { ["number"] = assertions, ["passed"] = success, ["case"] = message }.ToJsonString() + Environment.NewLine);
            if (!success) throw new Exception(message + "; evidence: " + output);
        }
        Check(typeof(ExternalSessionBackend).GetConstructor(Type.EmptyTypes) is not null, "Existing provider constructor ABI removed");
        var legacy = await ((IExternalSessionBackend)new LegacyBackend()).PendingFactsAsync("ses_pending", token);
        Check(legacy.Questions.State == "NotSupported" && legacy.Permissions.Pending is null && legacy.QueuedInput.Pending is null,
            "Old provider implementation defaulted to authoritative empty");
        Task<ExternalChatPendingFacts> Read() => service.PendingFactsAsync("development-chat", context.ProjectId, link.LinkId, token);
        var oldProvider = new LegacyBackend();
        try { await ((IExternalSessionBackend)oldProvider).ReadPendingIdentityAsync("ses_pending", token); throw new Exception("Expected legacy DIM NotSupported"); }
        catch (NotSupportedException) { Check(oldProvider.ReadCalls == 0, "Legacy identity DIM refuses without legacy ReadAsync/transport"); }
        backend.PendingIdentityRead = (id, ct) => ((IExternalSessionBackend)oldProvider).ReadPendingIdentityAsync(id, ct);
        var unsupported = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
        Check(unsupported is { Complete: false, Pending: null, SessionId: null, ConfirmedDirectory: null, Code: "PendingIdentityNotSupported" } && oldProvider.ReadCalls == 0,
            "Actual service facts stay incomplete without detached identity for legacy DIM provider");
        backend.PendingIdentityRead = (id, ct) => adapter.ReadPendingIdentityAsync(id, ct);
        // Run these original independent cases in full suites too, not just the opt-in matrix.
        {
            var frozenGenerated = specification.DeepClone().AsObject();
            await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-frozen-generated-original.json"), frozenGenerated.ToJsonString(), token);
            var goldenPath = Environment.GetEnvironmentVariable("PENDING_FACTS_IDENTITY_SCHEMA_GOLDEN");
            var golden = goldenPath is not null ? JsonNode.Parse(await File.ReadAllTextAsync(goldenPath, token))!.AsObject() : Specification();
            var goldenSchemas = golden["components"]!["schemas"]!;
            var fixtureDocument = JsonNode.Parse(await File.ReadAllTextAsync("tests/ExternalChatSessionsSmoke/identity-schema-golden.json", token))!;
            var fixtureDefinitions = fixtureDocument["schemas"]!.AsObject();
            if (goldenPath is not null)
                Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(goldenPath, token))) == fixtureDocument["fullDocumentSha256"]!.GetValue<string>(),
                    "Saved independent official golden bytes match their pinned public-document SHA256");
            Check(fixtureDefinitions.Count == 20 && fixtureDefinitions.All(definition => JsonNode.DeepEquals(goldenSchemas[definition.Key], definition.Value)),
                "Independent checked-in twenty-definition fixture matches saved official V2 identity closure");
            var fullInfo = goldenSchemas["Session.Info"]!;
            if (fullInfo["properties"]?["parentID"] is null || fullInfo["properties"]?["metadata"] is null ||
                fullInfo["required"]!.AsArray().Any(item => item?.GetValue<string>() is "parentID" or "metadata"))
                throw new Exception("Golden schema must describe full Session.Info with OPTIONAL parentID and metadata.");
            await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-golden-safety-definitions.json"), new JsonObject
            {
                ["Session.Info"] = fullInfo.DeepClone(), ["Session.ID"] = goldenSchemas["Session.ID"]!.DeepClone(),
                ["Session.Metadata"] = goldenSchemas["Session.Metadata"]!.DeepClone()
            }.ToJsonString(), token);
            var missing = frozenGenerated.DeepClone().AsObject(); missing["components"]!["schemas"]!.AsObject().Remove("Session.Info");
            var cases = new List<(string Name, JsonObject Document, bool Complete)> { ("missing-session-info", missing, false) };
            void Negative(string name, Action<JsonObject> change)
            { var document = golden.DeepClone().AsObject(); change(document); cases.Add((name, document, false)); }
            Negative("redefined-session-info", document => document["components"]!["schemas"]!["Session.Info"] = JsonNode.Parse("""{"type":"object"}"""));
            Negative("projected-info-without-safety", document =>
            {
                var properties = document["components"]!["schemas"]!["Session.Info"]!["properties"]!.AsObject();
                properties.Remove("parentID"); properties.Remove("metadata");
            });
            Negative("unknown-root-union", document =>
            {
                var original = document["components"]!["schemas"]!["Session.Info"]!.DeepClone();
                var projected = original.DeepClone(); projected["properties"]!.AsObject().Remove("parentID"); projected["properties"]!.AsObject().Remove("metadata");
                document["components"]!["schemas"]!["Session.Info"] = new JsonObject { ["anyOf"] = new JsonArray(original, projected) };
            });
            Negative("parent-field-redefined", document => document["components"]!["schemas"]!["Session.Info"]!["properties"]!["parentID"] = JsonNode.Parse("""{"type":"null"}"""));
            Negative("metadata-field-projected", document => document["components"]!["schemas"]!["Session.Info"]!["properties"]!["metadata"] =
                JsonNode.Parse("""{"type":"object","properties":{"external":{"type":"boolean"}},"additionalProperties":false}"""));
            Negative("parent-ref-target-redefined", document => document["components"]!["schemas"]!["Session.ID"] =
                JsonNode.Parse("""{"type":"string","enum":["ses_pending"]}"""));
            Negative("metadata-ref-target-projected", document => document["components"]!["schemas"]!["Session.Metadata"] =
                JsonNode.Parse("""{"type":"object","properties":{"external":{"type":"boolean"}},"additionalProperties":false}"""));
            Negative("metadata-ref-target-missing", document => document["components"]!["schemas"]!.AsObject().Remove("Session.Metadata"));
            Negative("location-ref-target-missing", document => document["components"]!["schemas"]!.AsObject().Remove("Location.PublicRef"));
            Negative("location-ref-target-projected", document => document["components"]!["schemas"]!["Location.PublicRef"] = JsonNode.Parse("""{"type":"object"}"""));
            Negative("absolute-path-ref-target-redefined", document => document["components"]!["schemas"]!["AbsolutePath"] = JsonNode.Parse("""{"type":"null"}"""));
            Negative("project-id-ref-target-union", document => document["components"]!["schemas"]!["Project.ID"] = JsonNode.Parse("""{"anyOf":[{"type":"string"},{"type":"null"}]}"""));
            Negative("time-field-projected", document => document["components"]!["schemas"]!["Session.Info"]!["properties"]!["time"]!["properties"]!.AsObject().Remove("busy"));
            Negative("time-field-redefined", document => document["components"]!["schemas"]!["Session.Info"]!["properties"]!["time"] = JsonNode.Parse("""{"type":"object"}"""));
            cases.Add(("known-full-schema-optional-safety-absent", golden.DeepClone().AsObject(), true));
            await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-case-plan.json"), new JsonArray(cases.Select(item => (JsonNode?)new JsonObject
            { ["name"] = item.Name, ["expectedComplete"] = item.Complete, ["expectedPending"] = item.Complete ? false : null }).ToArray()).ToJsonString(), token);
            foreach (var item in cases)
            {
                identitySchemaCase = item.Name; identityReads = 0;
                // Preserve the frozen original above; replacing only owned HTTP fixture data.
                specification.Clear(); foreach (var property in item.Document) specification[property.Key] = property.Value?.DeepClone();
                await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-" + item.Name + "-openapi.json"), specification.ToJsonString(), token);
                using var response = await http.GetAsync(path, token); var body = await response.Content.ReadAsStringAsync(token);
                await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-" + item.Name + "-core.json"), body, token);
                var observed = JsonNode.Parse(body)!;
                var accepted = item.Complete
                    ? observed["complete"]?.GetValue<bool>() == true && observed["pending"]?.GetValue<bool>() == false && observed["sessionId"]?.GetValue<string>() == "ses_pending"
                    : observed["complete"]?.GetValue<bool>() == false && observed["pending"] is null && observed["sessionId"] is null && observed["confirmedDirectory"] is null;
                Check(response.IsSuccessStatusCode && accepted,
                    $"Identity schema {item.Name}: expected complete={item.Complete}, pending={(item.Complete ? "false" : "null")}, no detached identity when incomplete; actual complete={observed["complete"]}/pending={observed["pending"]}, session={observed["sessionId"]}, directory={observed["confirmedDirectory"]}");
            }
            identitySchemaCase = null;
            specification.Clear(); foreach (var property in frozenGenerated) specification[property.Key] = property.Value?.DeepClone();
            var validBody = backend.Sessions["ses_pending"].DeepClone().AsObject();
            var invalidBodies = new List<(string Name, JsonObject Value)>();
            void BadBody(string name, Action<JsonObject> change)
            { var value = validBody.DeepClone().AsObject(); change(value); invalidBodies.Add((name, value)); }
            BadBody("parent-null", value => value["parentID"] = null);
            BadBody("metadata-scalar", value => value["metadata"] = "not-an-object");
            BadBody("metadata-provenance-owner-scalar", value => value["metadata"] = JsonNode.Parse("""{"ainbox":"unknown"}"""));
            BadBody("metadata-createdBy-not-string", value => value["metadata"] = JsonNode.Parse("""{"ainbox":{"createdBy":true}}"""));
            BadBody("metadata-purpose-not-string", value => value["metadata"] = JsonNode.Parse("""{"todograph":{"purpose":[]}}"""));
            BadBody("location-directory-not-string", value => value["location"]!["directory"] = 1);
            BadBody("id-not-string", value => value["id"] = true);
            BadBody("project-not-string", value => value["projectID"] = 1);
            BadBody("time-marker-not-number", value => value["time"]!["busy"] = "unknown");
            BadBody("required-time-created-missing", value => value["time"]!.AsObject().Remove("created"));
            BadBody("cost-not-number", value => value["cost"] = true);
            BadBody("tokens-not-object", value => value["tokens"] = "unknown");
            foreach (var target in new[] { 1, 2 })
            foreach (var item in invalidBodies)
            {
                identityReads = 0; identityBodyTarget = target; identityBodyOverride = item.Value; identityBodyCase = target + "-" + item.Name;
                var observed = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
                await File.WriteAllTextAsync(Path.Combine(output, "identity-body-" + identityBodyCase + "-core.json"),
                    System.Text.Json.JsonSerializer.Serialize(observed, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), token);
                Check(observed is { Complete: false, Pending: null, SessionId: null, ConfirmedDirectory: null, Code: "NativeIdentityCoverageUnknown" },
                    "Known schema rejects contradicting before/after identity body: " + target + " " + item.Name);
            }
            identityBodyOverride = null; identityBodyTarget = 0;
            await File.WriteAllTextAsync(Path.Combine(output, "identity-schema-result.json"), new JsonObject { ["passed"] = true,
                ["originalCasesExecuted"] = 10, ["originalCasesUnreached"] = 0, ["schemaCases"] = cases.Count,
                ["bodyCases"] = invalidBodies.Count * 2, ["legacyDefaultIdentityRefused"] = true, ["legacyReadCalls"] = oldProvider.ReadCalls,
                ["goldenFromSavedOfficial"] = goldenPath is not null, ["assertions"] = assertions, ["installed"] = false }.ToJsonString(), token);
            if (Environment.GetEnvironmentVariable("PENDING_FACTS_IDENTITY_SCHEMA_ONLY") == "1")
            {
                await app.StopAsync(token); await native.StopAsync(token);
                Console.WriteLine($"PASS dedicated identity schema: {cases.Count} schema + {invalidBodies.Count * 2} body cases; {assertions} assertions; {output}");
                return;
            }
        }
        var empty = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
        Check(empty is { Contract: "external-chat-pending-facts-v1", Complete: true, Pending: false, NativeState: "Idle" } && empty.SessionId == "ses_pending", "Actual isolated bridge/JSON/empty snapshot failed");
        Check(empty!.StartedAt <= empty.Questions.ObservedAt && empty.QueuedInput.ObservedAt <= empty.FinishedAt, "Observation window is not actual");
        // HTTP coverage is part of the narrow unpaginated contract, even when the
        // JSON body alone has the recognized shape. An unrelated header is allowed.
        rawSource = "form"; rawStatus = 200; rawBody = "{\"data\":[]}"; rawHeaders["X-Fixture-Trace"] = "owned";
        Check(await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token) is { Complete: true, Pending: false }, "Unrelated HTTP header must not invalidate full200 response");
        rawSource = null; rawHeaders.Clear();
        var coverageCases = new List<(string Source, int Status, string? Header, string? Value)>();
        foreach (var suffix in responses.Keys)
        {
            coverageCases.Add((suffix, 206, null, null));
            foreach (var (header, value) in new[]
            {
                ("Content-Range", "items 0-0/2"),
                ("Link", "</api/session/ses_pending/" + suffix + "?cursor=more>; rel=\"next\""),
                ("X-Next-Cursor", "more"),
                ("X-Continuation-Token", "more"),
                ("X-Total-Count", "1")
            }) coverageCases.Add((suffix, 200, header, value));
        }
        coverageCases.Add(("openapi", 206, null, null));
        await File.WriteAllTextAsync(Path.Combine(output, "coverage-case-plan.json"), new JsonArray(coverageCases.Select(item => (JsonNode?)new JsonObject
        {
            ["source"] = item.Source, ["status"] = item.Status, ["header"] = item.Header, ["value"] = item.Value,
            ["expectedComplete"] = false, ["expectedPending"] = null
        }).ToArray()).ToJsonString(), token);
        foreach (var item in coverageCases)
        {
            rawSource = item.Source == "openapi" ? null : item.Source; rawStatus = item.Status; rawBody = "{\"data\":[]}";
            schemaStatus = item.Source == "openapi" ? item.Status : 200;
            rawHeaders.Clear(); if (item.Header is not null) rawHeaders[item.Header] = item.Value!;
            var name = item.Source + "-" + item.Status + "-" + (item.Header ?? "status");
            using var response = await http.GetAsync(path, token);
            var coreWire = await response.Content.ReadAsStringAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, "coverage-" + name + "-core.json"), coreWire, token);
            var observed = JsonNode.Parse(coreWire)!;
            var sources = new[] { observed["questions"]!, observed["permissions"]!, observed["queuedInput"]! };
            var index = item.Source == "form" ? 0 : item.Source == "permission" ? 1 : 2;
            var adjacent = item.Source == "openapi" || sources.Where((_, i) => i != index).All(source => source["state"]!.GetValue<string>() == "Observed" &&
                source["pending"]?.GetValue<bool>() == false && source["observedAt"] is not null);
            var affected = item.Source == "openapi" ? sources.All(source => source["state"]!.GetValue<string>() != "Observed" && source["pending"] is null) :
                sources[index]["state"]!.GetValue<string>() != "Observed" && sources[index]["pending"] is null;
            Check(response.IsSuccessStatusCode && !observed["complete"]!.GetValue<bool>() && observed["pending"] is null && affected && adjacent,
                $"HTTP coverage {name}: expected affected !=Observed/pending=null, complete=false/pending=null, adjacent200 preserved; actual source={sources[index]["state"]}/pending={sources[index]["pending"]}, complete={observed["complete"]}/pending={observed["pending"]}");
        }
        rawSource = null; rawBody = null; rawHeaders.Clear(); schemaStatus = 200;
        // Extend, never replace, the original nineteen HTTP-coverage cases.
        foreach (var status in new[] { 201, 202, 203, 205, 208, 226 })
        {
            rawSource = "form"; rawStatus = status; rawBody = "{\"data\":[]}";
            var observed = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
            Check(observed is { Complete: false, Pending: null, Questions.Pending: null, Permissions.State: "Observed", QueuedInput.State: "Observed" }, "Unexpected successful HTTP status must not prove coverage " + status);
        }
        rawStatus = 200;
        foreach (var (header, value) in new[] { ("Content-Range", "not-a-range"), ("Link", "not-a-link"),
            ("Link", "</items>; rel=\"canonical next\""), ("Link", "</items>; rel=prev"), ("X-Page", "1"), ("X-Total-Pages", "1") })
        {
            rawHeaders.Clear(); rawHeaders[header] = value;
            Check(await Read() is { Complete: false, Pending: null, Questions.Pending: null }, "Malformed or explicit coverage marker not authoritative: " + header + " " + value);
        }
        rawHeaders.Clear(); rawHeaders["Link"] = "</contract>; rel=canonical";
        Check(await Read() is { Complete: true, Pending: false }, "Non-pagination Link relation remains allowed");
        rawSource = null; rawBody = null; rawHeaders.Clear();
        foreach (var suffix in responses.Keys)
        {
            var operation = specification["paths"]!["/api/session/{sessionID}/" + suffix]!["get"]!;
            var fullResponse = operation["responses"]!["200"]!;
            var originalHeaders = fullResponse["headers"]?.DeepClone();
            foreach (var header in new[] { "Content-Range", "Link", "X-Next-Cursor", "X-Continuation-Token", "X-Total-Count" })
            {
                fullResponse["headers"] = new JsonObject { [header] = JsonNode.Parse("""{"schema":{"type":"string"}}""") };
                var observed = await Read(); var affected = suffix == "form" ? observed.Questions : suffix == "permission" ? observed.Permissions : observed.QueuedInput;
                Check(!observed.Complete && observed.Pending is null && affected is { State: "NotSupported", Pending: null }, "Declared200 coverage header without actual header must reject selection: " + suffix + " " + header);
            }
            fullResponse["headers"] = new JsonObject { ["X-Fixture-Trace"] = JsonNode.Parse("""{"schema":{"type":"string"}}""") };
            operation["responses"]!["206"] = JsonNode.Parse("""{"description":"Optional partial representation"}""");
            Check(await Read() is { Complete: true, Pending: false }, "Ordinary declared header/alternative206 must not invalidate recognized full200 " + suffix);
            operation["responses"]!.AsObject().Remove("206");
            if (originalHeaders is null) fullResponse.AsObject().Remove("headers"); else fullResponse["headers"] = originalHeaders;
        }
        // These are actual ExternalSessionBackend.ReadPendingIdentityAsync HTTP calls, not the legacy mock.
        foreach (var target in new[] { 1, 2 })
        foreach (var (status, header, value) in new[] { (206, (string?)null, (string?)null), (202, null, null),
            (200, "Content-Range", "items 0-0/2"), (200, "X-Next-Cursor", "more"), (200, "Link", "</session>; rel=next") })
        {
            identityReads = 0; identityTarget = target; identityStatus = status; identityHeaders.Clear();
            if (header is not null) identityHeaders[header] = value!;
            using var response = await http.GetAsync(path, token); var body = await response.Content.ReadAsStringAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, $"identity-coverage-{target}-{status}-{header ?? "status"}.json"), body, token);
            var observed = JsonNode.Parse(body)!;
            Check(response.IsSuccessStatusCode && observed["complete"]!.GetValue<bool>() == false && observed["pending"] is null &&
                observed["code"]!.GetValue<string>() == "NativeIdentityCoverageUnknown", "Before/after partial identity cannot omit safety metadata: target=" + target + " " + status + " " + header);
        }
        identityTarget = 0; identityStatus = 200; identityHeaders.Clear();
        var identityResponse = specification["paths"]!["/api/session/{sessionID}"]!["get"]!["responses"]!["200"]!;
        foreach (var header in new[] { "Content-Range", "X-Next-Cursor" })
        {
            identityResponse["headers"] = new JsonObject { [header] = JsonNode.Parse("""{"schema":{"type":"string"}}""") };
            Check(await Read() is { Complete: false, Pending: null, Code: "NativeIdentityCoverageUnknown" }, "Declared identity response coverage is mandatory " + header);
        }
        identityResponse.AsObject().Remove("headers");
        schemaHeaders["Content-Range"] = "bytes 0-0/2";
        Check(await Read() is { Complete: false, Pending: null }, "Partial schema headers cannot authorize identity or source coverage"); schemaHeaders.Clear();
        Check(await Read() is { Complete: true, Pending: false }, "Full known identity/schema/sources recover after coverage errors");
        await File.WriteAllTextAsync(Path.Combine(output, "coverage-result.json"), new JsonObject { ["passed"] = true, ["originalNegativeCasesExecuted"] = coverageCases.Count,
            ["originalNegativeCasesUnreached"] = 0, ["assertions"] = assertions, ["identityReadsRealAdapter"] = true, ["installed"] = false }.ToJsonString(), token);
        if (Environment.GetEnvironmentVariable("PENDING_FACTS_COVERAGE_ONLY") == "1")
        {
            await app.StopAsync(token); await native.StopAsync(token);
            Console.WriteLine($"PASS pending HTTP coverage only: {assertions} assertions; all{coverageCases.Count} original negative cases reached; {output}");
            return;
        }
        foreach (var suffix in responses.Keys)
        {
            responses[suffix]["data"] = suffix switch
            {
                "form" => JsonNode.Parse("""[{"id":"form_one","sessionID":"ses_pending","title":"private title","fields":[]}]"""),
                "permission" => JsonNode.Parse("""[{"id":"per_one","sessionID":"ses_pending","action":"private tool","resources":["private path"]}]"""),
                _ => JsonNode.Parse("""[{"id":"msg_one","sessionID":"ses_pending","type":"user","delivery":"queue","time":{"created":1},"payload":{"text":"private text"}}]""")
            };
            var one = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
            Check(one is { Complete: true, Pending: true } && one.Questions.Pending == (suffix == "form") &&
                one.Permissions.Pending == (suffix == "permission") && one.QueuedInput.Pending == (suffix == "inbox"), "Actual isolated GET sole-source " + suffix);
            responses[suffix]["data"] = new JsonArray();
        }
        foreach (var kind in new[] { "user", "synthetic", "compaction", "move" })
        foreach (var delivery in new[] { "steer", "queue" })
        {
            responses["inbox"]["data"] = new JsonArray(new JsonObject { ["id"] = "msg_fixture", ["sessionID"] = "ses_pending", ["type"] = kind,
                ["delivery"] = delivery, ["time"] = new JsonObject { ["created"] = 1 }, ["payload"] = new JsonObject() });
            Check(await Read() is { Complete: true, Pending: true, QueuedInput.Pending: true }, "Lost inbox kind/delivery " + kind + delivery);
        }
        responses["form"]["data"] = JsonNode.Parse("""[{"id":"form_fixture","sessionID":"ses_pending","title":"private title","fields":[]}]""");
        responses["permission"]["data"] = JsonNode.Parse("""[{"id":"per_fixture","sessionID":"ses_pending","action":"private tool","resources":["private path"]}]""");
        var all = await Read();
        Check(all is { Complete: true, Questions.Pending: true, Permissions.Pending: true, QueuedInput.Pending: true }, "Pending forms without state or native permissions lost");
        var wire = await http.GetStringAsync(path, token);
        Check(!wire.Contains("private") && !wire.Contains("msg_fixture") && !wire.Contains("per_fixture") && !wire.Contains("form_fixture"), "Native content leaked");
        failedSource = "permission";
        var partial = await Read();
        Check(!partial.Complete && partial.Pending is null && partial.Permissions.State == "Unavailable" && partial.Questions.Pending == true && partial.QueuedInput.Pending == true, "One unavailable source erased neighbors or became empty");
        failedSource = null;
        foreach (var suffix in responses.Keys) responses[suffix]["data"] = new JsonArray();
        foreach (var suffix in responses.Keys)
        foreach (var (body, status, expected) in new[]
        {
            ("{\"data\":[]}", 503, "Unavailable"),
            ("{\"data\":[]}", 404, "NotSupported"),
            ("{\"data\":[]}", 501, "NotSupported"),
            ("{\"data\":[", 200, "Unknown"),
            ("[]", 200, "Unknown"),
            ("{\"data\":null}", 200, "Unknown"),
            ("{}", 200, "Unknown"),
            ("{\"data\":[],\"hasMore\":false}", 200, "Unknown"),
            ("{\"data\":[],\"cursor\":null}", 200, "Unknown"),
            ("{\"data\":[null]}", 200, "Unknown"),
            ("{\"data\":[{\"id\":\"foreign\",\"sessionID\":\"ses_foreign\"}]}", 200, "Unknown"),
            ("{\"data\":[],\"padding\":\"" + new string('x', 2 * 1024 * 1024) + "\"}", 200, "Unavailable")
        })
        {
            rawSource = suffix; rawBody = body; rawStatus = status;
            var observed = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
            var sources = new[] { observed!.Questions, observed.Permissions, observed.QueuedInput };
            var index = suffix == "form" ? 0 : suffix == "permission" ? 1 : 2;
            Check(!observed.Complete && observed.Pending is null && sources[index].State == expected && sources[index].Pending is null &&
                sources.Where((_, i) => i != index).All(item => item is { State: "Observed", Pending: false, ObservedAt: not null }),
                $"HTTP parser {suffix} status={status} bytes={body.Length} expected={expected}; preserve two adjacent observations");
        }
        rawSource = null; rawBody = null;
        var savedSpec = specification.DeepClone().AsObject();
        foreach (var suffix in responses.Keys)
        {
            var shape = suffix == "form" ? "Form.Info" : suffix == "permission" ? "Permission.Request" : "Session.Inbox.User";
            // Same operation description alone is not schema evidence.
            specification["components"]!["schemas"]![shape]!["additionalProperties"] = true;
            var observed = await Read(); var source = suffix == "form" ? observed.Questions : suffix == "permission" ? observed.Permissions : observed.QueuedInput;
            Check(!observed.Complete && observed.Pending is null && source.State == "NotSupported", "Reject changed object schema despite unchanged description " + suffix);
            specification["components"] = savedSpec["components"]!.DeepClone();
        }
        responses["inbox"]["cursor"] = "more";
        Check(await Read() is { Complete: false, Pending: null, QueuedInput.State: "Unknown" }, "Unknown pagination accepted"); responses["inbox"].Remove("cursor");
        responses["inbox"]["data"] = JsonNode.Parse("""[{"id":"unknown","sessionID":"ses_pending","type":"future"}]""");
        Check(await Read() is { Complete: false, QueuedInput.Pending: null }, "Unknown kind filtered to empty");
        responses["inbox"]["data"] = JsonNode.Parse("""[{"id":"foreign","sessionID":"ses_foreign","type":"user"}]""");
        Check(await Read() is { Complete: false, QueuedInput.State: "Unknown" }, "Foreign item accepted"); responses["inbox"]["data"] = new JsonArray();
        var get = specification["paths"]!["/api/session/{sessionID}/form"]!["get"]!;
        get["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "cursor", ["in"] = "query" });
        Check(await Read() is { Complete: false, Questions.State: "NotSupported" }, "Unsupported installed list selection accepted"); get["parameters"]!.AsArray().RemoveAt(1);
        var time = backend.Sessions["ses_pending"]["time"]!.DeepClone();
        backend.Sessions["ses_pending"]["time"] = new JsonObject();
        Check(await Read() is { Complete: false, NativeState: "Unknown", Pending: null }, "Missing markers became Idle");
        backend.Sessions["ses_pending"]["time"] = new JsonObject { ["created"] = 1, ["updated"] = 1, ["busy"] = 2, ["idle"] = 1 };
        Check(await Read() is { Complete: true, NativeState: "Running" }, "Known running state lost"); backend.Sessions["ses_pending"]["time"] = time;
        backend.Sessions["ses_pending"].Remove("projectID");
        Check(await Read() is { Complete: false, Pending: null }, "Missing native project identity accepted as complete"); backend.Sessions["ses_pending"]["projectID"] = "proj_fixture";
        foreach (var markers in new[] { "{}", "{\"idle\":\"1\"}", "{\"busy\":-1,\"idle\":1}", "{\"idle\":true}", "{\"archived\":\"bad\"}" })
        {
            backend.Sessions["ses_pending"]["time"] = JsonNode.Parse(markers);
            Check(await Read() is { Complete: false, Pending: null, NativeState: "Unknown" }, "Unknown malformed native markers " + markers);
        }
        backend.Sessions["ses_pending"]["time"] = JsonNode.Parse("""{"created":1,"updated":1,"idle":1}""");
        Check(await Read() is { Complete: true, NativeState: "Idle" }, "Integer JSON idle timestamp remains known");
        backend.Sessions["ses_pending"]["time"] = JsonNode.Parse("""{"created":1,"updated":1,"archived":2}""");
        Check(await Read() is { Complete: true, NativeState: "Archived" }, "Known archived state remains explicit");
        backend.Sessions["ses_pending"]["time"] = time.DeepClone();
        backend.PendingRead = async ct => { var result = await adapter.PendingFactsAsync("ses_pending", ct); backend.Sessions["ses_pending"]["time"]!["idle"] = 2; return result; };
        Check(await Read() is { Complete: false, NativeState: "Unknown", Pending: null }, "Marker changed between before/after reads must not become complete");
        backend.Sessions["ses_pending"]["time"] = time.DeepClone(); backend.PendingRead = ct => adapter.PendingFactsAsync("ses_pending", ct);
        context.Enabled = false;
        Check((await http.GetAsync(path, token)).StatusCode == HttpStatusCode.Forbidden, "Disabled consumer exposed pending"); context.Enabled = true;
        await Denied(() => service.PendingFactsAsync("other", context.ProjectId, link.LinkId, token));
        await Denied(() => service.PendingFactsAsync("development-chat", Guid.NewGuid(), link.LinkId, token));
        await Denied(() => service.PendingFactsAsync("development-chat", context.ProjectId, Guid.NewGuid(), token));
        backend.Sessions["ses_pending"]["parentID"] = "ses_parent"; await Denied(Read); backend.Sessions["ses_pending"].Remove("parentID");
        backend.Sessions["ses_pending"]["metadata"] = JsonNode.Parse("""{"ainbox":{"createdBy":"todograph"}}"""); await Denied(Read);
        backend.Sessions["ses_pending"]["metadata"] = new JsonObject();
        backend.PendingRead = async ct => { var result = await adapter.PendingFactsAsync("ses_pending", ct); backend.Sessions["ses_pending"]["location"]!["directory"] = Path.GetDirectoryName(root); return result; };
        await Denied(Read); backend.Sessions["ses_pending"]["location"]!["directory"] = root;
        backend.PendingRead = async ct => { var result = await adapter.PendingFactsAsync("ses_pending", ct); context.Enabled = false; return result; };
        await Denied(Read); context.Enabled = true;
        foreach (var (field, value) in new[] { ("id", "ses_changed"), ("projectID", "proj_changed"), ("parentID", "ses_parent") })
        {
            var original = backend.Sessions["ses_pending"][field]?.DeepClone();
            backend.PendingRead = async ct => { var result = await adapter.PendingFactsAsync("ses_pending", ct); backend.Sessions["ses_pending"][field] = value; return result; };
            await Denied(Read);
            if (original is null) backend.Sessions["ses_pending"].Remove(field); else backend.Sessions["ses_pending"][field] = original;
        }
        backend.PendingRead = async ct => { var result = await adapter.PendingFactsAsync("ses_pending", ct); context.UnavailableDirectory = root; return result; };
        await Denied(Read); context.UnavailableDirectory = null;
        // A shared owner limiter: two admitted operations, sixteen queued, nineteenth refused.
        var entered = 0; var active = 0; var maximum = 0; var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.PendingRead = async ct =>
        {
            Interlocked.Increment(ref entered); var current = Interlocked.Increment(ref active);
            if (current == 2) Interlocked.Exchange(ref maximum, 2); else Interlocked.CompareExchange(ref maximum, 1, 0);
            try { await release.Task.WaitAsync(ct); return new(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported()); }
            finally { Interlocked.Decrement(ref active); }
        };
        using var queuedCancellation = new CancellationTokenSource();
        var reads = Enumerable.Range(0, 18).Select(i => service.PendingFactsAsync("development-chat", context.ProjectId,
            i % 2 == 0 ? link.LinkId : secondLink.LinkId, i == 17 ? queuedCancellation.Token : token)).ToArray();
        await Until(() => Volatile.Read(ref entered) == 2, token);
        var full = await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token);
        Check(full!.Code == "ReadQueueFull" && full.Pending is null && entered == 2, "Global bounded queue across two links and actual API not enforced");
        queuedCancellation.Cancel();
        Check(await reads[17] is { Code: "Cancelled", Pending: null } && entered == 2, "Queued cancellation must not start native I/O");
        var replacement = Read();
        // Read operations never acquire the command gate. A read-only original-send lookup completes while readers wait.
        var commandCheck = service.CheckAsync("development-chat", context.ProjectId, link.LinkId, Guid.NewGuid(), token);
        Check(await commandCheck.WaitAsync(TimeSpan.FromSeconds(2), token) is null, "Read occupied command gate");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var cancellation = await service.PendingFactsAsync("development-chat", context.ProjectId, link.LinkId, cancelled.Token);
        Check(cancellation.Code == "Cancelled" && cancellation.Pending is null, "Cancellation became empty success");
        release.SetResult(); await Task.WhenAll(reads); await replacement;
        Check(maximum == 2 && active == 0, "Read lease released before I/O completion or exceeded limit");
        backend.PendingRead = ct => adapter.PendingFactsAsync("ses_pending", ct);
        Check((await Read()).Complete && mutations == 0 && backend.Sends == 0, "Read failed to recover or caused mutation");
        // Dedicated actual development-chat-feature lifecycle. Only the owned fixture
        // manifest changes inside the trusted ReloadAsync callback; no installed DLLs.
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        var packageManifest = Path.Combine(Path.GetFullPath(packages), "development-chat", "plugin.json");
        var initialManifest = await File.ReadAllTextAsync(packageManifest, token);
        var initialShape = JsonNode.Parse(initialManifest)!;
        var initialVersion = initialShape["version"]!.GetValue<string>(); var initialNumber = Version.Parse(initialVersion);
        Check(initialShape["exports"]!.AsArray().Single()!.GetValue<string>() == "development-chat-feature" &&
            initialShape["runtimeMode"]!.GetValue<string>() == "isolated-v1", "Actual export/runtime retained in private fixture");
        var heldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.PendingRead = async ct =>
        {
            heldEntered.SetResult();
            try { await heldRelease.Task; return await adapter.PendingFactsAsync("ses_pending", token); }
            finally { heldExited.SetResult(); }
        };
        using (var aborted = new CancellationTokenSource())
        {
            var heldHttp = http.GetAsync(path, aborted.Token); await heldEntered.Task.WaitAsync(token); aborted.Cancel();
            try { using var ignored = await heldHttp; throw new Exception("Expected owned client cancellation"); }
            catch (OperationCanceledException) { Check(true, "Owned HTTP client cancellation observed"); }
            var published = false;
            try
            {
                await runtime.ReloadAsync("development-chat", initialVersion, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(200), token);
                throw new Exception("Expected drain timeout while native cleanup is held");
            }
            catch (OperationCanceledException) { Check(!published && !heldExited.Task.IsCompleted && runtime.Read("development-chat")?.State == "Running", "Cancelled pending HTTP retains generation until actual awaited I/O exits"); }
            finally { heldRelease.TrySetResult(); }
            await heldExited.Task.WaitAsync(token);
        }
        backend.PendingRead = ct => adapter.PendingFactsAsync("ses_pending", ct);
        var previousVersion = initialVersion;
        for (var cycle = 1; cycle <= 6; cycle++)
        {
            var nextVersion = $"{initialNumber.Major}.{initialNumber.Minor}.{initialNumber.Build + cycle}";
            var status = await runtime.ReloadAsync("development-chat", previousVersion, async ct =>
            {
                var next = JsonNode.Parse(initialManifest)!; next["version"] = nextVersion;
                await File.WriteAllTextAsync(packageManifest, next.ToJsonString(), ct);
            }, TimeSpan.FromSeconds(15), token);
            Check(status.State == "Running" && status.RetiredGenerations == cycle, "Actual development-chat-feature generation collected cycle " + cycle);
            Check(await http.GetFromJsonAsync<ExternalChatPendingFacts>(path, token) is { Complete: true, Pending: false }, "Fresh generated JSON and bound bridge after lifecycle cycle " + cycle);
            previousVersion = nextVersion;
        }
        await File.WriteAllTextAsync(Path.Combine(output, "lifecycle-result.json"), new JsonObject { ["passed"] = true, ["retiredGenerations"] = 6,
            ["export"] = "development-chat-feature", ["actualCatalog"] = true, ["cancelledCallHeldLease"] = true, ["installed"] = false, ["nativeJobsVerified"] = false }.ToJsonString(), token);
        backend.PendingRead = async ct => { await Task.Delay(Timeout.Infinite, ct); throw new Exception("Unreachable"); };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var expired = await Read();
        Check(expired is { Complete: false, Pending: null, Code: "ReadDeadlineOrStopping" } && watch.Elapsed >= TimeSpan.FromSeconds(23) && watch.Elapsed < TimeSpan.FromSeconds(40), "Owner 25-second deadline did not cancel awaited I/O");
        var drainingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drainingRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.PendingRead = async ct =>
        {
            drainingEntered.SetResult();
            // Deliberately delay cooperative cleanup: disposal must not release a live operation early.
            await drainingRelease.Task;
            return new(ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported(), ExternalPendingSource.NotSupported());
        };
        var drainingRead = Read(); await drainingEntered.Task.WaitAsync(token);
        var drain = ((IAsyncDisposable)service).DisposeAsync().AsTask();
        Check(!drain.IsCompleted && !drainingRead.IsCompleted, "Shutdown disposed a resource before real read completion");
        drainingRelease.SetResult(); await drainingRead; await drain;
        Check(drain.IsCompletedSuccessfully, "Shutdown failed to drain tracked reads");
        await app.StopAsync(token); await native.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), new JsonObject { ["passed"] = true, ["assertions"] = assertions, ["nativeMutations"] = mutations,
            ["isolatedBridge"] = true, ["nativeHttpFixture"] = true, ["installedNativeVerified"] = false }.ToJsonString(), token);
        Console.WriteLine($"PASS pending facts: {assertions} assertions; isolated bridge/JSON + native HTTP fixture; {output}");

        async Task Denied(Func<Task<ExternalChatPendingFacts>> read)
        {
            try { await read(); throw new Exception("Expected scope/identity denial"); }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException) { Check(true, "Scope/identity denied: " + error.GetType().Name); }
        }
    }
    private static async Task Until(Func<bool> ready, CancellationToken token)
    { while (!ready()) await Task.Delay(10, token); }

    private static void CompleteIdentity(JsonObject value)
    {
        value["cost"] = 0;
        value["tokens"] = JsonNode.Parse("""{"input":0,"output":0,"reasoning":0,"cache":{"read":0,"write":0}}""");
        value["time"]!["updated"] = 1;
        foreach (var rule in value["permissions"]!.AsArray()) rule!["resource"] = "*";
    }

    // Minimal explicit documented schemas, not a mock of the parser result. The actual
    // adapter fetches them over HTTP and rejects mutations/pagination in the tests above.
    internal static JsonObject Specification()
    {
        var paths = new JsonObject(); var schemas = new JsonObject();
        JsonObject Shape(string required, string properties) => new() { ["type"] = "object", ["additionalProperties"] = false,
            ["required"] = new JsonArray(required.Split(',').Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
            ["properties"] = new JsonObject(properties.Split(',').Select(value => KeyValuePair.Create<string, JsonNode?>(value, new JsonObject()))) };
        foreach (var (suffix, operation, schema, description) in new[] {
            ("form", "session.form.list", "Form.Info", "Retrieve pending forms for a session."),
            ("permission", "session.permission.list", "Permission.Request", "Retrieve pending permission requests owned by a session."),
            ("inbox", "session.inbox.list", "Session.Inbox.Info", "List user, synthetic, compaction and move items not yet delivered to the agent, oldest first. Delivered user and synthetic items move to session.message.list.") })
        {
            var envelope = Shape("data", "data"); envelope["properties"]!["data"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } };
            paths["/api/session/{sessionID}/" + suffix] = new JsonObject { ["get"] = new JsonObject { ["operationId"] = operation, ["description"] = description,
                ["parameters"] = JsonNode.Parse("""[{"name":"sessionID","in":"path","required":true,"schema":{"type":"string"}}]"""),
                ["responses"] = new JsonObject { ["200"] = new JsonObject { ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = envelope } } } } } };
        }
        schemas["Form.Info"] = Shape("id,sessionID,title,fields", "id,sessionID,title,fields,metadata");
        schemas["Form.Info"]!["properties"] = JsonNode.Parse("""{"id":{"$ref":"#/components/schemas/Form.ID"},"sessionID":{"type":"string"},"title":{"type":"string"},"metadata":{"$ref":"#/components/schemas/Form.Metadata"},"fields":{"$ref":"#/components/schemas/Form.Fields"}}""");
        schemas["Permission.Request"] = Shape("id,sessionID,action,resources", "id,sessionID,action,resources,save,metadata,source,message");
        schemas["Permission.Request"]!["properties"] = JsonNode.Parse("""{"id":{"$ref":"#/components/schemas/Permission.ID"},"sessionID":{"$ref":"#/components/schemas/Session.ID"},"action":{"type":"string"},"resources":{"type":"array","items":{"type":"string"}},"save":{"type":"array","items":{"type":"string"}},"metadata":{"type":"object"},"source":{"$ref":"#/components/schemas/Permission.Source"},"message":{"type":"string"}}""");
        var variants = new JsonArray();
        foreach (var kind in new[] { "User", "Synthetic", "Compaction", "Move" })
        {
            var name = "Session.Inbox." + kind; variants.Add(new JsonObject { ["$ref"] = "#/components/schemas/" + name });
            var shape = Shape("id,sessionID,time,type,payload,delivery", "id,sessionID,time,type,payload,delivery");
            shape["properties"]!["type"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(kind.ToLowerInvariant()) };
            shape["properties"]!["id"] = new JsonObject { ["$ref"] = "#/components/schemas/Session.Message.ID" };
            shape["properties"]!["sessionID"] = new JsonObject { ["$ref"] = "#/components/schemas/Session.ID" };
            shape["properties"]!["payload"] = new JsonObject { ["$ref"] = "#/components/schemas/Session.Inbox." + kind + "Payload" };
            shape["properties"]!["time"] = JsonNode.Parse("""{"type":"object","properties":{"created":{"type":"number"}},"required":["created"],"additionalProperties":false}""");
            shape["properties"]!["delivery"] = new JsonObject { ["$ref"] = "#/components/schemas/Session.Inbox.Delivery" }; schemas[name] = shape;
        }
        schemas["Session.Inbox.Info"] = new JsonObject { ["anyOf"] = variants };
        schemas["Session.Inbox.Delivery"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("steer", "queue") };
        // Independent public snapshot, not data copied from the production validator's private constants.
        var identityDefinitions = JsonNode.Parse(File.ReadAllText("tests/ExternalChatSessionsSmoke/identity-schema-golden.json"))!["schemas"]!.AsObject();
        foreach (var definition in identityDefinitions) schemas[definition.Key] = definition.Value!.DeepClone();
        var identityEnvelope = Shape("data", "data"); identityEnvelope["properties"]!["data"] = new JsonObject { ["$ref"] = "#/components/schemas/Session.Info" };
        paths["/api/session/{sessionID}"] = new JsonObject { ["get"] = new JsonObject { ["operationId"] = "session.get",
            ["parameters"] = JsonNode.Parse("""[{"name":"sessionID","in":"path","required":true,"schema":{"type":"string"}}]"""),
            ["responses"] = new JsonObject { ["200"] = new JsonObject { ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = identityEnvelope } } } } } };
        return new() { ["openapi"] = "3.1.0", ["paths"] = paths, ["components"] = new JsonObject { ["schemas"] = schemas } };
    }
    private sealed class FixtureTransport(Uri address) : ISessionTransport
    {
        public string RegistrationPath => throw new NotSupportedException();
        public Uri RegisteredAddress() => address;
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => Task.FromResult<INativeSessionConnection>(new Connection(address));
        public Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token) => throw new NotSupportedException();
        public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    }
    private sealed class Connection(Uri address) : INativeSessionConnection
    {
        public HttpClient Client { get; } = new() { BaseAddress = address };
        public string Version => "2.fixture";
        public int ProcessId => Environment.ProcessId;
        public void Dispose() => Client.Dispose();
    }
    private sealed class LegacyBackend : IExternalSessionBackend
    {
        public int ReadCalls;
        public Task<JsonObject?> ReadAsync(string id, CancellationToken token) { ReadCalls++; throw new NotSupportedException(); }
        public Task<JsonObject> MessagesAsync(string id, string? cursor, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> AdmittedAsync(string id, string message, string text, CancellationToken token) => throw new NotSupportedException();
        public Task SendAsync(string id, string message, string text, CancellationToken token) => throw new NotSupportedException();
    }
}
