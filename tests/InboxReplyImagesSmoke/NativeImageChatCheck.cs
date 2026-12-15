using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SessionManagement.OpenCode;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;

internal static class NativeImageChatCheck
{
    public static async Task RunAsync(string directory, byte[] png)
    {
        // Inbox answers target an already-running task location, not a cold disposable Location.
        // Keep evidence isolated, but create our disposable chat at the current project's Location.
        var location = Path.GetFullPath(Environment.CurrentDirectory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        using var native = await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, ct);
        using var created = await native.Client.PostAsJsonAsync("api/session", new
        {
            title = "TodoGraph: own image admission check (no model execution)",
            location = new { directory = location },
            permissions = new[] { new { action = "*", resource = "*", effect = "deny" } },
        }, ct);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonObject>(ct))!["data"]!["id"]!.GetValue<string>();
        try
        {
            using var transport = new HttpClient(new OwnRequestDiagnostics(new OpenCodeV2ProtocolHandler(OpenCodeSharedServiceConnection.RegistrationPath)));
            var client = new OpenCodeSessionClient(transport, Options.Create(new OpenCodeServerOptions()));
            var item = new OpenCodeInboxItem("que_own_image_check", "Question", id, "Own image check", location, null, null);
            var images = new[] { new InboxImage("Ответ пользователя.png", ArtifactImage.FromBytes(png)) };
            try { await client.AddInboxReplyImagesAsync(item, images, ct); }
            catch (InvalidOperationException error) when (error.Message.Contains("400"))
            {
                // Diagnostics only, not a fallback: still fail the check. The adapter intentionally
                // hides native error bodies, so inspect the documented request on our own session.
                using var diagnosis = await native.Client.PostAsJsonAsync($"api/session/{id}/prompt", new
                {
                    text = "Own image contract diagnosis, do not execute", resume = false, delivery = "queue",
                    files = new[] { new { uri = "data:image/png;base64," + Convert.ToBase64String(png), name = "Ответ пользователя.png" } },
                }, ct);
                throw new InvalidOperationException($"Own native diagnosis HTTP {(int)diagnosis.StatusCode}: {await diagnosis.Content.ReadAsStringAsync(ct)}", error);
            }
            await client.AddInboxReplyImagesAsync(item, images, ct);
            using var response = await native.Client.GetAsync($"api/session/{id}/inbox", ct);
            response.EnsureSuccessStatusCode();
            var inbox = (await response.Content.ReadFromJsonAsync<JsonObject>(ct))!["data"]!.AsArray();
            if (inbox.Count != 1) throw new Exception("Real native chat duplicated the image input.");
            var input = inbox.Single()!;
            var files = input["payload"]!["files"]!.AsArray();
            var file = files.Single()!;
            if (file["mime"]!.GetValue<string>() != "image/png" || file["name"]!.GetValue<string>() != "Ответ пользователя.png" ||
                !Convert.FromBase64String(file["data"]!.GetValue<string>()).SequenceEqual(png))
                throw new Exception("Real native chat did not persist the original image file.");
            using var timelineResponse = await native.Client.GetAsync($"api/session/{id}/message?limit=10&order=asc", ct);
            timelineResponse.EnsureSuccessStatusCode();
            var timeline = (await timelineResponse.Content.ReadFromJsonAsync<JsonObject>(ct))!["data"]!.AsArray();
            if (timeline.Any(message => message!["type"]?.GetValue<string>() == "assistant")) throw new Exception("Image admission unexpectedly invoked a model.");
            await File.WriteAllTextAsync(Path.Combine(directory, "native-chat-image.json"), new JsonObject
            {
                ["status"] = "pass", ["queuedInputs"] = inbox.Count, ["fileCount"] = files.Count,
                ["mime"] = "image/png", ["originalBytes"] = png.Length, ["modelExecutions"] = 0,
            }.ToJsonString(), ct);
            Console.WriteLine("PASS real authenticated OpenCode v2: reply image persisted in own chat as native image file, exact bytes/name/MIME, resume:false, retry without duplication; no model called.");
        }
        finally
        {
            // Delete only the disposable session created by this check, never a user's chat.
            using var deleted = await native.Client.DeleteAsync($"api/session/{id}", CancellationToken.None);
            deleted.EnsureSuccessStatusCode();
        }
    }

    private sealed class OwnRequestDiagnostics(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Own native image admission failed: {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
            return response;
        }
    }
}
