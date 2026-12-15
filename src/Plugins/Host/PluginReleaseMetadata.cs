using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoGraph.Plugins.Host;

internal static class PluginReleaseMetadata
{
    internal static void Validate(JsonElement root)
    {
        var seen = false;
        foreach (var property in root.EnumerateObject().Where(property => property.Name.Equals("releasedAt", StringComparison.OrdinalIgnoreCase)))
        {
            if (seen || property.Name != "releasedAt") throw new InvalidDataException("releasedAt must be declared once with exact casing.");
            seen = true;
            if (property.Value.ValueKind == JsonValueKind.Null) continue;
            if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { Length: >= 20 and <= 35 } text ||
                !Regex.IsMatch(text, "\\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]{1,7})?(Z|\\+00:00)\\z", RegexOptions.CultureInvariant) ||
                !property.Value.TryGetDateTimeOffset(out var value) || value.Offset != TimeSpan.Zero)
                throw new InvalidDataException("releasedAt must be an ISO 8601 UTC timestamp of this version, or omitted when unknown.");
        }
    }
}
