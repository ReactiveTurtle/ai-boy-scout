using System.Net;
using System.Net.Http.Json;
using Inbox;

static class CompletionAdapterChecks
{
    public static async Task RunAsync()
    {
        using var handler = new Protocol();
        var adapter = new AInboxSessionReplies(() => new HttpClient(handler, false) { BaseAddress = new Uri("http://fixture.invalid/") });
        var bytes = new byte[16]; BitConverter.GetBytes(123L).CopyTo(bytes, 0); bytes[15] = 1;
        var id = new Guid(bytes);
        var views = await adapter.DescribeAsync([id], default);
        if (views[id].Directory != "C:/fixture" || views[id].ReplyStatus != "Available" || views[id].FullMessage != "Final") throw new Exception("Completion capability mapping failed");
        if (!await adapter.ReplyAsync(id, "Continue original session", default) || handler.Text != "Continue original session") throw new Exception("Completion reply was not sent through the addressed API");
        handler.Status = HttpStatusCode.Conflict;
        try { await adapter.ReplyAsync(id, "Stale text", default); throw new Exception("Conflict was not surfaced"); }
        catch (InvalidOperationException) { }
        handler.Status = HttpStatusCode.NotFound;
        if (await adapter.ReplyAsync(id, "No target", default)) throw new Exception("Ordinary notification acquired a reply capability");
        handler.Status = HttpStatusCode.OK;
        handler.Pending = true;
        try { await adapter.ReplyAsync(id, "Uncertain reply", default); throw new Exception("Pending was falsely acknowledged as sent"); }
        catch (IOException) { }
        Console.WriteLine("AInbox completion UI adapter smoke passed: GUID mapping, typed capability, addressed POST, stale/absent/pending handling; no network/model calls.");
    }
    sealed class Protocol : HttpMessageHandler
    {
        public string? Text { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public bool Pending { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var suffix = request.Method == HttpMethod.Get ? "completion" : "reply";
            if (request.RequestUri!.AbsolutePath != $"/v1/notifications/123/{suffix}") throw new Exception("Wrong notification address");
            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadFromJsonAsync<Body>(token);
                Text = body!.Text;
            }
            return new HttpResponseMessage(Status) { Content = JsonContent.Create(new {
                outcome = "succeeded", completedAtMillis = 1, directory = "C:/fixture", fullMessage = "Final",
                replyText = Text, replyStatus = Pending ? "Pending" : request.Method == HttpMethod.Get ? "Available" : "Sent"
            }) };
        }
        sealed record Body(string Text);
    }
}
