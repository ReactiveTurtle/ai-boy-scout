using System.Net;
using System.Net.Http.Json;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed partial class GitLabReader
{
    internal async Task ResolveAsync(GitLabAccess access, ReviewSnapshot snapshot, string discussionId, bool resolved, Guid requestId, CancellationToken token)
    {
        var address = access.Address(snapshot.Url);
        var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/merge_requests/" + address.Iid + "/discussions/" + Uri.EscapeDataString(discussionId));
        using var request = new HttpRequestMessage(HttpMethod.Put, endpoint) { Content = JsonContent.Create(new System.Text.Json.Nodes.JsonObject { ["resolved"] = resolved }, options: CommentsJson.Options) };
        using var response = await connection.SendAsync(access, request, token, requestId);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests)
            throw new ResolutionRejectedException($"GitLab отклонил изменение обсуждения (HTTP {(int)response.StatusCode}). Проверьте scope api и права аккаунта. Автоматического повтора нет.");
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Исход изменения GitLab не подтверждён.");
        var result = await ReplyJson(response, token);
        if (result.GetProperty("id").GetString() != discussionId || result.GetProperty("notes").GetArrayLength() == 0)
            throw new IOException("GitLab вернул другое обсуждение либо неполные данные.");
        var notes = result.GetProperty("notes").EnumerateArray().Where(note => note.TryGetProperty("resolvable", out var can) && can.ValueKind == System.Text.Json.JsonValueKind.True).ToArray();
        if (notes.Length == 0 || notes.Any(note => note.GetProperty("resolved").GetBoolean() != resolved))
            throw new IOException("GitLab не подтвердил требуемый статус обсуждения.");
    }
}
public sealed class ResolutionRejectedException(string message) : InvalidOperationException(message);
