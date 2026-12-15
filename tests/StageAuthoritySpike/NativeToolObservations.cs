using System.Net.Http.Json;
using System.Text.Json.Nodes;

internal static class NativeToolObservations
{
    public static async Task<JsonArray> ReadAsync(HttpClient client, string sessionId, CancellationToken token)
    {
        var result = new JsonArray();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        var seenMessages = new HashSet<string>(StringComparer.Ordinal);
        var path = $"api/session/{Uri.EscapeDataString(sessionId)}/message";
        var nextPath = path + "?limit=100&order=asc";
        for (var pageNumber = 0; pageNumber < 10; pageNumber++)
        {
            var page = (await client.GetFromJsonAsync<JsonObject>(nextPath, token))!;
            foreach (var message in page["data"]!.AsArray())
            {
                if (!seenMessages.Add(message!["id"]!.GetValue<string>())) throw new InvalidDataException("Native probe pagination repeated a message.");
                foreach (var part in message["content"] as JsonArray ?? [])
                    if (part?["type"]?.GetValue<string>() == "tool")
                        result.Add(new JsonObject { ["messageId"] = message["id"]!.DeepClone(), ["name"] = part["name"]?.DeepClone(),
                            ["state"] = part["state"]?.DeepClone() });
            }
            // V2 may issue a boundary cursor even when the next page is empty.
            var cursor = page["cursor"]?["next"]?.GetValue<string>();
            if (cursor is null) return result;
            if (!seenCursors.Add(cursor)) throw new InvalidDataException("Native probe pagination repeated a cursor.");
            nextPath = path + "?limit=100&cursor=" + Uri.EscapeDataString(cursor);
        }
        throw new InvalidDataException("Native probe exceeded 10 pages; refusing incomplete evidence.");
    }
}
