using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Reuses the existing fixed-profile readers and their finite response bounds. No new OpenAPI resolver/library.
internal sealed class NativeQueuedInputPlan(INativeSessionConnection connection, string session, JsonObject schema, NativeContractVariant variant) : IExternalQueuedInputPlan
{
    private string Path => "api/session/" + Uri.EscapeDataString(session);
    internal static async Task<NativeQueuedInputPlan> Prepare(INativeSessionConnection connection, string session, CancellationToken token)
    {
        var schema = await NativePendingFacts.Get(connection.Client, "openapi.json", token, true);
        var variant = NativeContractProfiles.Select(schema, connection.Version);
        if (schema is null || !NativePendingFacts.FullIdentityContract(schema) || !NativeWorkTurnFacts.Supported(schema, variant) ||
            !NativePendingFacts.Supported(schema, "inbox", "session.inbox.list", "Session.Inbox.Info", NativeContractProfiles.Inbox(variant)))
            throw new NotSupportedException("QueuedInputProfileNotSupported");
        var path = schema["paths"]?["/api/session/{sessionID}/inbox/{inboxID}"]; var patch = path?["patch"];
        var parameters = JsonNode.Parse("""[{"name":"sessionID","in":"path","schema":{"$ref":"#/components/schemas/Session.ID"},"required":true},{"name":"inboxID","in":"path","schema":{"$ref":"#/components/schemas/Session.Message.ID"},"required":true}]""");
        var body = JsonNode.Parse("""{"type":"object","properties":{"delivery":{"$ref":"#/components/schemas/Session.Inbox.Delivery"}},"required":["delivery"],"additionalProperties":false}""");
        var synthetic = JsonNode.Parse("""{"type":"object","properties":{"text":{"type":"string"},"description":{"type":"string"},"metadata":{"type":"object"}},"required":["text"],"additionalProperties":false}""");
        if (path?["parameters"] is not null || patch?["operationId"]?.GetValue<string>() != "session.inbox.update" ||
            !JsonNode.DeepEquals(patch["parameters"], parameters) || patch["requestBody"]?["required"]?.GetValue<bool>() != true ||
            !JsonNode.DeepEquals(patch["requestBody"]?["content"]?["application/json"]?["schema"], body) ||
            !JsonNode.DeepEquals(patch["responses"]?["204"], JsonNode.Parse("""{"description":"<No Content>"}""")) ||
            !JsonNode.DeepEquals(schema["components"]?["schemas"]?["Session.Inbox.UserPayload"], JsonNode.Parse(NativeContinuationPlan.UserPayload)) ||
            !JsonNode.DeepEquals(schema["components"]?["schemas"]?["Session.Inbox.SyntheticPayload"], synthetic))
            throw new NotSupportedException("QueuedInputWakeProtocolNotSupported");
        return new(connection, session, schema, variant);
    }
    public async Task<JsonObject?> IdentityAsync(CancellationToken token)
    {
        var frame = await NativePendingFacts.Get(connection.Client, Path, token, true);
        if (frame is null) return null;
        if (frame.Count != 1 || frame["data"] is not JsonObject identity || !NativePendingFacts.ValidIdentity(identity)) throw new JsonException("QueuedInputIdentityUnknown");
        return identity;
    }
    public Task<ExternalSessionWorkTurnSources> WorkTurnAsync(CancellationToken token) => NativeWorkTurnFacts.ReadAsync(connection.Client, session, schema, token, variant);
    public async Task<IReadOnlyList<ExternalQueuedInputSnapshot>> InputsAsync(CancellationToken token)
    {
        var frame = await NativePendingFacts.Get(connection.Client, Path + "/inbox", token, true);
        if (frame is null || frame.Count != 1 || frame["data"] is not JsonArray list || list.Count > 32 ||
            list.Any(item => !NativePendingFacts.ValidItem(item, "inbox", session)) || list.Select(item => item!["id"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count() != list.Count)
            throw new JsonException("QueuedInputListUnknownOrOverBudget");
        return list.Select(item =>
        {
            var row = item!.AsObject(); var kind = row["type"]!.GetValue<string>(); var payload = row["payload"]!.AsObject();
            var text = payload["text"] is JsonValue value && value.TryGetValue<string>(out var content) ? content : "";
            if (kind is "user" or "synthetic" && (payload["text"] is not JsonValue literal || !literal.TryGetValue<string>(out _) ||
                payload.ContainsKey("metadata") && payload["metadata"] is not JsonObject ||
                kind == "synthetic" && payload.ContainsKey("description") && (payload["description"] is not JsonValue description || !description.TryGetValue<string>(out _)) ||
                kind == "user" && new[] { "files", "agents", "skills" }.Any(key => payload.ContainsKey(key) && payload[key] is not JsonArray) ||
                payload.Any(p => !(kind == "user" ? new[] { "text", "files", "agents", "skills", "metadata" } : new[] { "text", "description", "metadata" }).Contains(p.Key, StringComparer.Ordinal))))
                throw new JsonException("QueuedInputPayloadUnknown");
            var id = row["id"]!.GetValue<string>();
            if (id.Length > 200 || !id.StartsWith("msg_", StringComparison.Ordinal) || id.Any(char.IsControl)) throw new JsonException("QueuedInputIdUnknown");
            // Fingerprint includes full payload, not the truncated presentation. Original body never leaves the adapter.
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.ToJsonString())));
            var original = new ExternalQueuedInput(id, kind, row["delivery"]!.GetValue<string>(), row["time"]!["created"]!.GetValue<double>(), fingerprint, text[..Math.Min(text.Length, 1000)], text.Length > 1000);
            var queued = row.DeepClone().AsObject(); queued["delivery"] = "queue";
            var queuedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(queued.ToJsonString())));
            return new ExternalQueuedInputSnapshot(original, original with { Delivery = "queue", Fingerprint = queuedHash });
        }).ToArray();
    }
    public Task<bool> QueueAsync(string originalInputId, CancellationToken token) => DeliveryAsync(originalInputId, "queue", token);
    public Task<bool> WakeAsync(string originalInputId, CancellationToken token) => DeliveryAsync(originalInputId, "steer", token);
    private async Task<bool> DeliveryAsync(string originalInputId, string delivery, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, Path + "/inbox/" + Uri.EscapeDataString(originalInputId)) { Content = JsonContent.Create(new { delivery }) };
        using var response = await connection.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        return response.StatusCode == HttpStatusCode.NoContent; // Any lost/malformed/non-204 result is Unknown, never retry.
    }
    public ValueTask DisposeAsync() { connection.Dispose(); return ValueTask.CompletedTask; }
}
