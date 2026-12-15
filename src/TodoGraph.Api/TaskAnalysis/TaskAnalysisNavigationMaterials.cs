using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Materials;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record AnalysisNavigationResource(string Url, object Source, object Data, string[] Links, int? HistoryPage = null, int? HistoryPages = null);

/// <summary>Real HTTP links over immutable task-owned evidence. Never performs arbitrary HTTP or filesystem access.</summary>
public sealed class TaskAnalysisNavigationMaterials(IServiceScopeFactory scopes, MaterialSnapshotStore store) : IDisposable
{
    public const string Mode = "HistoryNavigation";
    public const int PageSize = 16;
    private readonly SemaphoreSlim gate = new(1);
    private (long Analysis, int File, string Sha)? cached;
    private JsonDocument? document;
    public static string Root(TaskAnalysisRecord row) => $"/api/projects/{row.ProjectId}/tasks/{row.TaskId}/analyses/{row.Id}/navigation/";
    public static string Initial(TaskAnalysisRecord row) => Root(row) + "history/0";

    public async Task<AnalysisNavigationResource> ReadAsync(TaskAnalysisRecord row, string url, CancellationToken token)
    {
        var prefix = Root(row);
        if (row.Mode != Mode || url.Length > 1024 || !url.StartsWith(prefix, StringComparison.Ordinal) || url.Contains('%') || url.Contains('?') || url.Contains('#'))
            throw new ArgumentException("Доступна только выданная ссылка этого анализа, без произвольного HTTP/параметров.");
        var parts = url[prefix.Length..].Split('/');
        await gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var files = await db.TaskAnalysisFiles.AsNoTracking().Where(f => f.AnalysisId == row.Id).OrderBy(f => f.FileId).ToArrayAsync(token);
            var main = files.SingleOrDefault(f => f.Path == "todograph.json") ?? throw new InvalidDataException("Нет закреплённой истории задачи.");
            var root = await Open(row, main, token);
            var links = new List<string>();
            object source = new { main.SnapshotId, main.Path, main.Sha256, pointer = "/" };
            object data; int? page = null, pages = null;
            string Record(string section, string execution = "all", int index = 0, int offset = 0, int? file = null) =>
                prefix + $"records/{file ?? main.FileId}/{section}/{execution}/{index}/{offset}";
            if (parts is ["history", var position])
            {
                var executions = Array(root, "executions").EnumerateArray().Select((e, i) => (Value: e, Index: i)).ToArray();
                var history = Array(root, "history").EnumerateArray().ToArray();
                var runOrder = history.Select((h, i) => (Id: String(h, "processRunId"), Index: i)).GroupBy(h => h.Id).ToDictionary(g => g.Key, g => g.First().Index);
                var ordered = executions.OrderBy(e => runOrder.GetValueOrDefault(String(e.Value, "processRunId"), int.MaxValue))
                    .ThenBy(e => Number(e.Value, "sequence")).ThenBy(e => e.Index).ToArray();
                pages = Math.Max(1, (ordered.Length + PageSize - 1) / PageSize); page = Index(position, pages.Value - 1);
                var definitions = Array(root, "definitions").EnumerateArray().ToArray();
                var transitions = ordered.Skip(page.Value * PageSize).Take(PageSize).Select(item =>
                {
                    var e = item.Value; var id = String(e, "id"); var run = String(e, "processRunId"); var stage = String(e, "stageId");
                    var previous = executions.Where(x => String(x.Value, "processRunId") == run && Number(x.Value, "sequence") < Number(e, "sequence"))
                        .OrderByDescending(x => Number(x.Value, "sequence")).FirstOrDefault();
                    var definition = definitions.FirstOrDefault(d => String(d, "runId") == run && String(d, "stageId") == stage);
                    var href = prefix + "executions/" + item.Index; links.Add(href);
                    var measured = Number(e, "timingVersion") > 0;
                    var started = Date(e, "startedAt"); var through = Date(e, "timingUpdatedAt");
                    return new { executionId = id, runId = run, stageId = stage, title = String(definition, "title"), sequence = Number(e, "sequence"),
                        attempt = Number(e, "executionNumber"), fromExecutionId = previous.Value.ValueKind == JsonValueKind.Undefined ? null : String(previous.Value, "id"),
                        startedAt = started, recordedThrough = through, timingState = String(e, "timingState"),
                        wallSeconds = measured && String(e, "timingState") == "Finished" && started != null && through >= started ? (double?)(through.Value - started.Value).TotalSeconds : null,
                        processingSeconds = measured ? Seconds(e, "processingMilliseconds") : null,
                        waitingSeconds = measured ? Seconds(e, "waitingMilliseconds") : null,
                        timingMeaning = "Recorded stage processing/wait, NOT model/tool/human time attribution. Unknown is null; do not sum overlapping stages/chats.",
                        materialUrl = href, sourcePointer = "/executions/" + item.Index };
                }).ToArray();
                var next = page.Value + 1 < pages ? prefix + "history/" + (page.Value + 1) : null;
                if (next != null) links.Add(next);
                var sectionsUrl = prefix + "sections"; links.Add(sectionsUrl); links.Add(prefix + "files/0");
                data = new { totalExecutions = ordered.Length, page, pages, transitions, nextUrl = next, sectionsUrl,
                    runChanges = history.Select(h => new { runId = String(h, "processRunId"), previousRunId = String(h, "previousRunId"), kind = String(h, "kind"), occurredAt = Date(h, "occurredAt") }).ToArray(),
                    scope = "Stage history overview, NOT exhaustive review of transcripts/documents. Follow issued links only; all pages precede final report." };
            }
            else if (parts is ["executions", var executionIndex])
            {
                var all = Array(root, "executions"); var i = Index(executionIndex, all.GetArrayLength() - 1); var execution = all[i]; var id = String(execution, "id");
                links.AddRange(new[] { "executions", "definitions", "artifacts", "logs" }.Select(s => Record(s, id)));
                links.Add(prefix + "sessions/" + id + "/0");
                data = new { executionId = id, sourcePointer = "/executions/" + i, details = links.ToArray(),
                    note = "These links open only this execution's instructions/documents/logs and linked chats. Large records are paged, not silently truncated." };
            }
            else if (parts is ["sessions", var execution, var sessionPage])
            {
                source = files.Where(f => f.Path == "sessions.json").Select(f => new { f.SnapshotId, f.Path, f.Sha256, pointer = "/sessions" }).ToArray();
                if (!Array(root, "executions").EnumerateArray().Any(e => String(e, "id") == execution)) throw new ArgumentException("Неизвестное исполнение.");
                var matches = new List<object>(); var eligible = new List<(MaterialSession Session, TaskAnalysisFileRecord Catalog)>();
                foreach (var catalog in files.Where(f => f.Path == "sessions.json"))
                {
                    var saved = (await Open(row, catalog, token)).Deserialize<MaterialCatalog>(MaterialsJson.Options)!;
                    var related = saved.Sessions.Where(s => s.Links.Any(l => l.ExecutionId?.ToString() == execution)).Select(s => s.SessionId).ToHashSet();
                    for (var depth = 0; depth < 64; depth++)
                    {
                        var children = saved.Sessions.Where(s => s.ParentId != null && related.Contains(s.ParentId)).Select(s => s.SessionId).ToArray();
                        var count = related.Count; related.UnionWith(children); if (related.Count == count) break;
                    }
                    eligible.AddRange(saved.Sessions.Where(s => related.Contains(s.SessionId)).Select(s => (s, catalog)));
                }
                var p = Index(sessionPage, Math.Max(0, (eligible.Count - 1) / PageSize));
                foreach (var (session, catalog) in eligible.Skip(p * PageSize).Take(PageSize))
                {
                    var file = files.FirstOrDefault(f => f.Path == $"sessions/{session.SessionId}/transcript.json" && f.SnapshotId == (session.SnapshotId ?? catalog.SnapshotId))
                        ?? files.FirstOrDefault(f => f.Path == $"sessions/{session.SessionId}/transcript.json");
                    var href = file == null ? null : Record("messages", file: file.FileId);
                    if (href != null) links.Add(href);
                    matches.Add(new { session.SessionId, session.ParentId, session.Status, snapshotId = file?.SnapshotId, messagesUrl = href, available = file != null });
                }
                var next = (p + 1) * PageSize < eligible.Count ? prefix + $"sessions/{execution}/{p + 1}" : null; if (next != null) links.Add(next);
                data = new { sessions = matches, nextUrl = next, note = "Snapshot-backed links, not stale native server URLs. Missing transcript is a gap, not empty evidence." };
            }
            else if (parts is ["records", var fileText, var section, var recordExecution, var record, var offsetText])
            {
                var fileId = Index(fileText, int.MaxValue); var file = files.SingleOrDefault(f => f.FileId == fileId) ?? throw new ArgumentException("Неизвестный материал.");
                var fileRoot = await Open(row, file, token);
                var result = TaskAnalysisEntries.Read(fileRoot, file.Path, section, recordExecution == "all" ? "" : recordExecution, Index(record, int.MaxValue), Index(offsetText, int.MaxValue), 16384);
                var next = result.Next is { } n ? Record(section, recordExecution, n.Index, n.Offset, fileId) : null;
                if (next != null) links.Add(next);
                source = new { file.SnapshotId, file.Path, file.Sha256, pointer = result.Entry?.SourcePointer, representation = TaskAnalysisEntries.Representation };
                data = new { page = result, nextUrl = next, note = "Offsets address a derived record, not raw source bytes. Only this fragment read; no whole-file coverage/visual-image claim." };
            }
            else if (parts is ["sections"])
            {
                links.Add(prefix + "files/0");
                var entries = root.EnumerateObject().Select(p => new { name = p.Name, kind = p.Value.ValueKind.ToString(),
                    url = prefix + "section/" + p.Name + "/0" }).ToArray();
                links.AddRange(entries.Select(e => e.url)); data = new { sections = entries };
            }
            else if (parts is ["files", var filePage])
            {
                var p = Index(filePage, Math.Max(0, (files.Length - 1) / PageSize));
                var entries = files.Skip(p * PageSize).Take(PageSize).Select(f => new { f.FileId, f.SnapshotId, f.Path, f.Sha256, f.Characters, url = prefix + $"file/{f.FileId}/0" }).ToArray();
                links.AddRange(entries.Select(e => e.url));
                var next = (p + 1) * PageSize < files.Length ? prefix + $"files/{p + 1}" : null; if (next != null) links.Add(next);
                data = new { files = entries, nextUrl = next, note = "Optional catalog, not a required full-file reading queue. Sidecars retain their original snapshot provenance." };
            }
            else if (parts is ["file", var rawFileId, var rawOffset])
            {
                var fileId = Index(rawFileId, int.MaxValue); var file = files.SingleOrDefault(f => f.FileId == fileId) ?? throw new ArgumentException("Неизвестный материал.");
                var projected = file.Path.EndsWith(".json", StringComparison.Ordinal) ? TaskAnalysisEntries.Project(await Open(row, file, token))
                    : TaskAnalysisEntries.ProjectString(await ReadText(row, file, token), "/");
                var offset = Index(rawOffset, projected.Length); var end = Math.Min(projected.Length, offset + 16384);
                if (end < projected.Length && char.IsHighSurrogate(projected[end - 1])) end--;
                var next = end < projected.Length ? prefix + $"file/{fileId}/{end}" : null; if (next != null) links.Add(next);
                source = new { file.SnapshotId, file.Path, file.Sha256, pointer = "/" };
                data = new { offset, end, totalCharacters = projected.Length, text = projected[offset..end], nextUrl = next,
                    note = "Optional derived fragment, not raw bytes or proof of full-file review; base64 omitted with original retained." };
            }
            else if (parts is ["section", var sectionName, var sectionOffset])
            {
                if (!root.TryGetProperty(sectionName, out var value)) throw new ArgumentException("Неизвестный раздел.");
                var projected = TaskAnalysisEntries.Project(value); var offset = Index(sectionOffset, projected.Length); var end = Math.Min(projected.Length, offset + 16384);
                if (end < projected.Length && char.IsHighSurrogate(projected[end - 1])) end--;
                var next = end < projected.Length ? prefix + $"section/{sectionName}/{end}" : null; if (next != null) links.Add(next);
                source = new { main.SnapshotId, main.Path, main.Sha256, pointer = "/" + sectionName };
                data = new { offset, end, totalCharacters = projected.Length, text = projected[offset..end], nextUrl = next,
                    note = "Derived section fragment, original retained. This is NOT a whole-archive review." };
            }
            else throw new ArgumentException("Неизвестная ссылка навигации.");
            return new(url, source, data, links.Distinct(StringComparer.Ordinal).ToArray(), page, pages);
        }
        finally { gate.Release(); }
    }

    private async Task<JsonElement> Open(TaskAnalysisRecord row, TaskAnalysisFileRecord file, CancellationToken token)
    {
        var snapshot = await store.GetAsync(row.ProjectId, row.TaskId, file.SnapshotId, token) ?? throw new InvalidDataException("Снимок недоступен.");
        if (snapshot.Files.SingleOrDefault(f => f.Path == file.Path)?.Sha256 != file.Sha256) throw new InvalidDataException("Изменилась редакция источника.");
        if (cached != (row.Id, file.FileId, file.Sha256))
        {
            var value = await ReadText(row, file, token);
            document?.Dispose(); document = JsonDocument.Parse(value); cached = (row.Id, file.FileId, file.Sha256);
        }
        return document!.RootElement;
    }
    private async Task<string> ReadText(TaskAnalysisRecord row, TaskAnalysisFileRecord file, CancellationToken token)
    {
        var snapshot = await store.GetAsync(row.ProjectId, row.TaskId, file.SnapshotId, token) ?? throw new InvalidDataException("Снимок недоступен.");
        if (snapshot.Files.SingleOrDefault(f => f.Path == file.Path)?.Sha256 != file.Sha256) throw new InvalidDataException("Изменилась редакция источника.");
        var bytes = await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidDataException("Источник недоступен.");
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (text.Length != file.Characters) throw new InvalidDataException("Размер источника изменился.");
        return text;
    }
    private static JsonElement Array(JsonElement value, string key) => value.TryGetProperty(key, out var array) && array.ValueKind == JsonValueKind.Array ? array : throw new InvalidDataException("Нет коллекции истории: " + key);
    private static string String(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static long Number(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    private static DateTimeOffset? Date(JsonElement value, string key) => DateTimeOffset.TryParse(String(value, key), out var date) ? date : null;
    private static double? Seconds(JsonElement value, string key) => value.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n >= 0 ? n / 1000d : null;
    private static int Index(string text, int maximum) => int.TryParse(text, out var i) && i >= 0 && i <= maximum && i.ToString() == text ? i : throw new ArgumentException("Недопустимый курсор ссылки.");
    public void Dispose() { document?.Dispose(); gate.Dispose(); }
}
