using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader
{
    /// <summary>Immutable GitLab version, never a guessed local worktree/HEAD or another MR.</summary>
    public async Task<ReviewDiff> ReviewDiffAsync(Guid projectId, ReviewSnapshot snapshot, Discussion discussion, CancellationToken token,
        string? originalBase = null, string? originalStart = null)
    {
        var access = await connection.CaptureAsync(projectId, token);
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(45));
            var address = access.Address(snapshot.Url);
            var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/merge_requests/" + address.Iid + "/versions");
            var versions = await Read(new Uri(endpoint.AbsoluteUri + "?per_page=100&page=1"), budget.Token);
            if (versions.ValueKind != JsonValueKind.Array || versions.GetArrayLength() > 100) return Gap("GitLab не вернул ограниченный список редакций Diff.");
            var candidates = versions.EnumerateArray().Where(item => item.GetProperty("head_commit_sha").GetString() == snapshot.HeadSha &&
                (originalBase is null || item.GetProperty("base_commit_sha").GetString() == originalBase) &&
                (originalStart is null || item.GetProperty("start_commit_sha").GetString() == originalStart))
                .OrderByDescending(item => item.GetProperty("id").GetInt64()).ToArray();
            if (candidates.Length == 0) return Gap("Среди первых 100 редакций нет Diff с закреплённым SHA MR; другой HEAD не подставляется.");
            var version = candidates[0].GetProperty("id").GetInt64();
            if (version <= 0) return Gap("GitLab вернул некорректный Diff version ID.");
            var details = await Read(new Uri(endpoint.AbsoluteUri + "/" + version + "?unidiff=true"), budget.Token);
            if (details.GetProperty("id").GetInt64() != version || details.GetProperty("head_commit_sha").GetString() != snapshot.HeadSha ||
                details.GetProperty("base_commit_sha").GetString() != candidates[0].GetProperty("base_commit_sha").GetString() ||
                details.GetProperty("start_commit_sha").GetString() != candidates[0].GetProperty("start_commit_sha").GetString())
                return Gap("Адрес/SHAs версии Diff изменились; чужая версия не используется.");
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var note in discussion.Notes)
                if (note.Position is { } position)
                    foreach (var key in new[] { "old_path", "new_path" })
                        if (position.TryGetProperty(key, out var path) && path.ValueKind == JsonValueKind.String && path.GetString() is { Length: > 0 } value) paths.Add(value);
            var files = new List<ReviewDiffFile>(); var characters = 0;
            foreach (var item in details.GetProperty("diffs").EnumerateArray())
            {
                var oldPath = Required(item, "old_path"); var newPath = Required(item, "new_path");
                if (paths.Count > 0 && !paths.Contains(oldPath) && !paths.Contains(newPath)) continue;
                var patch = item.GetProperty("diff").GetString() ?? "";
                characters += oldPath.Length + newPath.Length + patch.Length;
                if (characters > 60000 || files.Count >= 100) return Gap("Нужный Diff превышает 60000 символов/100 файлов. Он не обрезан и не выдан за полный.");
                files.Add(new(oldPath, newPath, patch, Flag(item, "new_file"), Flag(item, "deleted_file"), Flag(item, "renamed_file"),
                    Flag(item, "collapsed"), Flag(item, "too_large")));
            }
            if (files.Count == 0) return Gap(paths.Count > 0 ? "В закреплённом Diff нет исходных путей замечания. Строки не переназначены." : "GitLab вернул пустой Diff; кода для проверки нет.");
            var complete = details.GetProperty("state").GetString() == "collected" && files.All(file => !file.Collapsed && !file.TooLarge && file.Diff.Length > 0);
            return new(complete ? "Ready" : "Limited", complete ? null : "GitLab сообщил неполный/metadata-only Diff (state, collapsed, too_large или пустой patch). Невидимый код не проверен.",
                version, snapshot.HeadSha, Required(details, "base_commit_sha"), Required(details, "start_commit_sha"), files);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException or FormatException)
        { return Gap("Diff GitLab недоступен или некорректен. Можно разобрать текст обсуждения, но нельзя подтвердить отсутствующий код."); }

        static ReviewDiff Gap(string warning) => new("Unavailable", warning, null, null, null, null, []);
        static bool Flag(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        async Task<JsonElement> Read(Uri uri, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            using var response = await connection.SendAsync(access, request, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Diff GitLab недоступен.");
            using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(ct); var chunk = new byte[16384]; int length;
            while ((length = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + length > 4 * 1024 * 1024) throw new InvalidOperationException("Diff GitLab превышает 4 МиБ.");
                buffer.Write(chunk, 0, length);
            }
            using var json = JsonDocument.Parse(buffer.ToArray()); return json.RootElement.Clone();
        }
    }
}
