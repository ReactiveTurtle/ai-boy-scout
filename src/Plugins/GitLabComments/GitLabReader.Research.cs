using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader
{
    internal async Task<string[]> ResearchFilesAsync(Guid projectId, ReviewSnapshot snapshot, CancellationToken token)
    {
        if (!CodeText.Sha(snapshot.HeadSha)) throw new ArgumentException("Нет полного published SHA.");
        var access = await connection.CaptureAsync(projectId, token); var address = access.Address(snapshot.Url);
        var paths = new HashSet<string>(StringComparer.Ordinal); long bytes = 0;
        for (var page = 1; page <= 100; page++)
        {
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            var uri = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/repository/tree?recursive=true&per_page=100&page=" + page + "&ref=" + snapshot.HeadSha);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await connection.SendAsync(access, request, token);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Не удалось прочитать дерево закреплённого MR в GitLab. Проверьте подключение/доступ; другой ref не подставляется.");
            using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(token); var chunk = new byte[16384]; int size;
            while ((size = await stream.ReadAsync(chunk, token)) > 0)
            {
                bytes += size;
                if (buffer.Length + size > 4 * 1024 * 1024 || bytes > 16 * 1024 * 1024) throw new InvalidOperationException("Дерево GitLab превышает лимит; неполный список не используется.");
                buffer.Write(chunk, 0, size);
            }
            using var json = JsonDocument.Parse(buffer.ToArray()); var entries = json.RootElement;
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 100) throw new InvalidOperationException("Неверное дерево GitLab.");
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.GetProperty("type").GetString() != "blob" || entry.GetProperty("mode").GetString() is not ("100644" or "100755")) continue;
                var path = entry.GetProperty("path").GetString();
                if (!CodeText.SafePath(path) || !paths.Add(path!)) throw new InvalidOperationException("Небезопасный/повторный путь дерева GitLab.");
            }
            var hasHeader = response.Headers.TryGetValues("X-Next-Page", out var values);
            var next = hasHeader ? values!.Single().Trim() : null;
            if (next is { Length: > 0 } && (!int.TryParse(next, out var number) || number != page + 1)) throw new InvalidOperationException("Некорректная пагинация дерева GitLab.");
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            if (hasHeader && next == "" || !hasHeader && entries.GetArrayLength() < 100) return paths.ToArray();
        }
        throw new InvalidOperationException("Дерево превышает 100 страниц; неполный поиск не доказывает отсутствие кода.");
    }
}
