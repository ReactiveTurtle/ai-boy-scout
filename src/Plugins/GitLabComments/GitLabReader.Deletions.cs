using System.Net;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed record GitLabAccountView(long Id, string Revision);
public sealed partial class GitLabReader
{
    public async Task<GitLabAccountView> ReadAccountAsync(Guid projectId, CancellationToken token)
    {
        var access = await connection.CaptureAsync(projectId, token);
        if (access.Server is null || !access.Authenticated) throw new InvalidOperationException("Настройте аккаунт GitLab.");
        var id = await ReplyAccountAsync(access, token);
        await connection.DemandRevisionAsync(projectId, access.Revision, token);
        return new(id, access.Revision);
    }
    internal async Task DeleteOwnNoteAsync(GitLabAccess access, ReviewSnapshot snapshot, string discussionId, long noteId, Guid requestId, CancellationToken token)
    {
        var address = access.Address(snapshot.Url);
        var endpoint = new Uri(access.Server!, "api/v4/projects/" + Uri.EscapeDataString(address.Project) + "/merge_requests/" + address.Iid +
            "/discussions/" + Uri.EscapeDataString(discussionId) + "/notes/" + noteId);
        using var request = new HttpRequestMessage(HttpMethod.Delete, endpoint);
        using var response = await connection.SendAsync(access, request, token, requestId);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests)
            throw new NoteDeleteRejectedException($"GitLab отклонил удаление (HTTP {(int)response.StatusCode}). Обновите обсуждение и проверьте права аккаунта/токен api.");
        if (response.StatusCode != HttpStatusCode.NoContent) throw new InvalidOperationException("GitLab не подтвердил удаление.");
    }
}
