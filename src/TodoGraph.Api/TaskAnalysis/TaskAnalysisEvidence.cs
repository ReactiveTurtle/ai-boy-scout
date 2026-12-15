using System.Text;
using System.Text.Json;
using TodoGraph.Api.Materials;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisInput(ProcessDto Profile, string Directory, DateTimeOffset CapturedAt, bool IsInterim, MaterialGap[] Gaps)
{
    public TaskAnalysisPreviousPass? PreviousPass { get; init; }
    public string? Comment { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<OpenCodeImageInput> Images { get; init; } = [];
}

public sealed record TaskAnalysisPreviousPass(long AnalysisId, string Report);

public static class TaskAnalysisEvidence
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<(TaskAnalysisFileRecord[] Files, MaterialGap[] Gaps)> CollectAsync(
        MaterialSnapshotStore store, MaterialSnapshot primary, long analysisId, CancellationToken token)
    {
        var files = new List<TaskAnalysisFileRecord>();
        var gaps = primary.Gaps.ToList();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        async Task Add(MaterialSnapshot snapshot, MaterialFile file, bool archivedCatalog = false)
        {
            if (!TextMaterial(file.Path) || !paths.Add(archivedCatalog ? snapshot.Id + "/sessions.json" : file.Path)) return;
            if (file.Bytes is < 0 or > 128 * 1024 * 1024) throw new InvalidDataException("Недопустимый размер материала анализа.");
            var bytes = await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidDataException("Материал отсутствует в снимке.");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            files.Add(new() { AnalysisId = analysisId, FileId = files.Count + 1, SnapshotId = snapshot.Id,
                Path = file.Path, Sha256 = file.Sha256, Characters = text.Length });
        }
        foreach (var file in primary.Files) await Add(primary, file);
        // Deleted native chats are not lost history: use task-owned older captures, with their original provenance.
        foreach (var snapshot in (await store.ListAsync(primary.ProjectId, primary.TaskId, token)).Reverse()
                     .Where(item => item.Id != primary.Id && item.Status is "complete" or "partial"))
        {
            var before = files.Count;
            foreach (var file in snapshot.Files.Where(item => item.Path.StartsWith("sessions/", StringComparison.Ordinal)))
                await Add(snapshot, file);
            if (files.Count > before)
            {
                if (snapshot.Files.SingleOrDefault(file => file.Path == "sessions.json") is { } catalog) await Add(snapshot, catalog, true);
                else gaps.Add(new(snapshot.Id.ToString(), "missing", "У исторических сессий отсутствует сохранённый реестр связей; происхождение ограничено task-scoped снимком."));
                gaps.Add(new(snapshot.Id.ToString(), "archived-evidence",
                    "Часть сессий читается из более раннего снимка этой задачи; это исторические данные, не текущее live-состояние."));
            }
        }
        if (!paths.Contains("todograph.json") || !paths.Contains("sessions.json"))
            throw new InvalidDataException("В снимке отсутствует история задачи или реестр сессий.");
        if (primary.Files.Any(file => file.Path.StartsWith("images/", StringComparison.Ordinal)))
            gaps.Add(new("images", "not-collected", "Содержимое изображений не анализируется текстовым агентом; метаданные остаются в материалах."));
        return (files.ToArray(), gaps.ToArray());
    }

    public static bool TextMaterial(string path)
    {
        if (path is "todograph.json" or "sessions.json") return true;
        var parts = path.Split('/');
        return parts.Length == 3 && parts[0] == "sessions" && MaterialsJson.ValidSession(parts[1]) &&
            parts[2] is "transcript.json" or "events.sse" or "form.json" or "permission.json" or "inbox.json";
    }
}
