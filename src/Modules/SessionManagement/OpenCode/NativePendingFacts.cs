using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Deliberately narrow V2 list contract. No native content escapes this adapter, and
// an unfamiliar selection/pagination/schema is not an authoritative empty list.
internal static class NativePendingFacts
{
    private const int MaximumResponseBytes = 2 * 1024 * 1024;
    internal static async Task<ExternalSessionPendingSources> ReadAsync(HttpClient client, string session, CancellationToken token, string? sourceVersion = null)
    {
        JsonObject? specification;
        try { specification = await Get(client, "openapi.json", token); }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or FormatException)
        { return All("Unavailable", "SchemaUnavailable"); }
        return await ReadAsync(client, session, specification, token, NativeContractProfiles.Select(specification, sourceVersion));
    }
    internal static async Task<ExternalSessionPendingSources> ReadAsync(HttpClient client, string session, JsonObject? specification, CancellationToken token,
        NativeContractVariant variant = NativeContractVariant.Public)
    {
        var questions = await Read("form", "session.form.list", "Form.Info", "Retrieve pending forms for a session.");
        var permissions = await Read("permission", "session.permission.list", "Permission.Request", "Retrieve pending permission requests owned by a session.");
        var queued = variant == NativeContractVariant.Unknown ? new ExternalPendingSource("NotSupported", null, null, "InboxContract.ProfileNotSupported") :
            await Read("inbox", "session.inbox.list", "Session.Inbox.Info", NativeContractProfiles.Inbox(variant));
        return new(questions, permissions, queued);

        async Task<ExternalPendingSource> Read(string suffix, string operation, string schema, string description)
        {
            if (!Supported(specification, suffix, operation, schema, description))
                return new("NotSupported", null, null, suffix == "inbox" ? InboxUnsupportedCode(specification, description) : "ListContractNotSupported");
            try
            {
                var response = await Get(client, "api/session/" + Uri.EscapeDataString(session) + "/" + suffix, token);
                if (response is null) return new("NotSupported", null, null, "ListRouteNotSupported");
                if (!Keys(response, "data") || response["data"] is not JsonArray data || data.Any(item => !ValidItem(item, suffix, session)))
                    return new("Unknown", null, null, "ListCoverageUnknown");
                return new("Observed", data.Count != 0, DateTimeOffset.UtcNow, "Observed");
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
            { return new("Unknown", null, null, "ListCoverageUnknown"); }
            catch (Exception error) when (error is HttpRequestException or IOException)
            { return new("Unavailable", null, null, "ListUnavailable"); }
        }
    }
    private static ExternalSessionPendingSources All(string state, string code)
    {
        var value = new ExternalPendingSource(state, null, null, code); return new(value, value, value);
    }
    internal static bool Supported(JsonObject? document, string suffix, string operation, string item, string description)
    {
        try
        {
            if (Text(document?["openapi"]) != "3.1.0") return false;
            var get = document?["paths"]?["/api/session/{sessionID}/" + suffix]?["get"];
            if (document?["paths"]?["/api/session/{sessionID}/" + suffix]?["parameters"] is not null) return false;
            if (Text(get?["operationId"]) != operation || Text(get?["description"]) != description || get?["requestBody"] is not null ||
                get?["parameters"] is not JsonArray { Count: 1 } parameters || Text(parameters[0]?["name"]) != "sessionID" ||
                Text(parameters[0]?["in"]) != "path" || parameters[0]?["required"]?.GetValue<bool>() != true ||
                !(JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"type":"string"}""")) ||
                  JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"$ref":"#/components/schemas/Session.ID"}""")))) return false;
            var envelope = get?["responses"]?["200"]?["content"]?["application/json"]?["schema"];
            if (!FullResponseContract(get?["responses"]?["200"])) return false;
            if (Text(envelope?["type"]) != "object" || envelope?["additionalProperties"]?.GetValue<bool>() != false ||
                !Names(envelope?["required"], "data") || !Keys(envelope?["properties"], "data") ||
                !Keys(envelope, "type", "properties", "required", "additionalProperties")) return false;
            var data = envelope?["properties"]?["data"];
            if (!Keys(data, "type", "items") || Text(data?["type"]) != "array" ||
                !Keys(data?["items"], "$ref") || Text(data?["items"]?["$ref"]) != "#/components/schemas/" + item) return false;
            var schemas = document?["components"]?["schemas"];
            if (suffix == "form") return ObjectSchema(schemas?[item], "id,sessionID,title,fields", "id,sessionID,title,fields,metadata") &&
                Properties(schemas?[item], """{"id":{"$ref":"#/components/schemas/Form.ID"},"sessionID":{"type":"string"},"title":{"type":"string"},"metadata":{"$ref":"#/components/schemas/Form.Metadata"},"fields":{"$ref":"#/components/schemas/Form.Fields"}}""");
            if (suffix == "permission") return ObjectSchema(schemas?[item], "id,sessionID,action,resources", "id,sessionID,action,resources,save,metadata,source,message") &&
                Properties(schemas?[item], """{"id":{"$ref":"#/components/schemas/Permission.ID"},"sessionID":{"$ref":"#/components/schemas/Session.ID"},"action":{"type":"string"},"resources":{"type":"array","items":{"type":"string"}},"save":{"type":"array","items":{"type":"string"}},"metadata":{"type":"object"},"source":{"$ref":"#/components/schemas/Permission.Source"},"message":{"type":"string"}}""");
            var variants = new[] { "User", "Synthetic", "Compaction", "Move" };
            if (!Keys(schemas?[item], "anyOf") || schemas?[item]?["anyOf"] is not JsonArray { Count: 4 } alternatives ||
                alternatives.Any(value => !Keys(value, "$ref")) ||
                !alternatives.Select(value => Text(value?["$ref"])).Order().SequenceEqual(variants.Select(value => "#/components/schemas/Session.Inbox." + value).Order())) return false;
            if (!Names(schemas?["Session.Inbox.Delivery"]?["enum"], "steer", "queue") || Text(schemas?["Session.Inbox.Delivery"]?["type"]) != "string") return false;
            return variants.All(variant =>
            {
                var shape = schemas?["Session.Inbox." + variant];
                return ObjectSchema(shape, "id,sessionID,time,type,payload,delivery", "id,sessionID,time,type,payload,delivery") &&
                    Names(shape?["properties"]?["type"]?["enum"], variant.ToLowerInvariant()) &&
                    Text(shape?["properties"]?["type"]?["type"]) == "string" &&
                    Keys(shape?["properties"]?["type"], "type", "enum") &&
                    Keys(shape?["properties"]?["id"], "$ref") && Keys(shape?["properties"]?["sessionID"], "$ref") &&
                    Keys(shape?["properties"]?["payload"], "$ref") && Keys(shape?["properties"]?["delivery"], "$ref") &&
                    Text(shape?["properties"]?["id"]?["$ref"]) == "#/components/schemas/Session.Message.ID" &&
                    Text(shape?["properties"]?["sessionID"]?["$ref"]) == "#/components/schemas/Session.ID" &&
                    Text(shape?["properties"]?["payload"]?["$ref"]) == "#/components/schemas/Session.Inbox." + variant + "Payload" &&
                    JsonNode.DeepEquals(shape?["properties"]?["time"], JsonNode.Parse("""{"type":"object","properties":{"created":{"type":"number"}},"required":["created"],"additionalProperties":false}""")) &&
                    Text(shape?["properties"]?["delivery"]?["$ref"]) == "#/components/schemas/Session.Inbox.Delivery";
            });
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return false; }
    }
    private static bool Properties(JsonNode? shape, string expected) => JsonNode.DeepEquals(shape?["properties"], JsonNode.Parse(expected));

    // Diagnostics run ONLY after Supported has refused. No observed values, unknown keys or
    // schema-derived expectations escape; the original recognition predicate remains authoritative.
    private static string InboxUnsupportedCode(JsonObject? document, string description)
    {
        try
        {
            if (Text(document?["openapi"]) != "3.1.0") return "InboxContract.OpenApiVersion";
            var path = document?["paths"]?["/api/session/{sessionID}/inbox"]; var get = path?["get"];
            if (get is not JsonObject) return "InboxContract.MissingGet";
            if (path?["parameters"] is not null) return "InboxContract.PathParameters";
            if (Text(get["operationId"]) != "session.inbox.list") return "InboxContract.Operation";
            if (Text(get["description"]) != description) return "InboxContract.Description";
            if (get["requestBody"] is not null) return "InboxContract.RequestBody";
            if (get["parameters"] is not JsonArray { Count: 1 } parameters || Text(parameters[0]?["name"]) != "sessionID" ||
                Text(parameters[0]?["in"]) != "path" || parameters[0]?["required"]?.GetValue<bool>() != true ||
                !(JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"type":"string"}""")) ||
                  JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"$ref":"#/components/schemas/Session.ID"}"""))))
                return "InboxContract.Parameters";
            if (!FullResponseContract(get["responses"]?["200"])) return "InboxContract.ResponseCoverage";
            var expectedEnvelope = JsonNode.Parse("""{"type":"object","properties":{"data":{"type":"array","items":{"$ref":"#/components/schemas/Session.Inbox.Info"}}},"required":["data"],"additionalProperties":false}""");
            if (!JsonNode.DeepEquals(get["responses"]?["200"]?["content"]?["application/json"]?["schema"], expectedEnvelope))
                return "InboxContract.ResponseEnvelope";
            var schemas = document?["components"]?["schemas"];
            var variants = new[] { "User", "Synthetic", "Compaction", "Move" };
            var info = schemas?["Session.Inbox.Info"];
            if (!Keys(info, "anyOf") || info?["anyOf"] is not JsonArray { Count: 4 } alternatives ||
                alternatives.Any(value => !Keys(value, "$ref")) ||
                !alternatives.Select(value => Text(value?["$ref"])).Order().SequenceEqual(variants.Select(value => "#/components/schemas/Session.Inbox." + value).Order()))
                return "InboxSchema.Variants";
            if (!Names(schemas?["Session.Inbox.Delivery"]?["enum"], "steer", "queue") || Text(schemas?["Session.Inbox.Delivery"]?["type"]) != "string")
                return "InboxSchema.Delivery";
            foreach (var variant in variants)
            {
                var shape = schemas?["Session.Inbox." + variant];
                if (!ObjectSchema(shape, "id,sessionID,time,type,payload,delivery", "id,sessionID,time,type,payload,delivery"))
                    return "InboxSchema." + variant + ".Shape";
                var expected = JsonNode.Parse("""{"id":{"$ref":"#/components/schemas/Session.Message.ID"},"sessionID":{"$ref":"#/components/schemas/Session.ID"},"time":{"type":"object","properties":{"created":{"type":"number"}},"required":["created"],"additionalProperties":false},"type":{"type":"string","enum":["__kind__"]},"payload":{"$ref":"#/components/schemas/Session.Inbox.__variant__Payload"},"delivery":{"$ref":"#/components/schemas/Session.Inbox.Delivery"}}""".Replace("__variant__", variant, StringComparison.Ordinal).Replace("__kind__", variant.ToLowerInvariant(), StringComparison.Ordinal))!.AsObject();
                foreach (var field in expected)
                    if (!JsonNode.DeepEquals(shape?["properties"]?[field.Key], field.Value)) return "InboxSchema." + variant + "." + field.Key;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return "InboxContract.MalformedShape"; }
        return "ListContractNotSupported";
    }
    private static bool ObjectSchema(JsonNode? shape, string required, string properties) =>
        shape is JsonObject && Text(shape["type"]) == "object" && shape["additionalProperties"]?.GetValue<bool>() == false &&
        Names(shape["required"], required.Split(',')) && Keys(shape["properties"], properties.Split(',')) &&
        // The entire recognized object shape must be explicit, not filtered by a new union/selection wrapper.
        Keys(shape, "type", "properties", "required", "additionalProperties");

    internal static bool ValidItem(JsonNode? item, string suffix, string session)
    {
        if (item is not JsonObject row || string.IsNullOrWhiteSpace(Text(row["id"])) || Text(row["sessionID"]) != session) return false;
        if (suffix == "form") return Allowed(row, "id,sessionID,title,fields,metadata") && Text(row["title"]) is not null && row["fields"] is JsonArray;
        if (suffix == "permission") return Allowed(row, "id,sessionID,action,resources,save,metadata,source,message") && Text(row["action"]) is not null && row["resources"] is JsonArray resources && resources.All(value => Text(value) is not null);
        return Keys(row, "id", "sessionID", "time", "type", "payload", "delivery") &&
            Text(row["type"]) is "user" or "synthetic" or "compaction" or "move" && Text(row["delivery"]) is "steer" or "queue" &&
            row["payload"] is JsonObject && row["time"] is JsonObject time && Keys(time, "created") &&
            time["created"] is JsonValue created && created.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0;
    }
    private static bool Allowed(JsonObject row, string keys) => row.All(pair => keys.Split(',').Contains(pair.Key, StringComparer.Ordinal));
    private static bool Keys(JsonNode? value, params string[] names) => value is JsonObject obj && obj.Select(pair => pair.Key).Order().SequenceEqual(names.Order());
    private static bool Names(JsonNode? value, params string[] names) => value is JsonArray array && array.Select(Text).Order().SequenceEqual(names.Order());
    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    internal static bool FullIdentityContract(JsonObject? document)
    {
        try
        {
            var path = document?["paths"]?["/api/session/{sessionID}"]; var get = path?["get"];
            if (Text(document?["openapi"]) != "3.1.0" || Text(get?["operationId"]) != "session.get" ||
                path?["parameters"] is not null || get?["requestBody"] is not null ||
                get?["parameters"] is not JsonArray { Count: 1 } parameters || Text(parameters[0]?["name"]) != "sessionID" ||
                Text(parameters[0]?["in"]) != "path" || parameters[0]?["required"]?.GetValue<bool>() != true ||
                !(JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"type":"string"}""")) ||
                  JsonNode.DeepEquals(parameters[0]?["schema"], JsonNode.Parse("""{"$ref":"#/components/schemas/Session.ID"}"""))) ||
                !FullResponseContract(get?["responses"]?["200"])) return false;
            // Fixed public V2 identity profile, including its finite reference closure.
            // A familiar $ref NAME is not proof that its definition still includes safety fields.
            var expected = JsonNode.Parse(KnownIdentityDefinitions)!.AsObject();
            if (document?["components"]?["schemas"] is not JsonObject schemas ||
                expected.Any(definition => !JsonNode.DeepEquals(schemas[definition.Key], definition.Value))) return false;
            var envelope = get?["responses"]?["200"]?["content"]?["application/json"]?["schema"];
            return Keys(envelope, "type", "properties", "required", "additionalProperties") &&
                Text(envelope?["type"]) == "object" && envelope?["additionalProperties"]?.GetValue<bool>() == false &&
                Names(envelope?["required"], "data") && Keys(envelope?["properties"], "data") &&
                Keys(envelope?["properties"]?["data"], "$ref") &&
                Text(envelope?["properties"]?["data"]?["$ref"]) == "#/components/schemas/Session.Info";
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return false; }
    }

    // Normative public /docs/openapi.json captured2026-12-21 (SHA256458DA206...D1C04).
    // Explicit twenty-definition Session.Info closure, not an OpenAPI resolver or a server-derived oracle.
    internal const string KnownIdentityDefinitions = """
    {
      "Session.Info":{"type":"object","properties":{
        "id":{"$ref":"#/components/schemas/Session.ID"},"parentID":{"$ref":"#/components/schemas/Session.ID"},
        "fork":{"type":"object","properties":{"sessionID":{"$ref":"#/components/schemas/Session.ID"},"boundary":{"$ref":"#/components/schemas/Session.ForkBoundary"}},"required":["sessionID","boundary"],"additionalProperties":false},
        "projectID":{"$ref":"#/components/schemas/Project.ID"},"agent":{"$ref":"#/components/schemas/Agent.ID"},"model":{"$ref":"#/components/schemas/Model.Ref"},
        "cost":{"$ref":"#/components/schemas/Money.USD"},"tokens":{"$ref":"#/components/schemas/TokenUsage.Info"},"outcome":{"type":"string","enum":["succeeded","failed","interrupted"]},
        "time":{"type":"object","properties":{"created":{"type":"number"},"updated":{"type":"number"},"busy":{"type":"number"},"idle":{"type":"number"},"viewed":{"type":"number"},"archived":{"type":"number"}},"required":["created","updated"],"additionalProperties":false},
        "title":{"type":"string"},"subpath":{"$ref":"#/components/schemas/RelativePath"},"metadata":{"$ref":"#/components/schemas/Session.Metadata"},
        "permissions":{"$ref":"#/components/schemas/Permission.Ruleset"},"revert":{"$ref":"#/components/schemas/Session.Revert"},"location":{"$ref":"#/components/schemas/Location.PublicRef"}},
        "required":["id","projectID","cost","tokens","time","location"],"additionalProperties":false},
      "Session.ID":{"type":"string","pattern":"^ses"},
      "Session.ForkBoundary":{"anyOf":[{"type":"object","properties":{"type":{"type":"string","enum":["before"]},"messageID":{"$ref":"#/components/schemas/Session.Message.ID"}},"required":["type","messageID"],"additionalProperties":false},{"type":"object","properties":{"type":{"type":"string","enum":["through"]},"messageID":{"$ref":"#/components/schemas/Session.Message.ID"}},"required":["type","messageID"],"additionalProperties":false}]},
      "Project.ID":{"type":"string"},"Agent.ID":{"type":"string"},
      "Model.Ref":{"type":"object","properties":{"id":{"type":"string"},"providerID":{"$ref":"#/components/schemas/Provider.ID"},"variant":{"type":"string"}},"required":["id","providerID"],"additionalProperties":false},
      "Money.USD":{"type":"number"},
      "TokenUsage.Info":{"type":"object","properties":{"input":{"type":"number"},"output":{"type":"number"},"reasoning":{"type":"number"},"cache":{"type":"object","properties":{"read":{"type":"number"},"write":{"type":"number"}},"required":["read","write"],"additionalProperties":false}},"required":["input","output","reasoning","cache"],"additionalProperties":false},
      "RelativePath":{"type":"string"},"Session.Metadata":{"type":"object"},
      "Permission.Ruleset":{"type":"array","items":{"$ref":"#/components/schemas/Permission.Rule"}},
      "Session.Revert":{"type":"object","properties":{"messageID":{"$ref":"#/components/schemas/Session.Message.ID"},"partID":{"type":"string"},"snapshot":{"$ref":"#/components/schemas/Snapshot.ID"},"files":{"type":"array","items":{"$ref":"#/components/schemas/FileDiff.Info"}}},"required":["messageID"],"additionalProperties":false},
      "Location.PublicRef":{"type":"object","properties":{"directory":{"$ref":"#/components/schemas/AbsolutePath"}},"required":["directory"],"additionalProperties":false},
      "Session.Message.ID":{"type":"string","pattern":"^msg_"},"Provider.ID":{"type":"string"},
      "Permission.Rule":{"type":"object","properties":{"action":{"type":"string"},"resource":{"type":"string"},"effect":{"$ref":"#/components/schemas/Permission.Effect"}},"required":["action","resource","effect"],"additionalProperties":false},
      "Snapshot.ID":{"type":"string"},
      "FileDiff.Info":{"type":"object","properties":{"file":{"type":"string"},"patch":{"type":"string"},"additions":{"type":"integer","minimum":0,"maximum":9007199254740991},"deletions":{"type":"integer","minimum":0,"maximum":9007199254740991},"status":{"type":"string","enum":["added","deleted","modified"]},"more":{"type":"boolean","enum":[true]}},"required":["file","patch","additions","deletions","status"],"additionalProperties":false},
      "AbsolutePath":{"type":"string"},"Permission.Effect":{"type":"string","enum":["allow","deny","ask"]}
    }
    """;

    internal static bool ValidIdentity(JsonObject value)
    {
        if (!ObjectValue(value, "id,projectID,cost,tokens,time,location", "id,parentID,fork,projectID,agent,model,cost,tokens,outcome,time,title,subpath,metadata,permissions,revert,location")) return false;
        foreach (var field in value)
        {
            var valid = field.Key switch
            {
                "id" or "parentID" => SessionId(field.Value),
                "projectID" or "agent" or "title" or "subpath" => Text(field.Value) is not null,
                "cost" => Number(field.Value),
                "outcome" => Text(field.Value) is "succeeded" or "failed" or "interrupted",
                "time" => ObjectValue(field.Value, "created,updated", "created,updated,busy,idle,viewed,archived") && field.Value!.AsObject().All(pair => Number(pair.Value)),
                "location" => ObjectValue(field.Value, "directory", "directory") && Text(field.Value?["directory"]) is not null,
                "metadata" => Metadata(field.Value),
                "tokens" => ObjectValue(field.Value, "input,output,reasoning,cache", "input,output,reasoning,cache") &&
                    Number(field.Value?["input"]) && Number(field.Value?["output"]) && Number(field.Value?["reasoning"]) &&
                    ObjectValue(field.Value?["cache"], "read,write", "read,write") && Number(field.Value?["cache"]?["read"]) && Number(field.Value?["cache"]?["write"]),
                "model" => ObjectValue(field.Value, "id,providerID", "id,providerID,variant") && field.Value!.AsObject().All(pair => Text(pair.Value) is not null),
                "permissions" => field.Value is JsonArray rules && rules.All(rule => ObjectValue(rule, "action,resource,effect", "action,resource,effect") &&
                    Text(rule?["action"]) is not null && Text(rule?["resource"]) is not null && Text(rule?["effect"]) is "allow" or "deny" or "ask"),
                "fork" => ObjectValue(field.Value, "sessionID,boundary", "sessionID,boundary") && SessionId(field.Value?["sessionID"]) &&
                    ObjectValue(field.Value?["boundary"], "type,messageID", "type,messageID") && Text(field.Value?["boundary"]?["type"]) is "before" or "through" && MessageId(field.Value?["boundary"]?["messageID"]),
                "revert" => Revert(field.Value),
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }
    private static bool ObjectValue(JsonNode? value, string required, string allowed) => value is JsonObject obj &&
        required.Split(',').All(obj.ContainsKey) && obj.All(pair => allowed.Split(',').Contains(pair.Key, StringComparer.Ordinal));
    private static bool Number(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<double>(out var number) && double.IsFinite(number);
    private static bool SessionId(JsonNode? value) => Text(value)?.StartsWith("ses", StringComparison.Ordinal) == true;
    private static bool MessageId(JsonNode? value) => Text(value)?.StartsWith("msg_", StringComparison.Ordinal) == true;
    private static bool Metadata(JsonNode? value)
    {
        if (value is not JsonObject metadata) return false;
        // Metadata is an unrestricted object in V2. Only interpreted provenance keys need typed values.
        foreach (var (owner, key) in new[] { ("ainbox", "createdBy"), ("todograph", "purpose") })
            if (metadata.ContainsKey(owner) && (metadata[owner] is not JsonObject entry || entry.ContainsKey(key) && Text(entry[key]) is null)) return false;
        return true;
    }
    private static bool Revert(JsonNode? value) => ObjectValue(value, "messageID", "messageID,partID,snapshot,files") && MessageId(value?["messageID"]) &&
        value!.AsObject().All(pair => pair.Key switch
        {
            "messageID" => true, "partID" or "snapshot" => Text(pair.Value) is not null,
            "files" => pair.Value is JsonArray files && files.All(file => ObjectValue(file, "file,patch,additions,deletions,status", "file,patch,additions,deletions,status,more") &&
                Text(file?["file"]) is not null && Text(file?["patch"]) is not null && Count(file?["additions"]) && Count(file?["deletions"]) &&
                Text(file?["status"]) is "added" or "deleted" or "modified" && (!file!.AsObject().ContainsKey("more") || file["more"] is JsonValue more && more.TryGetValue<bool>(out var enabled) && enabled)),
            _ => false
        });
    private static bool Count(JsonNode? value) => Number(value) && value!.GetValue<double>() is var number && number >= 0 && number <= 9007199254740991 && Math.Truncate(number) == number;
    private static bool CoverageHeader(string name) => CoverageHeaders.Contains(name.StartsWith("X-", StringComparison.OrdinalIgnoreCase) ? name[2..] : name);
    internal static bool FullResponseContract(JsonNode? response)
    {
        if (response is not JsonObject) return false;
        if (response["headers"] is null) return true;
        return response["headers"] is JsonObject headers && headers.All(header =>
            !CoverageHeader(header.Key) && !header.Key.Equals("Link", StringComparison.OrdinalIgnoreCase));
    }
    // Shared only by this new observation path (lists, schema, before/after identity).
    // Never use a successful partial frame as evidence that optional safety metadata is absent.
    internal static async Task<JsonObject?> Get(HttpClient client, string path, CancellationToken token, bool requireJson = false)
    {
        using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented) return null;
        response.EnsureSuccessStatusCode();
        return await ReadResponse(response, token, requireJson);
    }
    internal static async Task<JsonObject> ReadResponse(HttpResponseMessage response, CancellationToken token, bool requireJson = true)
    {
        if (response.StatusCode != HttpStatusCode.OK || !FullCoverage(response)) throw new JsonException("NativeCoverageUnknown");
        if (requireJson && response.Content.Headers.ContentType?.MediaType != "application/json") throw new JsonException("NativeContentTypeUnknown");
        if (response.Content.Headers.ContentLength > MaximumResponseBytes) throw new IOException("Native observation exceeds its read bound.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream(); var bytes = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(bytes, token)) != 0)
        {
            if (buffer.Length + read > MaximumResponseBytes) throw new IOException("Native observation exceeds its read bound.");
            buffer.Write(bytes, 0, read);
        }
        // Reject ambiguous properties during parsing, before lazy JsonObject initialization
        // can throw ArgumentException containing a provider-controlled key.
        return JsonNode.Parse(buffer.ToArray(), documentOptions: new() { MaxDepth = 64, AllowDuplicateProperties = false }) as JsonObject ?? throw new JsonException("Native response is not an object.");
    }

    private static readonly HashSet<string> CoverageHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Range", "Cursor", "Next-Cursor", "Previous-Cursor", "Continuation", "Continuation-Token", "Next-Token",
        "Page", "Next-Page", "Previous-Page", "Page-Size", "Page-Count", "Total", "Total-Count", "Total-Pages",
        "Has-More", "Pagination", "Offset", "Limit", "MS-Continuation"
    };
    private static bool FullCoverage(HttpResponseMessage response)
    {
        // NonValidated preserves even malformed coverage headers instead of silently discarding them.
        // Other normal/extension headers do not affect the documented unpaginated contract.
        foreach (var header in response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated))
        {
            if (CoverageHeader(header.Key)) return false;
            if (!header.Key.Equals("Link", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var value in header.Value)
            foreach (var link in value.Split(','))
            {
                var text = link.Trim(); var end = text.IndexOf('>');
                if (!text.StartsWith('<') || end < 2 || text.IndexOf('<', 1) >= 0 || text.IndexOf('>', end + 1) >= 0) return false;
                var tail = text[(end + 1)..].Trim();
                if (!tail.StartsWith(';')) return false;
                var relationSeen = false;
                foreach (var parameter in tail[1..].Split(';'))
                {
                    if (!NameValueHeaderValue.TryParse(parameter.Trim(), out var parsed) || parsed.Value is null) return false;
                    if (!parsed.Name.Equals("rel", StringComparison.OrdinalIgnoreCase)) continue;
                    if (relationSeen || parsed.Value.Contains('\\')) return false;
                    relationSeen = true;
                    var relations = parsed.Value.Trim('"').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (relations.Length == 0 || relations.Any(relation => relation.Equals("next", StringComparison.OrdinalIgnoreCase) ||
                        relation.Equals("prev", StringComparison.OrdinalIgnoreCase) || relation.Equals("previous", StringComparison.OrdinalIgnoreCase) ||
                        relation.Equals("first", StringComparison.OrdinalIgnoreCase) || relation.Equals("last", StringComparison.OrdinalIgnoreCase))) return false;
                }
                if (!relationSeen) return false;
            }
        }
        return true;
    }
}
