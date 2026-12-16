using System.Text.Json;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed record KnownMrView(string Url, string TargetProject, long TargetProjectId, long Iid, string State, bool? Draft,
    long? SourceProjectId, string? SourceProject, string SourceBranch, string SourceStatus, int? SourceHttpStatus,
    string ConnectionRevision, DateTimeOffset ObservedAt);

internal sealed class KnownMrFailure(string code, string message, int? upstreamStatus = null) : Exception(message)
{
    internal string Code { get; } = code;
    internal int? UpstreamStatus { get; } = upstreamStatus;
}

internal sealed class KnownMrLookup(IPluginProjectContext projects, GitLabConnection connection, GitLabReader reader, IPluginProjectSettings settings)
{
    internal async Task<KnownMrView> Read(Guid project, string url, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await projects.RepositoryAsync(project, budget.Token);
            await Enabled();
            var access = await connection.CaptureAsync(project, budget.Token);
            var address = access.Address(url); // Configured origin only; credentials/query rejected, fragments canonicalized away.
            var result = await reader.ReadKnownMr(access, address, budget.Token);
            await connection.DemandRevisionAsync(project, access.Revision, budget.Token);
            await Enabled();
            return result with { ObservedAt = DateTimeOffset.UtcNow };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new KnownMrFailure("GitLabLookupTimeout", "Не удалось завершить чтение MR за 30 секунд. Повторите после восстановления доступа; отсутствие MR не подтверждено."); }

        async Task Enabled()
        {
            if ((await settings.DisabledAsync(project, budget.Token)).Contains("gitlab-mr-search")) throw new UnauthorizedAccessException("Поиск MR отключён для проекта; чтение не применяется.");
        }
    }
}

public sealed partial class GitLabReader
{
    internal async Task<KnownMrView> ReadKnownMr(GitLabAccess access, (string Url, string Project, long Iid) address, CancellationToken token)
    {
        long bytes = 0;
        try
        {
            var projectEndpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project));
            var target = await Get(projectEndpoint); DemandSuccess(target.Status);
            var (targetId, targetPath) = Project(target.Data);
            if (targetPath != address.Project) throw Invalid();
            var mr = await Get(new Uri(projectEndpoint.AbsoluteUri + "/merge_requests/" + address.Iid)); DemandSuccess(mr.Status);
            var root = mr.Data;
            if (Number(root, "iid") != address.Iid || Number(root, "project_id") != targetId || Number(root, "target_project_id") != targetId ||
                access.Address(Required(root, "web_url")).Url != address.Url) throw Invalid();
            var state = Required(root, "state");
            if (state is not ("opened" or "closed" or "merged" or "locked")) throw Invalid();
            var branch = Required(root, "source_branch");
            var sourceValue = root.GetProperty("source_project_id");
            long? sourceId = sourceValue.ValueKind == JsonValueKind.Null ? null : Number(root, "source_project_id");
            bool? draft = root.TryGetProperty("draft", out var flag) || root.TryGetProperty("work_in_progress", out flag)
                ? flag.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
            string? sourcePath = null; var sourceStatus = "Unknown"; int? sourceHttpStatus = null;
            if (sourceId == targetId) { sourcePath = targetPath; sourceStatus = "Available"; sourceHttpStatus = 200; }
            else if (sourceId is { } id)
            {
                var source = await Get(new Uri(access.Server!, "api/v4/projects/" + id));
                sourceHttpStatus = source.Status;
                if (source.Status == 200)
                {
                    var identity = Project(source.Data);
                    if (identity.Id != id) throw Invalid();
                    sourcePath = identity.Path; sourceStatus = "Available";
                }
                else sourceStatus = "Unavailable"; // 404 does not prove deletion; keep MR and source ID.
            }
            return new(address.Url, targetPath, targetId, address.Iid, state, draft, sourceId, sourcePath, branch,
                sourceStatus, sourceHttpStatus, access.Revision, DateTimeOffset.UtcNow);
        }
        catch (KnownMrFailure) { throw; }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        { throw Invalid(); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { throw new KnownMrFailure("GitLabLookupUnavailable", "Чтение MR не подтверждено. Проверьте подключение и read_api; пустой результат не подставлялся."); }

        (long Id, string Path) Project(JsonElement root)
        {
            var id = Number(root, "id"); var path = Required(root, "path_with_namespace");
            var projectAddress = access.Address(Required(root, "web_url").TrimEnd('/') + "/-/merge_requests/1");
            if (projectAddress.Project != path) throw Invalid();
            return (id, path);
        }
        async Task<(int Status, JsonElement Data)> Get(Uri uri)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await connection.SendAsync(access, request, token);
            if (!response.IsSuccessStatusCode) return ((int)response.StatusCode, default);
            using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(token);
            var chunk = new byte[16384]; int count;
            while ((count = await stream.ReadAsync(chunk, token)) > 0)
            {
                bytes += count;
                if (buffer.Length + count > 4 * 1024 * 1024 || bytes > 12 * 1024 * 1024) throw Invalid();
                buffer.Write(chunk, 0, count);
            }
            using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
            return ((int)response.StatusCode, document.RootElement.Clone());
        }
    }
    private static long Number(JsonElement root, string name) => root.GetProperty(name).TryGetInt64(out var value) && value > 0 ? value : throw Invalid();
    private static void DemandSuccess(int status)
    {
        if (status != 200) throw new KnownMrFailure("GitLabMrUnavailable", "GitLab вернул HTTP " + status + ". Проверьте read_api, доступ к проекту и MR; отсутствие или удаление MR не подтверждено.", status);
    }
    private static KnownMrFailure Invalid() => new("GitLabLookupCompatibility", "GitLab вернул неполные либо несовпадающие данные MR/репозитория. Соответствие не подтверждено; повторите после проверки совместимости API.");
}
