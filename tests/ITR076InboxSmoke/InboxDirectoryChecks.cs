using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;

internal static class InboxDirectoryChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "inbox-directory", Guid.NewGuid().ToString("N")))).FullName;
        using var wire = new Wire(root);
        using var http = new HttpClient(wire);
        var client = new OpenCodeSessionClient(http, Options.Create(new OpenCodeServerOptions()));
        var items = await client.ListPendingInboxItemsAsync([], default);
        if (items.Count != 2 || items.Any(item => item.SessionId == "ses_deleted") || items.Any(item => item.ProjectDirectory != root))
            throw new Exception("Deleted session was exposed, or origin directory was lost after failed/empty metadata.");
        var permission = items.Single(item => item.Kind == "Permission");
        var question = items.Single(item => item.Kind == "Question");
        await client.ReplyToPermissionAsync(permission.Id, "", "reject", default);
        await client.ReplyToQuestionAsync(question.Id, "", [["Test answer"]], default);
        await client.RejectQuestionAsync(question.Id, "", default);
        if (wire.Replies.Count != 3 || wire.Replies.Any(uri => uri.Query.Length != 0))
            throw new Exception("Native request reply still depends on project directory.");
        try { await client.ReplyToPermissionAsync("legacy_request", "", "reject", default); throw new Exception("Legacy directory requirement was bypassed."); }
        catch (ArgumentException error) when (error.ParamName == "directory") { }
        Console.WriteLine("PASS: 404 sessions excluded; 503/empty session metadata retains origin directory; native permission/question/reject use encoded identity without directory; legacy validation unchanged.");
    }

    private sealed class Wire(string root) : HttpMessageHandler
    {
        public List<Uri> Replies = [];
        private static string Id(string session, string id) => "v2_" + WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(session + "\n" + id));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post) { Replies.Add(request.RequestUri); return Task.FromResult(Json(true)); }
            var response = path switch
            {
                "/project" => Json(new[] { new { id = "fixture", worktree = root, sandboxes = Array.Empty<string>() } }),
                "/permission" => Json(new[] { new { id = Id("ses_live", "per_live"), sessionID = "ses_live", permission = "read", patterns = new[] { root }, metadata = new { }, always = Array.Empty<string>(), tool = new { messageID = "msg", callID = "call" } },
                    new { id = Id("ses_deleted", "per_deleted"), sessionID = "ses_deleted", permission = "read", patterns = new[] { root }, metadata = new { }, always = Array.Empty<string>(), tool = new { messageID = "msg", callID = "call" } } }),
                "/question" => Json(new[] { new { id = Id("ses_no_directory", "frm_fixture"), sessionID = "ses_no_directory", questions = Array.Empty<object>() } }),
                "/session/ses_deleted" => new(HttpStatusCode.NotFound),
                "/session/ses_live" => new(HttpStatusCode.ServiceUnavailable),
                "/session/ses_no_directory" => Json(new { id = "ses_no_directory", title = "No metadata directory", directory = "" }),
                _ => throw new Exception("Unexpected request " + request.RequestUri),
            };
            return Task.FromResult(response);
        }
        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }
}
