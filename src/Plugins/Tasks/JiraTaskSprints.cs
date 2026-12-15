using System.Text.Json;

namespace TodoGraph.TasksPlugin;

// null on JiraAssignedIssue is a legacy/unread snapshot, NOT confirmed absence.
internal sealed record JiraIssueSprints(IReadOnlyList<JiraSprint> Items, string? Error = null);

internal sealed partial class JiraSource
{
    private static string IssueProjection(string? field) => field is null ? IssueFields : IssueFields + "," + field + "&expand=versionedRepresentations";

    private async Task<string?> SprintField(JiraCredentials credentials, CancellationToken token)
    {
        using var data = await Get(credentials, "/rest/api/2/field", 1024 * 1024, token, JsonValueKind.Array);
        var values = data.RootElement;
        if (values.GetArrayLength() > 4096) throw TasksShape();
        var matches = values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object &&
            schema.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.String &&
            custom.GetString() == "com.pyxis.greenhopper.jira:gh-sprint").ToArray();
        // No guessed ID, translated display name or board-specific alternative.
        if (matches.Length != 1) return null;
        var id = TaskText(matches[0], "id", 40);
        return id.StartsWith("customfield_", StringComparison.Ordinal) && IssueId(id[12..]) ? id : throw TasksShape();
    }

    private static JiraIssueSprints ReadIssueSprints(JsonElement root, string? field)
    {
        if (field is null) return new([], "Поле Sprint не найдено однозначно. Проверьте доступность Jira Software; повторите обновление задач после исправления.");
        try
        {
            if (!root.TryGetProperty("versionedRepresentations", out var versions) || versions.ValueKind != JsonValueKind.Object ||
                !versions.TryGetProperty(field, out var sprint) || sprint.ValueKind != JsonValueKind.Object ||
                !sprint.TryGetProperty("2", out var values)) return Unknown();
            if (values.ValueKind == JsonValueKind.Null) return new([]);
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 64) return Unknown();
            var items = values.EnumerateArray().Select(value => new JiraSprint(value.GetProperty("id").GetInt32(), TaskText(value, "name", 512), TaskText(value, "state", 32))).ToArray();
            if (items.Any(value => value.Id <= 0 || value.State is not ("active" or "future" or "closed")) || items.Select(value => value.Id).Distinct().Count() != items.Length) return Unknown();
            return new(items);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or JiraReadFailure) { return Unknown(); }
        static JiraIssueSprints Unknown() => new([], "Jira не подтвердила JSON-формат спринта. Данные задачи сохранены; повторите обновление, при повторной ошибке нужна проверка совместимости чтения.");
    }
}
