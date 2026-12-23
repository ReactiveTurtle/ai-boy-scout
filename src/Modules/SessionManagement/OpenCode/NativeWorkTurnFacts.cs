using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Fixed public V2 newest-prefix profile. This is not a schema engine, admission or a send precondition.
internal static partial class NativeWorkTurnFacts
{
    internal static async Task<ExternalSessionWorkTurnSources> ReadAsync(HttpClient client, string session, CancellationToken token, string? sourceVersion = null)
    {
        JsonObject? schema;
        try { schema = await NativePendingFacts.Get(client, "openapi.json", token, requireJson: true); }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or FormatException)
        {
            var source = ExternalPendingSource.Unavailable("SchemaUnavailable");
            return new(new(source, source, source), ExternalTerminalBoundary.Unknown("SchemaUnavailable"));
        }
        return await ReadAsync(client, session, schema, token, NativeContractProfiles.Select(schema, sourceVersion));
    }
    internal static async Task<ExternalSessionWorkTurnSources> ReadAsync(HttpClient client, string session, JsonObject? schema, CancellationToken token,
        NativeContractVariant variant = NativeContractVariant.Public)
    {
        var supported = Supported(schema, variant);
        var unsupported = supported ? null : ExternalTerminalBoundary.NotSupported() with { Code = UnsupportedCode(schema, variant) };
        var before = supported ? await Prefix() : (null, unsupported!);
        var sources = await NativePendingFacts.ReadAsync(client, session, schema, token, variant);
        var after = supported ? await Prefix() : (null, unsupported!);
        var boundary = after.Item2;
        if (supported && (before.Item1 is null || after.Item1 is null))
            boundary = before.Item1 is null ? before.Item2 : after.Item2;
        else if (supported && !JsonNode.DeepEquals(before.Item1, after.Item1))
            boundary = ExternalTerminalBoundary.Unknown("LatestBoundaryChanged");
        return new(sources, boundary);

        async Task<(JsonObject?, ExternalTerminalBoundary)> Prefix()
        {
            try
            {
                // This known PAGINATED endpoint needs only the unfiltered newest first page.
                // Never follow a cursor or search backwards for an older terminal message.
                var frame = await NativePendingFacts.Get(client, "api/session/" + Uri.EscapeDataString(session) + "/message?limit=2&order=desc", token, requireJson: true);
                return (frame, Observe(frame, variant));
            }
            catch (Exception error) when (error is HttpRequestException or IOException)
            { return (null, ExternalTerminalBoundary.Unknown("TerminalUnavailable")); }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
            { return (null, ExternalTerminalBoundary.Unknown("TerminalCoverageUnknown")); }
        }
    }
    internal static bool Supported(JsonObject? document, NativeContractVariant variant = NativeContractVariant.Public)
    {
        try
        {
            if (variant == NativeContractVariant.Unknown || Text(document?["openapi"]) != "3.1.0") return false;
            var profile = NativeContractProfiles.Terminal(variant);
            var path = document?["paths"]?["/api/session/{sessionID}/message"];
            var get = path?["get"];
            var expected = profile["get"]!;
            if (path?["parameters"] is not null || get?["requestBody"] is not null ||
                Text(get?["operationId"]) != Text(expected["operationId"]) || Text(get?["description"]) != Text(expected["description"]) ||
                !JsonNode.DeepEquals(get?["parameters"], expected["parameters"]) ||
                !NativePendingFacts.FullResponseContract(get?["responses"]?["200"])) return false;
            var response = get?["responses"]?["200"]?.DeepClone();
            response?.AsObject().Remove("headers");
            if (!JsonNode.DeepEquals(response, expected["responses"]?["200"])) return false;
            if (!JsonNode.DeepEquals(document?["components"]?["schemas"]?["SessionMessagesResponse"], profile["response"])) return false;
            return profile["schemas"]!.AsObject().All(entry => JsonNode.DeepEquals(document?["components"]?["schemas"]?[entry.Key], entry.Value));
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return false; }
    }
    // Called only for an already-refused profile. Names below come from the fixed
    // normative profile, never from provider-controlled keys/values or response bodies.
    private static string UnsupportedCode(JsonObject? document, NativeContractVariant variant)
    {
        try
        {
            if (variant == NativeContractVariant.Unknown) return "TerminalContract.ProfileNotSupported";
            var profile = NativeContractProfiles.Terminal(variant);
            if (Text(document?["openapi"]) != "3.1.0") return "TerminalContract.OpenApiVersion";
            var path = document?["paths"]?["/api/session/{sessionID}/message"]; var get = path?["get"];
            var expected = profile["get"]!;
            if (get is not JsonObject) return "TerminalContract.MissingGet";
            if (path?["parameters"] is not null) return "TerminalContract.PathParameters";
            if (get["requestBody"] is not null) return "TerminalContract.RequestBody";
            if (Text(get["operationId"]) != Text(expected["operationId"])) return "TerminalContract.Operation";
            if (Text(get["description"]) != Text(expected["description"])) return "TerminalContract.Description";
            if (!JsonNode.DeepEquals(get["parameters"], expected["parameters"])) return "TerminalContract.Parameters";
            if (!NativePendingFacts.FullResponseContract(get["responses"]?["200"])) return "TerminalContract.ResponseCoverage";
            var response = get["responses"]?["200"]?.DeepClone(); response?.AsObject().Remove("headers");
            if (!JsonNode.DeepEquals(response, expected["responses"]?["200"])) return "TerminalContract.Response";
            if (!JsonNode.DeepEquals(document?["components"]?["schemas"]?["SessionMessagesResponse"], profile["response"]))
                return "TerminalContract.ResponseEnvelope";
            foreach (var definition in profile["schemas"]!.AsObject())
            {
                var actual = document?["components"]?["schemas"]?[definition.Key];
                if (JsonNode.DeepEquals(actual, definition.Value)) continue;
                var code = "TerminalSchema." + definition.Key;
                if (actual is not JsonObject) return code + ".MissingOrInvalid";
                // Identify a known property without reflecting any new provider-defined key.
                if (definition.Value?["properties"] is JsonObject properties && actual["properties"] is JsonObject actualProperties)
                {
                    foreach (var field in properties)
                        if (!JsonNode.DeepEquals(actualProperties[field.Key], field.Value)) return code + "." + field.Key;
                    if (actualProperties.Count != properties.Count) return code + ".Properties";
                }
                return code + ".Shape";
            }
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return "TerminalContract.MalformedShape"; }
        return "TerminalContractNotSupported";
    }
    private static ExternalTerminalBoundary Observe(JsonObject? frame, NativeContractVariant variant)
    {
        ExternalTerminalBoundary Unknown(string code) => ExternalTerminalBoundary.Unknown(code);
        if (!Object(frame, "data,cursor", "data,cursor") || frame!["data"] is not JsonArray { Count: 2 } data ||
            !Object(frame["cursor"], "", "previous,next") || frame["cursor"]!.AsObject().Any(pair => pair.Value is not null && Text(pair.Value) is null))
            return Unknown("LatestPrefixUnknown");
        // The known first-page selection establishes the newest boundary. Body cursors to older history are allowed.
        var idle = data[0]; var assistant = data[1];
        if (!Object(idle, "id,time,type,outcome", "id,time,type,outcome,metadata,error") || Text(idle?["type"]) != "idle" ||
            !Id(idle?["id"]) || !Time(idle?["time"], "created", "created") || !OptionalObject(idle!, "metadata") ||
            idle!.AsObject().ContainsKey("error") && !Error(idle["error"]) || Text(idle["outcome"]) is not ("succeeded" or "failed" or "interrupted"))
            return Unknown("LatestIdleUnknown");
        if (!Assistant(assistant, variant) || Text(idle["id"]) == Text(assistant?["id"])) return Unknown("PrecedingAssistantUnknown");
        var idleObject = idle!.AsObject(); var assistantObject = assistant!.AsObject();
        var completed = Number(assistant?["time"]?["completed"]);
        var created = Number(idle["time"]?["created"]);
        var state = "Observed"; var code = "Observed";
        if (completed is null || completed < Number(assistant?["time"]?["created"]) || created < completed ||
            Text(assistantObject["finish"]) != "stop" || idleObject.ContainsKey("error") || assistantObject.ContainsKey("error") ||
            assistantObject.ContainsKey("retry") || !FinishedContent(assistantObject["content"]!.AsArray()))
        { state = "Unknown"; code = "TerminalCompletionUnknown"; }
        if (Text(idle["outcome"]) != "succeeded") { state = "Unknown"; code = "TerminalNotSuccessful"; }
        return new(state, code, Text(idle["id"]), created, Text(idle["outcome"]), Text(assistant?["id"]), completed,
            Text(assistant?["finish"]), DateTimeOffset.UtcNow);
    }
    private static bool Assistant(JsonNode? value, NativeContractVariant variant)
    {
        if (!Object(value, "id,time,type,agent,model,content", variant == NativeContractVariant.OpenCode227 ?
                "id,metadata,time,type,agent,model,content,snapshot,finish,rawFinish,native,cost,tokens,error,retry" :
                "id,metadata,time,type,agent,model,credentialID,content,snapshot,finish,rawFinish,native,cost,tokens,error,retry") ||
            !Id(value?["id"]) || Text(value?["type"]) != "assistant" || Text(value?["agent"]) is null ||
            !Time(value?["time"], "created", variant == NativeContractVariant.OpenCode227 ? "created,streamed,completed" : "created,firstToken,streamed,completed") || !Model(value?["model"]) ||
            value?["content"] is not JsonArray content || !content.All(item => Content(item, variant))) return false;
        foreach (var pair in value!.AsObject())
        {
            var valid = pair.Key switch
            {
                "id" or "time" or "type" or "agent" or "model" or "content" => true,
                "metadata" or "native" => pair.Value is JsonObject,
                "credentialID" or "rawFinish" => Text(pair.Value) is not null,
                "cost" => Number(pair.Value) is not null,
                "finish" => Text(pair.Value) is "stop" or "length" or "tool-calls" or "content-filter" or "error" or "unknown",
                "tokens" => Object(pair.Value, "input,output,reasoning,cache", "input,output,reasoning,cache") &&
                    Number(pair.Value?["input"]) is not null && Number(pair.Value?["output"]) is not null && Number(pair.Value?["reasoning"]) is not null &&
                    Object(pair.Value?["cache"], "read,write", "read,write") && pair.Value!["cache"]!.AsObject().All(p => Number(p.Value) is not null),
                "snapshot" => Object(pair.Value, "", "start,end,files") && pair.Value!.AsObject().All(p => p.Key == "files" ? p.Value is JsonArray files && files.All(v => Text(v) is not null) : Text(p.Value) is not null),
                "error" => Error(pair.Value),
                "retry" => Object(pair.Value, "attempt,at,error", "attempt,at,error") && Integer(pair.Value?["attempt"], 1, 9007199254740991) && Number(pair.Value?["at"]) is not null && Error(pair.Value?["error"]),
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }
    private static bool Content(JsonNode? value, NativeContractVariant variant)
    {
        if (Text(value?["type"]) is "text" or "reasoning")
            return Object(value, "type,text", Text(value?["type"]) == "text" ? "type,text,native" : "type,text,native,time") &&
                Text(value?["text"]) is not null && OptionalObject(value!, "native") &&
                (!value!.AsObject().ContainsKey("time") || Time(value["time"], "created", "created,completed"));
        if (Text(value?["type"]) != "tool" || !Object(value, "type,id,name,state,time", "type,id,name,state,time,executed,native") ||
            Text(value?["id"]) is null || Text(value?["name"]) is null || !Time(value?["time"], "created", "created,ran,completed") ||
            !OptionalObject(value!, "native") || value!.AsObject().ContainsKey("executed") && !(value["executed"] is JsonValue flag && flag.TryGetValue<bool>(out _))) return false;
        var state = value["state"]; var status = Text(state?["status"]);
        return status switch
        {
            "streaming" => Object(state, "status,input", "status,input") && Text(state?["input"]) is not null,
            "running" => Object(state, "status,input,metadata", variant == NativeContractVariant.OpenCode227 ? "status,input,metadata" : "status,input,metadata,data") && state?["input"] is JsonObject && state?["metadata"] is JsonObject,
            "completed" => Object(state, "status,input,content", "status,input,content,metadata") && state?["input"] is JsonObject && OptionalObject(state!, "metadata") && ToolContent(state?["content"]),
            "error" => Object(state, "status,input,error", "status,input,error,content,metadata") && state?["input"] is JsonObject && Error(state?["error"]) && OptionalObject(state!, "metadata") &&
                (!state!.AsObject().ContainsKey("content") || ToolContent(state["content"])),
            _ => false
        };
    }
    private static bool FinishedContent(JsonArray content) => content.All(value => Text(value?["type"]) != "tool" ||
        Text(value?["state"]?["status"]) == "completed" && Number(value?["time"]?["completed"]) is not null);
    private static bool ToolContent(JsonNode? value) => value is JsonArray { Count: > 0 } content && content.All(item => Text(item?["type"]) switch
    {
        "text" => Object(item, "type,text", "type,text") && Text(item?["text"]) is not null,
        "file" => Object(item, "type,uri,mime", "type,uri,mime,name") && Text(item?["uri"]) is not null && Text(item?["mime"]) is not null &&
            (!item!.AsObject().ContainsKey("name") || item["name"] is null || Text(item["name"]) is not null),
        _ => false
    });
    private static bool Model(JsonNode? value) => Object(value, "id,providerID", "id,providerID,variant") && value!.AsObject().All(pair => Text(pair.Value) is not null);
    private static bool Error(JsonNode? value) => Object(value, "type,message", "type,message,status,response,retryAfterMs") &&
        Text(value?["type"]) is not null && Text(value?["message"]) is not null &&
        (!value!.AsObject().ContainsKey("status") || Integer(value["status"], 100, 599)) &&
        (!value.AsObject().ContainsKey("retryAfterMs") || Integer(value["retryAfterMs"], 0, 9007199254740991)) &&
        (!value.AsObject().ContainsKey("response") || Object(value["response"], "body", "body") && Text(value["response"]?["body"]) is not null);
    private static bool OptionalObject(JsonNode value, string key) => !value.AsObject().ContainsKey(key) || value[key] is JsonObject;
    private static bool Time(JsonNode? value, string required, string allowed) => Object(value, required, allowed) && value!.AsObject().All(pair => Number(pair.Value) is not null);
    private static bool Object(JsonNode? value, string required, string allowed) => value is JsonObject obj &&
        (required.Length == 0 || required.Split(',').All(obj.ContainsKey)) && obj.All(pair => allowed.Split(',').Contains(pair.Key, StringComparer.Ordinal));
    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    private static bool Id(JsonNode? value) => Text(value)?.StartsWith("msg_", StringComparison.Ordinal) == true;
    private static double? Number(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0 ? number : null;
    private static bool Integer(JsonNode? value, double minimum, double maximum) => Number(value) is { } number && number >= minimum && number <= maximum && Math.Truncate(number) == number;
}
