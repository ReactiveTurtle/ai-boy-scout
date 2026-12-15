using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.Api.Materials;

namespace TodoGraph.Api.Endpoints;

public static class TaskMaterialsEndpoints
{
    public static IEndpointRouteBuilder MapTaskMaterialsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/tasks/{taskId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return await next(context);
        });
        group.MapGet("/materials", async (Guid projectId, Guid taskId, Guid? snapshotId,
            TaskMaterialsReader reader, TaskMaterialsService service, MaterialSnapshotStore store, CancellationToken ct) =>
            await Execute(async () =>
            {
                JsonObject? data;
                MaterialCatalog? catalog = null;
                if (snapshotId is null)
                {
                    var read = await service.ReadAsync(projectId, taskId, ct);
                    if (read is null) return null;
                    data = read.Value.Document.Data;
                    catalog = read.Value.Catalog;
                }
                else
                {
                    data = await Data(projectId, taskId, snapshotId, false, reader, service, ct);
                    if (data is null) return null;
                    if (await service.SnapshotDataAsync(projectId, taskId, snapshotId.Value, "sessions.json", ct) is { } saved)
                        catalog = saved.Deserialize<MaterialCatalog>(MaterialsJson.Options);
                }
                return new { schemaVersion = 1, projectId, taskId, snapshotId, consistency = snapshotId is null ? "live-best-effort" : "source-specific-capture",
                    counts = new { runs = data["runs"]!.AsArray().Count, executions = data["executions"]!.AsArray().Count,
                        artifacts = data["artifacts"]!.AsArray().Count, definitions = data["definitions"]!.AsArray().Count,
                        logs = data["logs"]!.AsArray().Count, comments = data["comments"]!.AsArray().Count, sessions = catalog?.Sessions.Count },
                    watermarks = data["watermarks"], sessions = catalog?.Sessions.Select(s => s with { Metadata = null }), gaps = catalog?.Gaps,
                    snapshots = await store.ListAsync(projectId, taskId, ct),
                    links = new { sessions = "materials/sessions", artifacts = "materials/artifacts", definitions = "materials/definitions", timeline = "timeline", snapshots = "material-snapshots" },
                    privacy = "Содержимое предназначено для локального аудита. Автоматическое скрытие секретов не гарантирует безопасность внешней публикации." };
            }));
        group.MapGet("/materials/sessions", (Guid projectId, Guid taskId, Guid? snapshotId, Guid? runId, Guid? executionId,
            TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct) => Execute(async () =>
        {
            MaterialCatalog? catalog;
            if (snapshotId is { } snapshot)
            {
                if (await Data(projectId, taskId, snapshotId, false, reader, service, ct) is null) return null;
                catalog = (await service.SnapshotDataAsync(projectId, taskId, snapshot, "sessions.json", ct))?.Deserialize<MaterialCatalog>(MaterialsJson.Options);
            }
            else catalog = (await service.ReadAsync(projectId, taskId, ct))?.Catalog;
            return catalog is null ? null : catalog with { Sessions = catalog.Sessions.Where(s =>
                s.Links.Any(l => (runId is null || l.RunId == runId) && (executionId is null || l.ExecutionId == executionId))).ToArray() };
        }));
        group.MapGet("/materials/sessions/{sessionId}/messages", (Guid projectId, Guid taskId, string sessionId,
            Guid? snapshotId, string? cursor, int? pageSize, string? type, DateTimeOffset? from, DateTimeOffset? to,
            TaskMaterialsReader reader, TaskMaterialsService service, TaskMaterialsOpenCode source, CancellationToken ct) => Execute(async () =>
        {
            if (!MaterialsJson.ValidSession(sessionId)) return null;
            var data = await reader.ReadAsync(projectId, taskId, false, ct);
            if (data is null) return null;
            if (snapshotId is { } snapshot)
            {
                var export = await service.SnapshotDataAsync(projectId, taskId, snapshot, $"sessions/{sessionId}/transcript.json", ct);
                return export is null ? null : TaskMaterialsService.MessagePage(export["data"]!["messages"]!.AsArray(), cursor, pageSize ?? 30, type, from, to);
            }
            if (!await service.OwnsSessionAsync(data, sessionId, ct)) return null;
            // Page at the upstream, not after reading the complete transcript.
            if (pageSize is < 1 or > 100) throw new ArgumentException("Размер страницы: от 1 до 100.");
            if (from is not null || to is not null)
                throw new ArgumentException("Временной фильтр доступен для сохранённого snapshot; live-чтение использует курсор источника.");
            var path = $"/api/session/{sessionId}/message?limit={pageSize ?? 30}";
            path += cursor is null ? "&order=asc" : "&cursor=" + Uri.EscapeDataString(cursor);
            if (type is not null) path += "&type=" + Uri.EscapeDataString(type);
            return (JsonObject)MaterialsRedaction.Sanitize(await source.GetAsync(path, ct));
        }));
        group.MapGet("/materials/sessions/{sessionId}/events", (Guid projectId, Guid taskId, string sessionId, Guid? snapshotId,
            long? after, TaskMaterialsReader reader, TaskMaterialsService service, TaskMaterialsOpenCode source,
            MaterialSnapshotStore store, CancellationToken ct) => ExecuteResult(async () =>
        {
            if (!MaterialsJson.ValidSession(sessionId) || after < 0) return Results.BadRequest();
            var data = await reader.ReadAsync(projectId, taskId, false, ct);
            if (data is null) return Results.NotFound();
            if (snapshotId is { } id)
            {
                var saved = await store.GetAsync(projectId, taskId, id, ct);
                var bytes = saved is null ? null : await store.ReadFileAsync(saved, $"sessions/{sessionId}/events.sse", ct);
                if (bytes is null) return Results.NotFound();
                if (after is not null) return Results.BadRequest(new { error = "Для snapshot события читаются целиком; after относится к live-журналу." });
                return Results.File(bytes, "text/event-stream; charset=utf-8");
            }
            if (!await service.OwnsSessionAsync(data, sessionId, ct)) return Results.NotFound();
            return Results.Text(MaterialsRedaction.Events(await source.TextAsync(
                $"/api/experimental/session/{sessionId}/log?after={after ?? 0}&follow=false", ct)), "text/event-stream; charset=utf-8");
        }));
        group.MapGet("/materials/artifacts", (Guid projectId, Guid taskId, Guid? snapshotId, Guid? runId, Guid? executionId,
            bool? currentOnly, TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct) => Execute(async () =>
        {
            var data = await Data(projectId, taskId, snapshotId, false, reader, service, ct);
            if (data is null) return null;
            var all = data["artifacts"]!.AsArray();
            var replaced = all.Select(a => MaterialsJson.Text(a, "sourceArtifactId")).Where(id => id is not null).ToHashSet();
            var filtered = TaskMaterialsService.Filter(all, runId, executionId);
            return new JsonArray(filtered.Where(a => currentOnly != true || !replaced.Contains(MaterialsJson.Text(a, "id")))
                .Select(a => { var copy = a!.DeepClone().AsObject(); copy.Remove("content"); copy.Remove("reviewDetailsJson"); return (JsonNode)copy; }).ToArray());
        }));
        group.MapGet("/materials/artifacts/{artifactId:guid}", (Guid projectId, Guid taskId, Guid artifactId, Guid? snapshotId,
            TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct) => Execute(async () =>
        {
            if (snapshotId is null) return await reader.ReadArtifactAsync(projectId, taskId, artifactId, ct);
            var data = await Data(projectId, taskId, snapshotId, true, reader, service, ct);
            var artifact = data?["artifacts"]!.AsArray().SingleOrDefault(a => MaterialsJson.Text(a, "id") == artifactId.ToString());
            return artifact is null ? null : new JsonObject { ["artifact"] = artifact.DeepClone(), ["comments"] = new JsonArray(
                data!["comments"]!.AsArray().Where(c => MaterialsJson.Text(c, "artifactId") == artifactId.ToString()).Select(c => c!.DeepClone()).ToArray()) };
        }));
        group.MapGet("/materials/definitions", (Guid projectId, Guid taskId, Guid? snapshotId, Guid? runId,
            TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct) => Execute(async () =>
                (await Data(projectId, taskId, snapshotId, true, reader, service, ct)) is { } data
                    ? TaskMaterialsService.Filter(data["definitions"]!.AsArray(), runId, null) : null));
        group.MapGet("/materials/timeline", (Guid projectId, Guid taskId, Guid? snapshotId,
            TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct) => Execute(async () =>
                (await Data(projectId, taskId, snapshotId, true, reader, service, ct)) is { } data
                    ? new { data = data["history"], executions = data["executions"], logs = data["logs"], watermarks = data["watermarks"] } : null));
        group.MapPost("/material-snapshots", (Guid projectId, Guid taskId, MaterialSnapshotRequest request,
            TaskMaterialsReader reader, MaterialSnapshotStore store, CancellationToken ct) => ExecuteResult(async () =>
        {
            var data = await reader.ReadAsync(projectId, taskId, false, ct);
            if (data is null) return Results.NotFound();
            var snapshot = await store.QueueAsync(data, request.Profile, false, ct);
            return Results.Accepted($"/api/projects/{projectId}/tasks/{taskId}/material-snapshots/{snapshot.Id}", snapshot);
        }));
        group.MapGet("/material-snapshots", (Guid projectId, Guid taskId, TaskMaterialsReader reader,
            MaterialSnapshotStore store, CancellationToken ct) => Execute(async () =>
                await reader.ReadAsync(projectId, taskId, false, ct) is null ? null : await store.ListAsync(projectId, taskId, ct)));
        group.MapGet("/material-snapshots/{snapshotId:guid}", (Guid projectId, Guid taskId, Guid snapshotId,
            TaskMaterialsReader reader, MaterialSnapshotStore store, CancellationToken ct) => Execute(async () =>
                await reader.ReadAsync(projectId, taskId, false, ct) is null ? null : await store.GetAsync(projectId, taskId, snapshotId, ct)));
        group.MapDelete("/material-snapshots/{snapshotId:guid}", (Guid projectId, Guid taskId, Guid snapshotId,
            TaskMaterialsReader reader, MaterialSnapshotStore store, CancellationToken ct) => ExecuteResult(async () =>
                await reader.ReadAsync(projectId, taskId, false, ct) is null || !await store.DeleteAsync(projectId, taskId, snapshotId, ct)
                    ? Results.NotFound() : Results.NoContent()));
        group.MapGet("/material-snapshots/{snapshotId:guid}/download", (Guid projectId, Guid taskId, Guid snapshotId,
            TaskMaterialsReader reader, MaterialSnapshotStore store, CancellationToken ct) => ExecuteResult(async () =>
        {
            if (await reader.ReadAsync(projectId, taskId, false, ct) is null) return Results.NotFound();
            var snapshot = await store.GetAsync(projectId, taskId, snapshotId, ct);
            if (snapshot is null) return Results.NotFound();
            if (snapshot.Status is "queued" or "collecting") return Results.Conflict(new { error = "Сбор ещё выполняется." });
            var stream = await store.OpenDownloadAsync(snapshot, ct);
            return stream is null ? Results.Conflict(new { error = "ZIP не был успешно сформирован; проверьте статус и gaps снимка." })
                : Results.File(stream, "application/zip", $"task-{taskId}-materials-{snapshotId}.zip", enableRangeProcessing: true);
        }));
        return endpoints;
    }

    private static async Task<JsonObject?> Data(Guid project, Guid task, Guid? snapshot, bool content,
        TaskMaterialsReader reader, TaskMaterialsService service, CancellationToken ct)
    {
        var live = await reader.ReadAsync(project, task, content && snapshot is null, ct);
        if (live is null) return null;
        return snapshot is { } id ? await service.SnapshotDataAsync(project, task, id, "todograph.json", ct)
            : (JsonObject)MaterialsRedaction.Sanitize(live.Data);
    }
    private static Task<IResult> Execute<T>(Func<Task<T?>> read) where T : class => ExecuteResult(async () =>
        await read() is { } value ? Results.Json(value, MaterialsJson.Options) : Results.NotFound());
    private static async Task<IResult> ExecuteResult(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (InvalidOperationException) { return Results.Conflict(new { error = "Состояние материалов изменилось. Обновите запрос." }); }
        catch (MaterialSourceException error) { return Results.Json(new { source = "opencode", status = error.Status }, statusCode: error.Status == "missing" ? 404 : 503); }
        catch (JsonException) { return Results.Problem("Источник вернул некорректный JSON.", statusCode: 502); }
        catch (InvalidDataException) { return Results.Problem("Нарушена целостность сохранённого снимка; оригиналы не удаляются.", statusCode: 409); }
    }
}
