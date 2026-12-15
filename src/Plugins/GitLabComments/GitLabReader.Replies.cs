using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader
{
    internal async Task<ReviewSnapshot> ReadForReplyAsync(Guid projectId, string url, GitLabAccess access, CancellationToken token)
    {
        var snapshot = await ReadCoreAsync(url, access, token);
        await connection.DemandRevisionAsync(projectId, access.Revision, token);
        return snapshot;
    }
    internal async Task<long> ReplyAccountAsync(GitLabAccess access, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(access.Server!, "api/v4/user"));
        using var response = await connection.SendAsync(access, request, token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Не удалось подтвердить аккаунт GitLab. Ответ не отправлен.");
        var data = await ReplyJson(response, token);
        var id = data.GetProperty("id").GetInt64();
        if (id <= 0 || string.IsNullOrWhiteSpace(data.GetProperty("username").GetString())) throw new InvalidOperationException("GitLab не подтвердил автора ответа.");
        return id;
    }
    internal async Task<long> PostReplyAsync(GitLabAccess access, ReviewSnapshot snapshot, string discussionId, string body, long actor, Guid requestId, CancellationToken token)
    {
        var address = access.Address(snapshot.Url);
        var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/merge_requests/" + address.Iid +
            "/discussions/" + Uri.EscapeDataString(discussionId) + "/notes");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(new System.Text.Json.Nodes.JsonObject { ["body"] = body }, options: CommentsJson.Options) };
        using var response = await connection.SendAsync(access, request, token, requestId);
        // A server error/redirect is NOT evidence that the note wasn't created.
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests)
            throw new ReplyRejectedException($"GitLab отклонил ответ (HTTP {(int)response.StatusCode}). Проверьте права аккаунта и токен api. Черновик сохранён.");
        if (response.StatusCode != HttpStatusCode.Created) throw new InvalidOperationException("GitLab не подтвердил создание ответа.");
        var note = await ReplyJson(response, token);
        var id = note.GetProperty("id").GetInt64();
        if (id <= 0 || note.GetProperty("author").GetProperty("id").GetInt64() != actor || note.GetProperty("system").GetBoolean())
            throw new InvalidOperationException("GitLab вернул неподтверждённый ответ.");
        // GitLab can normalize Markdown; text equality is not an identity check.
        return id;
    }
    private static async Task<JsonElement> ReplyJson(HttpResponseMessage response, CancellationToken token)
    {
        using var buffer = new MemoryStream(); await using var stream = await response.Content.ReadAsStreamAsync(token); var chunk = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        { if (buffer.Length + count > 256 * 1024) throw new InvalidOperationException("Ответ GitLab превышает допустимый размер."); buffer.Write(chunk, 0, count); }
        using var document = JsonDocument.Parse(buffer.ToArray()); return document.RootElement.Clone();
    }
}
