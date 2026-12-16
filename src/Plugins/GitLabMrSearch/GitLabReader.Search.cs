using System.Globalization;
using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader(GitLabConnection connection)
{
    private static string Required(JsonElement item, string name) => item.GetProperty(name).GetString() is { Length: > 0 } value
        ? value : throw new InvalidOperationException("В GitLab ответе отсутствует " + name + ".");

    public async Task<IReadOnlyList<MrCandidate>> FindBranchAsync(GitLabAccess access, string project, string branch, CancellationToken token)
    {
        try
        {
            var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(project));
            long bytes = 0;
            var repository = await Read(endpoint);
            var projectId = repository.Data.GetProperty("id").GetInt64();
            if (projectId <= 0 || Required(repository.Data, "path_with_namespace") != project)
                throw new InvalidOperationException("GitLab вернул другой репозиторий. Укажите URL MR вручную.");
            var found = new List<MrCandidate>(); var ids = new HashSet<long>();
            for (var page = 1; ; page++)
            {
                if (page > 20) throw new InvalidOperationException("Больше 20 страниц MR ветки. Неполный результат не применяется; укажите URL MR вручную.");
                var response = await Read(new Uri(endpoint.AbsoluteUri + "/merge_requests?scope=all&state=all&source_branch=" + Uri.EscapeDataString(branch) + "&per_page=100&page=" + page));
                if (response.Data.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("GitLab не вернул список MR. Укажите URL вручную или повторите загрузку.");
                foreach (var item in response.Data.EnumerateArray())
                {
                    var address = access.Address(Required(item, "web_url"));
                    var iid = item.GetProperty("iid").GetInt64();
                    if (address.Project != project || address.Iid != iid || item.GetProperty("project_id").GetInt64() != projectId || !ids.Add(iid))
                        throw new InvalidOperationException("GitLab вернул несовпадающий или повторный MR; результат поиска не применяется.");
                    // A fork can reuse the same branch name in this target project.
                    if (item.GetProperty("source_project_id").ValueKind == JsonValueKind.Null || item.GetProperty("source_project_id").GetInt64() != projectId || Required(item, "source_branch") != branch) continue;
                    var state = Required(item, "state");
                    if (state is not ("opened" or "closed" or "merged" or "locked")) throw new InvalidOperationException("Неизвестное состояние MR; результат поиска не применяется.");
                    // Older GitLab versions expose only work_in_progress. Missing flags don't prove readiness for review.
                    bool? draft = item.TryGetProperty("draft", out var flag) || item.TryGetProperty("work_in_progress", out flag)
                        ? flag.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
                        : null;
                    found.Add(new(address.Url, project, projectId, iid, Required(item, "title"), state, branch, Required(item, "target_branch"), draft));
                }
                if (response.HasNextHeader && string.IsNullOrEmpty(response.NextPage)) break;
                if (response.NextPage is { Length: > 0 } next)
                {
                    if (!int.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number != page + 1)
                        throw new InvalidOperationException("Некорректная пагинация GitLab; неполный поиск не применяется.");
                }
                else if (response.Data.GetArrayLength() < 100) break;
            }
            return found;

            async Task<(JsonElement Data, string? NextPage, bool HasNextHeader)> Read(Uri uri)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await connection.SendAsync(access, request, token);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Поиск GitLab: HTTP {(int)response.StatusCode}. Проверьте подключение/read_api и доступ к репозиторию; можно указать URL MR вручную.");
                using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(token); var chunk = new byte[16384]; int count;
                while ((count = await stream.ReadAsync(chunk, token)) > 0)
                {
                    bytes += count;
                    if (buffer.Length + count > 4 * 1024 * 1024 || bytes > 16 * 1024 * 1024) throw new InvalidOperationException("Лимит поиска GitLab превышен; неполные результаты не показаны. Укажите URL MR вручную.");
                    buffer.Write(chunk, 0, count);
                }
                using var document = JsonDocument.Parse(buffer.ToArray());
                var hasHeader = response.Headers.TryGetValues("X-Next-Page", out var values);
                return (document.RootElement.Clone(), hasHeader ? values!.Single().Trim() : null, hasHeader);
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or FormatException)
        { throw new InvalidOperationException("GitLab недоступен или вернул неполные данные поиска. Проверьте подключение или укажите URL MR вручную."); }
    }
}
