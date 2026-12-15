using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class GitLabAccess(Guid projectId, JsonNode view) : GitLabAddress(NormalizeServer(view["serverUrl"]?.GetValue<string>()))
{
    public Guid ProjectId { get; } = projectId;
    public string Revision { get; } = view["revision"]!.GetValue<string>();
    public bool Authenticated { get; } = view["authenticated"]!.GetValue<bool>();
    public bool AllowWrites { get; } = view["readOnly"]?.GetValue<bool>() == false;
    public bool AllowResolveDiscussions { get; } = view["allowResolveDiscussions"]?.GetValue<bool>() == true;
    public bool AllowDeleteOwnNotes { get; } = view["allowDeleteOwnNotes"]?.GetValue<bool>() == true;
}

public sealed class GitLabConnection(IPluginPublicApi api)
{
    private const string Owner = "gitlab-connection";
    private static JsonNode Result(JsonObject response) => response["statusCode"]?.GetValue<int>() == 200 && response["body"] is { } data
        ? data : throw new InvalidOperationException(response["body"]?["error"]?.GetValue<string>() ?? "Проверьте подключение GitLab проекта и повторите чтение.");

    public async Task<GitLabAccess> CaptureAsync(Guid projectId, CancellationToken token)
    {
        var view = Result(await api.ReadAsync(Owner, "connection", "1.0", projectId, new(), token));
        if (view["error"] is { } error) throw new InvalidOperationException(error.GetValue<string>());
        return new(projectId, view);
    }

    public async Task DemandRevisionAsync(Guid projectId, string expected, CancellationToken token)
    {
        if ((await CaptureAsync(projectId, token)).Revision != expected)
            throw new InvalidOperationException("Подключение GitLab изменилось. Перечитайте настройку; прежний результат не применён.");
    }

    internal async Task<HttpResponseMessage> SendAsync(GitLabAccess access, HttpRequestMessage request, CancellationToken token, Guid? requestId = null)
    {
        var root = new Uri(access.Server!, "api/v4/");
        var uri = request.RequestUri!;
        if (!uri.AbsoluteUri.StartsWith(root.AbsoluteUri, StringComparison.Ordinal)) throw new InvalidOperationException("Сервер GitLab изменился.");
        var args = new JsonObject { ["revision"] = access.Revision, ["resource"] = uri.AbsoluteUri[root.AbsoluteUri.Length..] };
        JsonNode data;
        if (request.Method == HttpMethod.Get)
            data = Result(await api.ReadAsync(Owner, "read", "1.0", access.ProjectId, args, token));
        else
        {
            args["requestId"] = requestId?.ToString("D") ?? throw new InvalidOperationException("Требуется идентификатор действия.");
            args["method"] = request.Method.Method;
            if (request.Content != null) args["content"] = await request.Content.ReadAsStringAsync(token);
            using var input = JsonDocument.Parse(args.ToJsonString());
            data = Result(await api.CommandAsync(Owner, "send", "1.0", access.ProjectId, new(), input.RootElement, token));
        }
        var response = new HttpResponseMessage((HttpStatusCode)data["status"]!.GetValue<int>())
        { Content = new ByteArrayContent(Convert.FromBase64String(data["data"]!.GetValue<string>())) };
        if (data["nextPage"] is { } next) response.Headers.Add("X-Next-Page", next.GetValue<string>());
        return response;
    }
}
