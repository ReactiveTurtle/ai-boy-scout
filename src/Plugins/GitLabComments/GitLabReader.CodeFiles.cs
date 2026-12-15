using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader
{
    internal async Task<CodeText> CodeFileAsync(Guid projectId, ReviewSnapshot snapshot, string path, string sha, CancellationToken token)
    {
        if (!CodeText.SafePath(path) || !CodeText.Sha(sha)) return CodeText.Unknown(path, sha, "Нет безопасного пути или полного SHA.");
        var access = await connection.CaptureAsync(projectId, token);
        try
        {
            var address = access.Address(snapshot.Url);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(15));
            var uri = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/repository/files/" + Uri.EscapeDataString(path) + "?ref=" + sha);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            using var response = await connection.SendAsync(access, request, budget.Token);
            // 404 may also hide access failures: it never proves that the file was deleted.
            if (!response.IsSuccessStatusCode) return CodeText.Unknown(path, sha, "GitLab не подтвердил исходный файл: проверьте доступ и наличие версии. Удаление не доказано.");
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            using var buffer = new MemoryStream(); var chunk = new byte[16384]; int size;
            while ((size = await stream.ReadAsync(chunk, budget.Token)) > 0)
            {
                if (buffer.Length + size > 2 * 1024 * 1024) return CodeText.Unknown(path, sha, "Ответ GitLab превышает лимит; код не обрезан.");
                buffer.Write(chunk, 0, size);
            }
            using var json = JsonDocument.Parse(buffer.ToArray()); var root = json.RootElement;
            if (root.GetProperty("file_path").GetString() != path || root.GetProperty("commit_id").GetString() != sha || root.GetProperty("encoding").GetString() != "base64" || root.GetProperty("size").GetInt64() > CodeText.MaxBytes)
                return CodeText.Unknown(path, sha, "Адрес/редакция/размер исходного файла GitLab не подтверждены.");
            var bytes = Convert.FromBase64String(root.GetProperty("content").GetString()!);
            if (bytes.Length != root.GetProperty("size").GetInt64() || bytes.Length > CodeText.MaxBytes)
                return CodeText.Unknown(path, sha, "Размер содержимого GitLab не подтверждён.");
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            return CodeText.Ready(path, sha, CodeText.Utf8.GetString(bytes));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or OperationCanceledException)
        { return CodeText.Unknown(path, sha, "Исходный файл недоступен, нетекстовый или изменился доступ. Сопоставление не подтверждено."); }
    }
}
