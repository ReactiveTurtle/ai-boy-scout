using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Owner-only bounded protocol adapter. Preparation never starts a service or creates a native session.
internal sealed class NativeContinuationPlan(INativeSessionConnection connection, string session, JsonObject schema, NativeContractVariant variant) : IExternalContinuationPlan
{
    private string Path => "api/session/" + Uri.EscapeDataString(session);
    internal const string PromptSchema = """
    {"type":"object","properties":{"id":{"anyOf":[{"$ref":"#/components/schemas/Session.Message.ID"},{"type":"null"}],"description":"Sending the same ID again returns the original item instead of adding a second one, so retries are safe. Reusing it in another session or for another kind of item fails with 409."},"text":{"type":"string"},"files":{"type":"array","items":{"$ref":"#/components/schemas/PromptInput.FileAttachment"}},"agents":{"type":"array","items":{"$ref":"#/components/schemas/Prompt.AgentAttachment"}},"skills":{"type":"array","items":{"$ref":"#/components/schemas/PromptInput.SkillAttachment"}},"metadata":{"type":"object","description":"Stored on the message. The model doesn't see it."},"delivery":{"anyOf":[{"$ref":"#/components/schemas/Session.Inbox.Delivery"},{"type":"null"}]},"resume":{"anyOf":[{"type":"boolean"},{"type":"null"}],"description":"false adds the message to the inbox without starting the agent; it is delivered the next time the session runs."}},"required":["text"],"additionalProperties":false}
    """;
    internal const string UserPayload = """
    {"type":"object","properties":{"text":{"type":"string"},"files":{"type":"array","items":{"$ref":"#/components/schemas/Prompt.FileAttachment"}},"agents":{"type":"array","items":{"$ref":"#/components/schemas/Prompt.AgentAttachment"}},"skills":{"type":"array","items":{"$ref":"#/components/schemas/Prompt.SkillAttachment"}},"metadata":{"type":"object"}},"required":["text"],"additionalProperties":false}
    """;
    internal const string InboxUser = """
    {"type":"object","properties":{"id":{"$ref":"#/components/schemas/Session.Message.ID"},"sessionID":{"$ref":"#/components/schemas/Session.ID"},"time":{"type":"object","properties":{"created":{"type":"number"}},"required":["created"],"additionalProperties":false},"type":{"type":"string","enum":["user"]},"payload":{"$ref":"#/components/schemas/Session.Inbox.UserPayload"},"delivery":{"$ref":"#/components/schemas/Session.Inbox.Delivery"}},"required":["id","sessionID","time","type","payload","delivery"],"additionalProperties":false}
    """;
    internal static async Task<NativeContinuationPlan> Prepare(INativeSessionConnection connection, string session, CancellationToken token)
    {
        var schema = await NativePendingFacts.Get(connection.Client, "openapi.json", token, true);
        var selected = NativeContractProfiles.Select(schema, connection.Version);
        if (schema is null || !NativePendingFacts.FullIdentityContract(schema) || !NativeWorkTurnFacts.Supported(schema, selected))
            throw new NotSupportedException("ContinuationProfileNotSupported");
        try
        {
            var promptPath = schema["paths"]?["/api/session/{sessionID}/prompt"];
            var prompt = promptPath?["post"];
            var messagePath = schema["paths"]?["/api/session/{sessionID}/message/{messageID}"];
            var message = messagePath?["get"];
            var parameters = JsonNode.Parse("""[{"name":"sessionID","in":"path","schema":{"$ref":"#/components/schemas/Session.ID"},"required":true}]""");
            var messageParameters = parameters!.DeepClone().AsArray(); messageParameters.Add(JsonNode.Parse("""{"name":"messageID","in":"path","schema":{"$ref":"#/components/schemas/Session.Message.ID"},"required":true}"""));
            if (promptPath?["parameters"] is not null || messagePath?["parameters"] is not null ||
                Text(prompt?["operationId"]) != "session.prompt" || !JsonNode.DeepEquals(prompt?["parameters"], parameters) ||
                prompt?["requestBody"]?["required"]?.GetValue<bool>() != true || !JsonNode.DeepEquals(prompt["requestBody"]?["content"]?["application/json"]?["schema"], NativeContractProfiles.Prompt(selected)) ||
                !Response(prompt?["responses"]?["200"], "Session.Inbox.User") ||
                Text(message?["operationId"]) != "session.message.get" || !JsonNode.DeepEquals(message?["parameters"], messageParameters) || message?["requestBody"] is not null ||
                !Response(message?["responses"]?["200"], "Session.Message.Info") ||
                !JsonNode.DeepEquals(schema["components"]?["schemas"]?["Session.Inbox.UserPayload"], JsonNode.Parse(UserPayload)) ||
                !JsonNode.DeepEquals(schema["components"]?["schemas"]?["Session.Inbox.User"], JsonNode.Parse(InboxUser)) ||
                !NativePendingFacts.Supported(schema, "inbox", "session.inbox.list", "Session.Inbox.Info", NativeContractProfiles.Inbox(selected)))
                throw new NotSupportedException("ContinuationProtocolNotSupported");
            // Validate the existing fixed inbox selection/profile without a request, using the same schema.
            // Actual list presence/body is checked in final WorkTurn and in receipt lookup.
            return new(connection, session, schema, selected);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { throw new NotSupportedException("ContinuationProtocolNotSupported"); }
    }
    private static bool Response(JsonNode? value, string reference) => NativePendingFacts.FullResponseContract(value) &&
        JsonNode.DeepEquals(value?["content"]?["application/json"]?["schema"], JsonNode.Parse("{\"type\":\"object\",\"properties\":{\"data\":{\"$ref\":\"#/components/schemas/" + reference + "\"}},\"required\":[\"data\"],\"additionalProperties\":false}"));
    public async Task<JsonObject?> IdentityAsync(CancellationToken token)
    {
        var frame = await NativePendingFacts.Get(connection.Client, Path, token, true);
        if (frame is null) return null;
        if (frame.Count != 1 || frame["data"] is not JsonObject identity || !NativePendingFacts.ValidIdentity(identity)) throw new JsonException("ContinuationIdentityUnknown");
        return identity;
    }
    public Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken token) => NativeWorkTurnFacts.ReadAsync(connection.Client, session, schema, token, variant);
    public async Task<ExternalContinuationWitness?> SubmitAsync(string nativeMessageId, string text, CancellationToken token)
    {
        // NO schema read/reconnect between final facts and this single POST. No retry even for idempotent native IDs.
        using var request = new HttpRequestMessage(HttpMethod.Post, Path + "/prompt") { Content = JsonContent.Create(new { id = nativeMessageId, text, delivery = "queue", resume = true }) };
        using var response = await connection.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.Conflict) return await ObserveAsync(nativeMessageId, text, token);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        var frame = await NativePendingFacts.ReadResponse(response, token);
        return frame.Count == 1 && MatchInbox(frame["data"], nativeMessageId, text) ? new(nativeMessageId, "PromptAck") : null;
    }
    public async Task<ExternalContinuationWitness?> ObserveAsync(string nativeMessageId, string text, CancellationToken token)
    {
        var frame = await NativePendingFacts.Get(connection.Client, Path + "/message/" + Uri.EscapeDataString(nativeMessageId), token, true);
        if (frame is not null)
            return frame.Count == 1 && MatchMessage(frame["data"], nativeMessageId, text) ? new(nativeMessageId, "MessageGet") : null;
        var inbox = await NativePendingFacts.Get(connection.Client, Path + "/inbox", token, true);
        if (inbox is null || inbox.Count != 1 || inbox["data"] is not JsonArray list || list.Any(item => !NativePendingFacts.ValidItem(item, "inbox", session))) return null;
        var matches = list.Where(item => Text(item?["id"]) == nativeMessageId).ToArray();
        return matches.Length == 1 && MatchInbox(matches[0], nativeMessageId, text) ? new(nativeMessageId, "InboxGet") : null;
    }
    private bool MatchInbox(JsonNode? node, string id, string text) => Shape(node, "id,sessionID,time,type,payload,delivery", "id,sessionID,time,type,payload,delivery") &&
        Text(node?["id"]) == id && Text(node?["sessionID"]) == session && Text(node?["type"]) == "user" && Time(node?["time"]) &&
        Text(node?["delivery"]) == "queue" && Payload(node?["payload"], text);
    private static bool MatchMessage(JsonNode? node, string id, string text) => Shape(node, "id,time,text,type", "id,time,text,type,metadata,files,agents,skills") &&
        Text(node?["id"]) == id && Text(node?["type"]) == "user" && Time(node?["time"]) && PayloadFields(node, text);
    private static bool Payload(JsonNode? node, string text) => Shape(node, "text", "text,metadata,files,agents,skills") && PayloadFields(node, text);
    private static bool PayloadFields(JsonNode? node, string text) => node is JsonObject obj && Text(obj["text"]) == text &&
        (!obj.ContainsKey("metadata") || obj["metadata"] is JsonObject) && new[] { "files", "agents", "skills" }.All(key => !obj.ContainsKey(key) || obj[key] is JsonArray { Count: 0 });
    private static bool Time(JsonNode? node) => Shape(node, "created", "created") && node?["created"] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0;
    private static bool Shape(JsonNode? node, string required, string allowed) => node is JsonObject obj && required.Split(',').All(obj.ContainsKey) && obj.All(p => allowed.Split(',').Contains(p.Key, StringComparer.Ordinal));
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    public ValueTask DisposeAsync() { connection.Dispose(); return ValueTask.CompletedTask; }
}
