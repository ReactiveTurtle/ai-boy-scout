using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace TodoGraph.Plugins.Host;

// JsonElement is already JSON, not a JsonValue<private CLR object>. Never invoke a plugin serializer.
internal sealed record PluginPublicCommand(Guid RequestId, byte[] Bytes, string Digest)
{
    internal static PluginPublicCommand Capture(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new ArgumentException("Public command input must be a JSON object.");
        var text = input.GetRawText();
        if (text.Length > PluginPublicApiDeclaration.CommandBytes || Encoding.UTF8.GetByteCount(text) > PluginPublicApiDeclaration.CommandBytes)
            throw new ArgumentException("Public command input exceeds 64 KiB; it was not truncated or sent.");
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = PluginPublicApiDeclaration.CommandDepth });
        Unique(document.RootElement);
        if (document.RootElement.TryGetProperty("projectId", out _)) throw new ArgumentException("projectId comes only from host context, not command input.");
        if (!document.RootElement.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.String ||
            !Guid.TryParseExact(id.GetString(), "D", out var requestId) || requestId == Guid.Empty)
            throw new ArgumentException("Command input requires a nonempty UUID requestId.");
        var bytes = Encoding.UTF8.GetBytes(text);
        return new(requestId, bytes, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static async Task DemandBodyAsync(HttpRequest request, int length, string digest, CancellationToken token)
    {
        if (request.ContentLength != length || !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Public command body does not match admission.");
        request.EnableBuffering(PluginPublicApiDeclaration.CommandBytes, PluginPublicApiDeclaration.CommandBytes);
        var bytes = new byte[length];
        await request.Body.ReadExactlyAsync(bytes, token);
        if (await request.Body.ReadAsync(new byte[1], token) != 0 || Convert.ToHexString(SHA256.HashData(bytes)) != digest)
            throw new UnauthorizedAccessException("Public command body changed during dispatch.");
        request.Body.Position = 0;
    }

    private static void Unique(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new ArgumentException("Duplicate command JSON property: " + property.Name);
                Unique(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Unique(item);
    }
}
