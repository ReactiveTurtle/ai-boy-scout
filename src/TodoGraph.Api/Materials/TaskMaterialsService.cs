using System.Text.Json;
using System.Text.Json.Nodes;

namespace TodoGraph.Api.Materials;

public sealed class TaskMaterialsService(TaskMaterialsReader reader, TaskMaterialsOpenCode source, MaterialSnapshotStore store)
{
    public async Task<(TaskMaterialsDocument Document, MaterialCatalog Catalog)?> ReadAsync(Guid project, Guid task, CancellationToken ct)
    {
        var data = await reader.ReadAsync(project, task, false, ct);
        if (data is null) return null;
        var catalog = await source.CatalogAsync(data, ct);
        var saved = (await store.ListAsync(project, task, ct)).LastOrDefault(s => s.Status == "complete" && s.RunId == data.CurrentRunId && s.Profile != "index");
        if (saved is not null && await SnapshotDataAsync(project, task, saved.Id, "sessions.json", ct) is { } archived)
        {
            var old = archived.Deserialize<MaterialCatalog>(MaterialsJson.Options)!;
            var sessions = catalog.Sessions.ToDictionary(s => s.SessionId, StringComparer.Ordinal);
            foreach (var session in old.Sessions)
                if (!sessions.TryGetValue(session.SessionId, out var live) || live.Status != "available")
                    sessions[session.SessionId] = session with { Status = "archived", ChildrenStatus = "archived", SnapshotId = saved.Id };
            catalog = catalog with { Sessions = sessions.Values.ToArray(), Gaps = catalog.Gaps.Append(new MaterialGap(
                "saved-sessions", "available", $"Сохранённые сообщения доступны с snapshotId={saved.Id}; состояние live-источника указано отдельно.")).ToArray() };
        }
        return (data, catalog);
    }

    public async Task<bool> OwnsSessionAsync(TaskMaterialsDocument document, string id, CancellationToken ct)
    {
        if (!MaterialsJson.ValidSession(id)) return false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = id;
        for (var depth = 0; depth < 64 && visited.Add(current); depth++)
        {
            if (document.Roots.Any(r => r.SessionId == current)) return true;
            var metadata = (await source.GetAsync("/api/session/" + Uri.EscapeDataString(current), ct))["data"]!;
            var prefix = $"TodoGraph review {document.TaskId:N} ";
            if (MaterialsJson.Text(metadata, "title")?.StartsWith(prefix, StringComparison.Ordinal) == true &&
                document.Directories.Contains(MaterialsJson.Text(metadata["location"], "directory"), StringComparer.OrdinalIgnoreCase)) return true;
            var parent = MaterialsJson.Text(metadata, "parentID");
            if (parent is null || !MaterialsJson.ValidSession(parent)) return false;
            current = parent;
        }
        return false;
    }

    public async Task<JsonObject?> SnapshotDataAsync(Guid project, Guid task, Guid id, string file, CancellationToken ct)
    {
        var snapshot = await store.GetAsync(project, task, id, ct);
        if (snapshot is null || snapshot.Status is "queued" or "collecting") return null;
        var bytes = await store.ReadFileAsync(snapshot, file, ct);
        return bytes is null ? null : JsonNode.Parse(bytes)!.AsObject();
    }

    public static JsonArray Filter(JsonArray items, Guid? run, Guid? execution)
    {
        return new JsonArray(items.Where(n => (run is null || MaterialsJson.Text(n, "runId") == run.ToString()) &&
            (execution is null || MaterialsJson.Text(n, "stageExecutionId") == execution.ToString() || MaterialsJson.Text(n, "id") == execution.ToString()))
            .Select(n => n!.DeepClone()).ToArray());
    }

    public static JsonObject MessagePage(JsonArray messages, string? cursor, int size, string? type, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (size is < 1 or > 100) throw new ArgumentException("Размер страницы: от 1 до 100.");
        if (from > to) throw new ArgumentException("Начало интервала позже конца.");
        var items = messages.Where(m => type is null || MaterialsJson.Text(m, "type") == type).Where(m =>
        {
            var time = m?["time"]?["created"]?.GetValue<double>();
            return (from is null || time >= from.Value.ToUnixTimeMilliseconds()) && (to is null || time <= to.Value.ToUnixTimeMilliseconds());
        }).ToArray();
        var start = 0;
        if (cursor is not null)
        {
            var found = Array.FindIndex(items, m => MaterialsJson.Text(m, "id") == cursor);
            if (found < 0) throw new ArgumentException("Курсор отсутствует в выбранном наборе сообщений.");
            start = found + 1;
        }
        var selected = items.Skip(start).Take(size).ToArray();
        return new JsonObject { ["items"] = new JsonArray(selected.Select(m => m!.DeepClone()).ToArray()),
            ["nextCursor"] = start + selected.Length < items.Length ? MaterialsJson.Text(selected.Last(), "id") : null };
    }
}
