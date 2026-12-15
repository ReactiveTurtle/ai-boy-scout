using System.Net.Http.Json;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using SessionManagement.OpenCode;

internal static class NativeCheck
{
    public static async Task RunAsync(string root, string? deployed, string? playwright, CancellationToken token)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        var db = Path.Combine(root, "native.db");
        builder.Services.AddSessionManagement(db).AddInboxModule(db).AddUserSessionCompletionInbox();
        if (deployed is not null) builder.Services.RemoveAll<IHostedService>();
        await using var app = builder.Build(); app.MapInboxModule();
        await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeInboxModuleAsync(token);
        if (deployed is null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<UserSessionCompletionInbox>().ReconcileAsync(token);
        }
        await app.StartAsync(token);
        using var native = await app.Services.GetRequiredService<ISessionTransport>().ConnectAsync(token);
        using var http = new HttpClient { BaseAddress = new(deployed ?? app.Urls.Single()) };
        var directory = Directory.CreateDirectory(Path.Combine(root, "user-session")).FullName;
        using var created = await native.Client.PostAsJsonAsync("api/session", new
        {
            title = "Пользовательская сессия: проверка завершения и продолжения с длинным русским заголовком для проверки переносов на узком экране", location = new { directory },
            model = new { providerID = "openai", id = "gpt-6.1-sol" },
            permissions = new[] { new { action = "*", resource = "*", effect = "deny" } },
        }, token);
        created.EnsureSuccessStatusCode();
        var sessionId = (await created.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!["id"]!.GetValue<string>();
        try
        {
            const string marker = "INBOX_USER_SESSION_COMPLETED";
            using var prompt = await native.Client.PostAsJsonAsync("api/session/" + sessionId + "/prompt", new
            {
                text = "This is an isolated notification test. Do not call tools or access any files. Reply with exactly this plain text: " + marker,
                delivery = "queue", resume = true,
            }, token);
            prompt.EnsureSuccessStatusCode();
            InboxNotification? notification = null;
            while (notification is null)
            {
                var page = await http.GetFromJsonAsync<InboxNotificationPage>("/api/inbox/notifications?limit=100", token);
                notification = page!.Items.SingleOrDefault(item => item.SessionId == sessionId);
                if (notification is null) await Task.Delay(1000, token);
            }
            if (notification.Message.Trim() != marker) throw new Exception("Actual native session final text differs: " + notification.Message);
            var beforeReply = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + sessionId, token);
            var repeated = await http.GetFromJsonAsync<InboxNotificationPage>("/api/inbox/notifications?limit=100", token);
            if (repeated!.Items.Count(item => item.SessionId == sessionId) != 1) throw new Exception("Duplicate native completion");
            const string replyText = "Do not call tools or access files. Reply with exactly this plain text: INBOX_USER_SESSION_REPLIED";
            if (playwright is not null)
            {
                using var browser = Process.Start(new ProcessStartInfo("node") { UseShellExecute = false,
                    ArgumentList = { "tests/SessionCompletionInboxSmoke/browser.cjs", playwright, http.BaseAddress!.ToString(), root, sessionId } })!;
                await browser.WaitForExitAsync(token);
                if (browser.ExitCode != 0) throw new Exception("Visible Chrome completion/reply check failed.");
            }
            else
            {
                using var replied = await http.PostAsJsonAsync("/api/inbox/notifications/" + notification.Id + "/reply", new ReplyToInboxSession(replyText), token);
                replied.EnsureSuccessStatusCode();
                while (true)
                {
                    var page = await http.GetFromJsonAsync<InboxNotificationPage>("/api/inbox/notifications?limit=100", token);
                    var next = page!.Items.SingleOrDefault(item => item.SessionId == sessionId && item.Id != notification.Id);
                    if (next is not null)
                    {
                        if (next.Message.Trim() != "INBOX_USER_SESSION_REPLIED") throw new Exception("Wrong follow-up final text: " + next.Message);
                        using var read = await http.PutAsync("/api/inbox/notifications/" + next.Id + "/read", null, token);
                        read.EnsureSuccessStatusCode(); break;
                    }
                    await Task.Delay(1000, token);
                }
            }
            using var history = await native.Client.GetAsync("api/session/" + sessionId + "/message?limit=100&order=asc&type=user", token);
            history.EnsureSuccessStatusCode();
            var userMessages = (await history.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!.AsArray();
            if (userMessages.Count != 2 || userMessages[1]!["text"]?.GetValue<string>() != replyText) throw new Exception("Reply was duplicated or sent to a different session.");
            var afterReply = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + sessionId, token);
            foreach (var field in new[] { "model", "agent", "permissions" })
                if (!JsonNode.DeepEquals(beforeReply!["data"]![field], afterReply!["data"]![field])) throw new Exception("Reply changed session " + field);
            await File.WriteAllTextAsync(Path.Combine(root, "native-result.json"), new JsonObject
            {
                ["status"] = "PASS", ["sessionId"] = sessionId, ["notificationId"] = notification.Id.ToString(),
                ["message"] = notification.Message, ["baseUrl"] = http.BaseAddress!.ToString(), ["scope"] = "Own tool-denied native user session only; no user sessions resumed or answered",
            }.ToJsonString(), token);
            Console.WriteLine("PASS: actual native user completion -> Inbox -> reply in same session -> new exact final text; two user messages, no duplicates");
            Console.WriteLine("Evidence: " + root);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var interrupted = await native.Client.PostAsync("api/session/" + sessionId + "/interrupt?resume=false", null, cleanup.Token);
            using var deleted = await native.Client.DeleteAsync("api/session/" + sessionId, cleanup.Token);
            deleted.EnsureSuccessStatusCode();
        }
        await app.StopAsync(CancellationToken.None);
    }
}
