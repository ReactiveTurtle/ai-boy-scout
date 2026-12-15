using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

/// <summary>GET-only synchronization and an explicitly guarded reply path to a pinned instance. No redirects or remote pagination URLs.</summary>
public sealed partial class GitLabReader(GitLabConnection connection)
{
    public async Task<ReviewSnapshot> ReadAsync(Guid projectId, string url, CancellationToken token, long? expectedSourceProjectId = null)
    {
        try
        {
            var access = await connection.CaptureAsync(projectId, token);
            var snapshot = await ReadCoreAsync(url, access, token, expectedSourceProjectId);
            await connection.DemandRevisionAsync(projectId, access.Revision, token);
            return snapshot;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new InvalidOperationException("Истекло ожидание GitLab; прежние данные сохранены."); }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or FormatException)
        { throw new InvalidOperationException("GitLab недоступен или вернул неполные данные; прежние данные сохранены."); }
    }
    private async Task<ReviewSnapshot> ReadCoreAsync(string url, GitLabAccess access, CancellationToken token, long? expectedSourceProjectId = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromSeconds(90)); token = budget.Token;
        var address = access.Address(url);
        var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/merge_requests/" + address.Iid);
        var bytes = 0L;
        var before = await Read(endpoint);
        DemandMr(before.Data);
        var discussions = new List<Discussion>(); var ids = new HashSet<string>(StringComparer.Ordinal); var noteIds = new HashSet<long>();
        for (var page = 1; ; page++)
        {
            if (page > 100) throw new InvalidOperationException("Больше 100 страниц обсуждений. Неполный снимок не применяется.");
            var response = await Read(new Uri(endpoint.AbsoluteUri + "/discussions?per_page=100&page=" + page));
            if (response.Data.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("GitLab не вернул массив обсуждений.");
            foreach (var item in response.Data.EnumerateArray())
            {
                var id = Required(item, "id");
                if (id.Length > 200 || !ids.Add(id)) throw new InvalidOperationException("Повторный или недопустимый discussion ID; снимок не применяется.");
                var notes = new List<ReviewNote>();
                foreach (var note in item.GetProperty("notes").EnumerateArray())
                {
                    if (note.GetProperty("system").GetBoolean()) continue;
                    var noteId = note.GetProperty("id").GetInt64();
                    if (noteId <= 0 || !noteIds.Add(noteId)) throw new InvalidOperationException("Повторный или недопустимый note ID.");
                    var author = note.GetProperty("author"); var body = note.GetProperty("body").GetString() ?? throw new InvalidOperationException("Нет текста заметки.");
                    var resolvable = note.TryGetProperty("resolvable", out var canResolve) && canResolve.ValueKind == JsonValueKind.True;
                    notes.Add(new(noteId, author.GetProperty("id").GetInt64(), Required(author, "username"), body,
                        note.GetProperty("created_at").GetDateTimeOffset(), note.GetProperty("updated_at").GetDateTimeOffset(), resolvable,
                        resolvable ? note.GetProperty("resolved").GetBoolean() : null,
                        note.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Object ? position.Clone() : null));
                }
                if (notes.Count == 0) continue; // System notes are not actionable human comments.
                var ordered = notes.OrderBy(note => note.CreatedAt).ThenBy(note => note.Id).ToArray();
                var resolvableNotes = ordered.Where(note => note.Resolvable).ToArray();
                // Resolution changes are external state, not a new edition of the comment text.
                var version = PluginGit.Digest(JsonSerializer.Serialize(ordered.Select(note => new NoteFingerprint(
                    note.Id, note.AuthorId, note.Author, note.Body, note.CreatedAt, note.UpdatedAt, note.Position)).ToArray(), CommentsJson.General));
                discussions.Add(new(id, version, resolvableNotes.Length == 0 ? null : resolvableNotes.All(note => note.Resolved == true), ordered));
            }
            if (response.NextPage is { Length: > 0 } next)
            {
                if (!int.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number != page + 1)
                    throw new InvalidOperationException("Некорректная пагинация GitLab; неполные данные не применены.");
            }
            else if (response.HasNextHeader || response.Data.GetArrayLength() < 100) break;
            // Missing pagination headers on a full page: conservatively request one more page.
        }
        var after = await Read(endpoint); DemandMr(after.Data);
        if (MrIdentity(before.Data) != MrIdentity(after.Data)) throw new InvalidOperationException("MR изменился во время чтения. Повторите синхронизацию.");
        var mr = after.Data;
        return new(address.Url, mr.GetProperty("project_id").GetInt64(), address.Iid, Required(mr, "title"), Required(mr, "state"),
            Required(mr, "source_branch"), Required(mr, "target_branch"), Required(mr, "sha"), DateTimeOffset.UtcNow,
            discussions.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray());

        void DemandMr(JsonElement mr)
        {
            if (expectedSourceProjectId is { } expected && (mr.GetProperty("project_id").GetInt64() != expected ||
                mr.GetProperty("source_project_id").ValueKind != JsonValueKind.Number || mr.GetProperty("source_project_id").GetInt64() != expected || Required(mr, "state") != "opened"))
                throw new InvalidOperationException("Найденный MR больше не открыт или его исходный проект изменился. Автоподключение отменено; укажите MR вручную.");
            if (mr.GetProperty("iid").GetInt64() != address.Iid || mr.GetProperty("project_id").GetInt64() <= 0 ||
                access.Address(Required(mr, "web_url")).Url != address.Url)
                throw new InvalidOperationException("GitLab вернул другой MR; снимок не применяется.");
        }
        static string MrIdentity(JsonElement mr) => string.Join('\0', new[] { "project_id", "iid", "web_url", "source_branch", "target_branch", "sha", "state" }.Select(key => mr.GetProperty(key).ToString()));
        async Task<(JsonElement Data, string? NextPage, bool HasNextHeader)> Read(Uri uri)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await connection.SendAsync(access, request, token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"GitLab HTTP {(int)response.StatusCode}. Проверьте доступ/read_api, URL или лимит запросов. Прежние данные сохранены.");
            if (response.Content.Headers.ContentLength > 4 * 1024 * 1024) throw new InvalidOperationException("Страница GitLab больше 4 МиБ.");
            using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(token); var chunk = new byte[16384]; int length;
            while ((length = await stream.ReadAsync(chunk, token)) > 0)
            {
                bytes += length;
                if (buffer.Length + length > 4 * 1024 * 1024 || bytes > 16 * 1024 * 1024) throw new InvalidOperationException("Лимит снимка GitLab превышен; данные не обрезаны и не применены.");
                buffer.Write(chunk, 0, length);
            }
            using var document = JsonDocument.Parse(buffer.ToArray());
            var hasHeader = response.Headers.TryGetValues("X-Next-Page", out var values);
            return (document.RootElement.Clone(), hasHeader ? values!.Single().Trim() : null, hasHeader);
        }
    }
    private static string Required(JsonElement item, string name) => item.GetProperty(name).GetString() is { Length: > 0 } value
        ? value : throw new InvalidOperationException("В GitLab ответе отсутствует " + name + ".");
}

