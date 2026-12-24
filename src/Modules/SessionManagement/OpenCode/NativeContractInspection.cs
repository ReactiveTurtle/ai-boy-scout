using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;

namespace SessionManagement.OpenCode;

// Diagnostic comparison of the EXISTING finite predicates, never a schema resolver,
// supported-profile registry or authority for WorkTurn/G1. Does not read session content.
internal static class NativeContractInspection
{
    internal static async Task<ExternalContractProfileInspection> ReadAsync(HttpClient client, string version, CancellationToken token)
    {
        if (string.IsNullOrEmpty(version) || version.Length > 128 || !Version.TryParse(version, out var parsed) || parsed.Major != 2)
            return ExternalContractProfileInspection.Incomplete("SourceVersionUnknown");
        try
        {
            var schema = await NativePendingFacts.Get(client, "openapi.json", token, requireJson: true);
            return schema is null ? ExternalContractProfileInspection.Incomplete("SchemaUnavailable") : Compare(schema, version);
        }
        catch (JsonException) { return ExternalContractProfileInspection.Incomplete("SchemaCoverageUnknown"); }
        catch (IOException) { return ExternalContractProfileInspection.Incomplete("SchemaUnavailable"); }
        catch (HttpRequestException) { return ExternalContractProfileInspection.Incomplete("SchemaUnavailable"); }
        catch (InvalidOperationException) { return ExternalContractProfileInspection.Incomplete("SchemaCoverageUnknown"); }
        catch (FormatException) { return ExternalContractProfileInspection.Incomplete("SchemaCoverageUnknown"); }
    }

    private static ExternalContractProfileInspection Compare(JsonObject document, string version)
    {
        var mismatches = new List<ExternalContractMismatch>(); var nodes = new List<ExternalContractNodeInspection>(); var count = 0; var overflow = false;
        void Check(string scope, string path, bool matches)
        {
            count++;
            if (matches) return;
            if (mismatches.Count == 128) { overflow = true; return; }
            mismatches.Add(new(scope, path, "ChangedOrMissing"));
        }
        void Equal(string scope, string path, JsonNode? actual, JsonNode? expected)
        {
            var matches = JsonNode.DeepEquals(actual, expected);
            Check(scope, path, matches);
            if (!matches && NativeContractNodeInspection.Allowed(path))
                nodes.Add(NativeContractNodeInspection.Create(path, expected, actual));
        }
        JsonNode? Schemas(string name) => At(document, "components", "schemas", name);
        JsonNode? Operation(string path, string verb) => At(document, "paths", path, verb);
        JsonNode? Response(JsonNode? operation) => At(operation, "responses", "200");
        JsonNode? Envelope(JsonNode? operation) => At(Response(operation), "content", "application/json", "schema");
        void Frame(string scope, string path, JsonNode? operation, string reference, bool list)
        {
            Check(scope, path + "/responses/200/coverage", NativePendingFacts.FullResponseContract(Response(operation)));
            var data = list ? new JsonObject { ["type"] = "array", ["items"] = Ref(reference) } : Ref(reference);
            var expected = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["data"] = data },
                ["required"] = new JsonArray("data"), ["additionalProperties"] = false };
            Equal(scope, path + "/responses/200/envelope", Envelope(operation), expected);
        }
        void Common(string scope, string path, string verb, string id, bool exactParameters, string? description = null)
        {
            var op = Operation(path, verb);
            Check(scope, path + "/" + verb, op is JsonObject);
            Check(scope, path + "/parameters", At(document, "paths", path, "parameters") is null);
            Check(scope, path + "/operationId", Text(At(op, "operationId")) == id);
            Check(scope, path + "/parameters/sessionID", Parameters(At(op, "parameters"), exactParameters));
            if (verb == "get") Check(scope, path + "/requestBody", At(op, "requestBody") is null);
            if (description is not null) Check(scope, path + "/description", Text(At(op, "description")) == description);
        }

        Check("document", "/openapi", Text(document["openapi"]) == "3.1.0");
        const string identityPath = "/api/session/{sessionID}";
        Common("identity", identityPath, "get", "session.get", false);
        Frame("identity", identityPath, Operation(identityPath, "get"), "Session.Info", false);
        foreach (var definition in JsonNode.Parse(NativePendingFacts.KnownIdentityDefinitions)!.AsObject())
            Equal("identity", "/components/schemas/" + definition.Key, Schemas(definition.Key), definition.Value);

        foreach (var (suffix, scope, id, item, description) in new[] {
            ("form", "forms", "session.form.list", "Form.Info", "Retrieve pending forms for a session."),
            ("permission", "permissions", "session.permission.list", "Permission.Request", "Retrieve pending permission requests owned by a session."),
            ("inbox", "inbox", "session.inbox.list", "Session.Inbox.Info", "List user, synthetic, compaction and move items not yet delivered to the agent, oldest first. Delivered user and synthetic items move to session.message.list.") })
        {
            var path = "/api/session/{sessionID}/" + suffix;
            Common(scope, path, "get", id, false, description);
            Frame(scope, path, Operation(path, "get"), item, true);
        }
        CompareSetObject("forms", "/components/schemas/Form.Info", Schemas("Form.Info"), Shape("id,sessionID,title,fields",
            JsonNode.Parse("""{"id":{"$ref":"#/components/schemas/Form.ID"},"sessionID":{"type":"string"},"title":{"type":"string"},"metadata":{"$ref":"#/components/schemas/Form.Metadata"},"fields":{"$ref":"#/components/schemas/Form.Fields"}}""")!.AsObject()), Check);
        CompareSetObject("permissions", "/components/schemas/Permission.Request", Schemas("Permission.Request"), Shape("id,sessionID,action,resources",
            JsonNode.Parse("""{"id":{"$ref":"#/components/schemas/Permission.ID"},"sessionID":{"$ref":"#/components/schemas/Session.ID"},"action":{"type":"string"},"resources":{"type":"array","items":{"type":"string"}},"save":{"type":"array","items":{"type":"string"}},"metadata":{"type":"object"},"source":{"$ref":"#/components/schemas/Permission.Source"},"message":{"type":"string"}}""")!.AsObject()), Check);
        // Required/enumeration order is not authority in the existing pending predicates.
        // Handle those exact set-valued checks explicitly rather than tightening them.
        var variants = new[] { "User", "Synthetic", "Compaction", "Move" };
        var info = Schemas("Session.Inbox.Info");
        Check("inbox", "/components/schemas/Session.Inbox.Info", info is JsonObject { Count: 1 } && At(info, "anyOf") is JsonArray { Count: 4 } alternatives &&
            alternatives.All(value => value is JsonObject { Count: 1 } && Text(At(value, "$ref")) is not null) &&
            alternatives.Select(value => Text(At(value, "$ref"))).Order().SequenceEqual(variants.Select(v => "#/components/schemas/Session.Inbox." + v).Order()));
        Check("inbox", "/components/schemas/Session.Inbox.Delivery", Text(At(Schemas("Session.Inbox.Delivery"), "type")) == "string" &&
            Names(At(Schemas("Session.Inbox.Delivery"), "enum"), "steer", "queue"));
        foreach (var variant in variants)
        {
            var expected = JsonNode.Parse(NativeContinuationPlan.InboxUser)!.AsObject();
            expected["properties"]!["type"]!["enum"] = new JsonArray(variant.ToLowerInvariant());
            expected["properties"]!["payload"] = Ref("Session.Inbox." + variant + "Payload");
            CompareSetObject("inbox", "/components/schemas/Session.Inbox." + variant, Schemas("Session.Inbox." + variant), expected, Check);
        }

        var terminal = JsonNode.Parse(NativeWorkTurnFacts.KnownProfile)!.AsObject();
        const string messagesPath = "/api/session/{sessionID}/message";
        var messages = Operation(messagesPath, "get"); var knownGet = terminal["get"]!;
        // Terminal has its own exact multi-parameter newest-prefix selection, not Common's session-only profile.
        Check("terminal", messagesPath + "/get", messages is JsonObject);
        Check("terminal", messagesPath + "/parameters", At(document, "paths", messagesPath, "parameters") is null);
        Check("terminal", messagesPath + "/requestBody", At(messages, "requestBody") is null);
        Equal("terminal", messagesPath + "/operationId", At(messages, "operationId"), knownGet["operationId"]);
        Equal("terminal", messagesPath + "/description", At(messages, "description"), knownGet["description"]);
        Equal("terminal", messagesPath + "/get/parameters", At(messages, "parameters"), knownGet["parameters"]);
        Check("terminal", messagesPath + "/responses/200/coverage", NativePendingFacts.FullResponseContract(Response(messages)));
        var response = Response(messages)?.DeepClone(); if (response is JsonObject obj) obj.Remove("headers");
        Equal("terminal", messagesPath + "/responses/200", response, At(knownGet, "responses", "200"));
        Equal("terminal", "/components/schemas/SessionMessagesResponse", Schemas("SessionMessagesResponse"), terminal["response"]);
        foreach (var definition in terminal["schemas"]!.AsObject())
            Equal("terminal", "/components/schemas/" + definition.Key, Schemas(definition.Key), definition.Value);

        const string promptPath = "/api/session/{sessionID}/prompt";
        var prompt = Operation(promptPath, "post");
        Common("prompt", promptPath, "post", "session.prompt", true);
        Check("prompt", promptPath + "/requestBody/required", True(At(prompt, "requestBody", "required")));
        Equal("prompt", promptPath + "/requestBody/schema", At(prompt, "requestBody", "content", "application/json", "schema"), JsonNode.Parse(NativeContinuationPlan.PromptSchema));
        Frame("prompt", promptPath, prompt, "Session.Inbox.User", false);
        Equal("prompt", "/components/schemas/Session.Inbox.UserPayload", Schemas("Session.Inbox.UserPayload"), JsonNode.Parse(NativeContinuationPlan.UserPayload));
        Equal("prompt", "/components/schemas/Session.Inbox.User", Schemas("Session.Inbox.User"), JsonNode.Parse(NativeContinuationPlan.InboxUser));
        const string receiptPath = "/api/session/{sessionID}/message/{messageID}";
        var receipt = Operation(receiptPath, "get");
        Check("receipt", receiptPath + "/get", receipt is JsonObject);
        Check("receipt", receiptPath + "/parameters", At(document, "paths", receiptPath, "parameters") is null);
        Check("receipt", receiptPath + "/operationId", Text(At(receipt, "operationId")) == "session.message.get");
        Check("receipt", receiptPath + "/requestBody", At(receipt, "requestBody") is null);
        var receiptParameters = JsonNode.Parse("""[{"name":"sessionID","in":"path","schema":{"$ref":"#/components/schemas/Session.ID"},"required":true},{"name":"messageID","in":"path","schema":{"$ref":"#/components/schemas/Session.Message.ID"},"required":true}]""");
        Equal("receipt", receiptPath + "/get/parameters", At(receipt, "parameters"), receiptParameters);
        Frame("receipt", receiptPath, receipt, "Session.Message.Info", false);

        var inboxDescription = At(Operation("/api/session/{sessionID}/inbox", "get"), "description");
        var messageDescription = At(messages, "description");
        var descriptions = new ExternalContractDescriptions(Text(inboxDescription), Text(messageDescription));
        var validDescriptions = (inboxDescription is null || descriptions.Inbox is not null) && (messageDescription is null || descriptions.Messages is not null);
        var boundedDescriptions = (descriptions.Inbox?.Length ?? 0) <= 4096 && (descriptions.Messages?.Length ?? 0) <= 4096;
        var complete = !overflow && validDescriptions && boundedDescriptions;
        return new(complete ? "Complete" : "Incomplete", overflow ? "MismatchLimitExceeded" : !boundedDescriptions ? "DescriptionLimitExceeded" :
            !validDescriptions ? "DescriptionTypeUnknown" : "Compared", version, ExternalContractProfileInspection.ProfileId, count, mismatches.ToArray(),
            boundedDescriptions ? descriptions : null) { NodeDetails = new(nodes.ToArray()) };

    }

    private static void CompareSetObject(string scope, string path, JsonNode? actual, JsonObject expected, Action<string, string, bool> check)
    {
        // Exact top-level keys and property definitions, with ONLY required-array order ignored.
        var matches = actual is JsonObject obj && obj.Count == 4 && obj.All(p => p.Key is "type" or "properties" or "required" or "additionalProperties") &&
            Text(obj["type"]) == "object" && False(obj["additionalProperties"]) &&
            Names(obj["required"], expected["required"]!.AsArray().Select(v => Text(v)!).ToArray()) &&
            JsonNode.DeepEquals(obj["properties"], expected["properties"]);
        check(scope, path, matches);
    }
    private static JsonObject Shape(string required, JsonObject properties) => new() { ["type"] = "object", ["properties"] = properties,
        ["required"] = new JsonArray(required.Split(',').Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()), ["additionalProperties"] = false };
    private static JsonObject Ref(string name) => new() { ["$ref"] = "#/components/schemas/" + name };
    private static JsonNode? At(JsonNode? root, params string[] path)
    { foreach (var key in path) { if (root is not JsonObject obj) return null; root = obj[key]; } return root; }
    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    private static bool True(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<bool>(out var flag) && flag;
    private static bool False(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<bool>(out var flag) && !flag;
    private static bool Names(JsonNode? value, params string[] names) => value is JsonArray array && array.Select(Text).Order().SequenceEqual(names.Order());
    private static bool Parameters(JsonNode? value, bool exact)
    {
        if (exact) return JsonNode.DeepEquals(value, JsonNode.Parse("""[{"name":"sessionID","in":"path","schema":{"$ref":"#/components/schemas/Session.ID"},"required":true}]"""));
        return value is JsonArray { Count: 1 } parameters && Text(At(parameters[0], "name")) == "sessionID" && Text(At(parameters[0], "in")) == "path" &&
            True(At(parameters[0], "required")) && (JsonNode.DeepEquals(At(parameters[0], "schema"), JsonNode.Parse("""{"type":"string"}""")) ||
                JsonNode.DeepEquals(At(parameters[0], "schema"), Ref("Session.ID")));
    }
}
