using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class DeleteFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        gitlab.Revision = 2;
        var data = Path.Combine(output, "delete-data"); var settings = new ProjectSettings(projectId);
        var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}"; Guid subscriptionId = default;
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var (app, catalog) = Host(); JsonObject? unknown = null; JsonObject? interrupted = null;
        await using (app)
        using (catalog)
        {
            await app.StartAsync(token); using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var item = await Send(client, HttpMethod.Post, prefix + "/subscriptions", await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token));
            subscriptionId = item.GetProperty("id").GetGuid(); var path = prefix + $"/subscriptions/{subscriptionId}/deletions";
            await Enable(client, false); // Reply permission MUST NOT grant deletion.
            await Reject(client, path, await Request(client, 1)); Check(gitlab.DeleteRequests == 0, "Reply opt-in enabled deletion");
            await Enable(client, true);
            var account = await Send(client, HttpMethod.Get, prefix + "/account"); Check(account.GetProperty("id").GetInt64() == 1 && !account.GetRawText().Contains(GitLabFixture.Secret), "Identity not confirmed safely");
            await Reject(client, path, await Request(client, 1001));
            var forged = await Request(client, 1001); forged["authorId"] = 1;
            await Reject(client, path, forged, HttpStatusCode.BadRequest);
            var system = await Request(client, 1); system["noteId"] = 5000; system["discussionId"] = "system";
            await Reject(client, path, system); Check(gitlab.DeleteRequests == 0, "Foreign/system note reached DELETE");
            var request = await Request(client, 1); gitlab.Revision++;
            await Reject(client, path, request); Check(gitlab.DeleteRequests == 0, "Stale edition deleted a note");
            request = await Request(client, 1); request["expectedWorktreeRevision"] = "stale"; await Reject(client, path, request);
            gitlab.AccountId = 2; await Reject(client, path, await Request(client, 1)); gitlab.AccountId = 1;
            Check(gitlab.DeleteRequests == 0, "Fresh account ownership was not checked");
            request = await Request(client, 1); gitlab.BeforeDiscussions = async () => { gitlab.BeforeDiscussions = null; await Enable(client, false); };
            await Reject(client, path, request); Check(gitlab.DeleteRequests == 0, "Connection race deleted a note"); await Enable(client, true);
            request = await Request(client, 1); settings.Disabled = true; await Reject(client, path, request, HttpStatusCode.Forbidden); settings.Disabled = false;
            using (var foreign = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) })
            { foreign.Headers.Add("Origin", "https://foreign.example"); using var response = await client.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin delete admitted"); }
            foreach (var mode in new[] { "Forbidden", "NotFound" })
            {
                gitlab.DeleteMode = mode; request = await Request(client, 2);
                Check((await Send(client, HttpMethod.Post, path, request)).GetProperty("state").GetString() == "Rejected", mode + " became success");
                var before = gitlab.DeleteRequests; await Send(client, HttpMethod.Post, path, request); Check(gitlab.DeleteRequests == before, "Rejected request retried DELETE");
            }
            gitlab.DeleteMode = "Normal";
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gitlab.BeforeDelete = async () => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
            request = await Request(client, 3); var sending = Send(client, HttpMethod.Post, path, request); await entered.Task.WaitAsync(token);
            await Reject(client, path, request); await Reject(client, path, await Request(client, 3)); release.SetResult();
            Check((await sending).GetProperty("state").GetString() == "Completed", "204 not completed"); gitlab.BeforeDelete = null;
            var deleteCount = gitlab.DeleteRequests; await Send(client, HttpMethod.Post, path, request); Check(gitlab.DeleteRequests == deleteCount, "Completed deletion replayed");
            var conflict = request.DeepClone().AsObject(); conflict["noteId"] = 2; await Reject(client, path, conflict);
            request = await Request(client, 1);
            await Send(client, HttpMethod.Put, prefix + $"/subscriptions/{subscriptionId}/mark", new { discussionId = "d-1", expectedVersion = request["expectedVersion"]!.GetValue<string>(), state = "Done" });
            Check((await Send(client, HttpMethod.Post, path, request)).GetProperty("state").GetString() == "Completed", "Own note not deleted");
            await Sync(client); var current = (await View(client)).GetProperty("subscription");
            Check(current.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1").GetProperty("notes").EnumerateArray().Single().GetProperty("authorId").GetInt64() == 2, "Deleting root removed foreign reply");
            Check(current.GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() == "Done" && !gitlab.Resolved, "Deletion rewrote mark or resolved thread");
            var old = await Send(client, HttpMethod.Get, prefix + $"/subscriptions/{subscriptionId}/history/1");
            Check(old.GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1").GetProperty("notes").EnumerateArray().Any(n => n.GetProperty("id").GetInt64() == 1), "Deletion erased history");
            var id = 4;
            foreach (var mode in new[] { "Unknown", "Redirect", "WrongSuccess" })
            {
                gitlab.DeleteMode = mode; request = await Request(client, id++);
                Check((await Send(client, HttpMethod.Post, path, request)).GetProperty("state").GetString() == "Unknown", mode + " was not unknown");
                deleteCount = gitlab.DeleteRequests; await Send(client, HttpMethod.Post, path, request); Check(gitlab.DeleteRequests == deleteCount, "Unknown replayed DELETE");
                if (mode == "WrongSuccess") unknown = request; else await Acknowledge(client, request);
            }
            Check(gitlab.RedirectHits == 0, "DELETE followed redirect with token");
            interrupted = await Request(client, 7);
            await app.StopAsync(token);
        }
        var file = Path.Combine(data, subscriptionId.ToString("N") + ".json"); var saved = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!;
        var crashed = saved["deletions"]!.AsArray().Last()!.DeepClone(); crashed["request"] = interrupted!.DeepClone(); crashed["requestId"] = interrupted["requestId"]!.DeepClone(); crashed["state"] = "Started"; crashed["error"] = null;
        saved["deletions"]!.AsArray().Add(crashed); await File.WriteAllTextAsync(file, saved.ToJsonString(), token);
        var (restored, restoredCatalog) = Host();
        await using (restored)
        using (restoredCatalog)
        {
            await restored.StartAsync(token); using var client = new HttpClient { BaseAddress = new(restored.Urls.Single()) }; var path = prefix + $"/subscriptions/{subscriptionId}/deletions";
            var before = gitlab.DeleteRequests;
            Check((await Send(client, HttpMethod.Post, path, unknown)).GetProperty("state").GetString() == "Unknown", "Restart lost unknown deletion");
            Check((await Send(client, HttpMethod.Post, path, interrupted)).GetProperty("state").GetString() == "Unknown" && gitlab.DeleteRequests == before, "Started was re-dispatched on restart");
            await Acknowledge(client, unknown!); await Acknowledge(client, interrupted); gitlab.DeleteMode = "Normal"; await Sync(client);
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/delete-browser.mjs", restored.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Delete Chrome failed");
            }
            await restored.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "delete-result.json"), JsonSerializer.Serialize(new { passed = true, ownOnly = true, systemAndForeignRejected = true, separateOptIn = true,
            concurrentGuard = true, historyAndMarksPreserved = true, unknownNoReplay = true, restart = true, realGitLabWrites = 0, fixtureDeleteRequests = gitlab.DeleteRequests }), token);
        Console.WriteLine("PASS own-note deletion: actual DLL/HTTP, ownership/current/access guards, durable receipt/restart, no blind retry. " + output);

        (WebApplication, PluginCatalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
            builder.Services.RemoveAll<IHostedService>();
            var found = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var host = builder.Build(); found.Map(host);
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Удаление только своего комментария — тестовый проект", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => Array.Empty<object>());
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            host.MapPost("/fixture/delete-mode/{mode}", (string mode) => { gitlab.DeleteMode = mode; return Results.Ok(); });
            host.MapGet("/fixture/delete-stats", () => new { gitlab.DeleteRequests });
            return (host, found);
        }
        async Task Enable(HttpClient client, bool allowed)
        {
            var url = $"/api/plugins/gitlab-connection/projects/{projectId}/connection";
            var access = await Send(client, HttpMethod.Get, url);
            await Send(client, HttpMethod.Put, url, new { serverUrl = server, token = (string?)null, expectedRevision = access.GetProperty("revision").GetString(), allowWrites = true, allowDeleteOwnNotes = allowed });
        }
        async Task<JsonElement> View(HttpClient client) => await Send(client, HttpMethod.Get, prefix + "/worktree?directory=" + Uri.EscapeDataString(directory));
        async Task Sync(HttpClient client) => _ = await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
        async Task<JsonObject> Request(HttpClient client, long noteId)
        {
            var view = await View(client); var item = view.GetProperty("subscription"); var discussion = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("notes").EnumerateArray().Any(n => n.GetProperty("id").GetInt64() == noteId));
            var access = await Send(client, HttpMethod.Get, $"/api/plugins/gitlab-connection/projects/{projectId}/connection");
            return new JsonObject { ["requestId"] = Guid.NewGuid(), ["discussionId"] = discussion.GetProperty("id").GetString(), ["noteId"] = noteId,
                ["expectedVersion"] = discussion.GetProperty("version").GetString(), ["expectedBinding"] = item.GetProperty("reviewBinding").GetString(),
                ["directory"] = directory, ["expectedWorktreeRevision"] = view.GetProperty("revision").GetString(), ["expectedConnectionRevision"] = access.GetProperty("revision").GetString() };
        }
        async Task Acknowledge(HttpClient client, JsonObject request) => _ = await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/deletions/{request["requestId"]!.GetValue<Guid>()}/acknowledge",
            new { directory, expectedWorktreeRevision = (await View(client)).GetProperty("revision").GetString(), checkedInGitLab = true });
        async Task<JsonElement> Send(HttpClient client, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        async Task Reject(HttpClient client, string path, object body, HttpStatusCode status = HttpStatusCode.Conflict)
        { using var response = await client.PostAsJsonAsync(path, body, token); Check(response.StatusCode == status, "Expected " + status + ": " + await response.Content.ReadAsStringAsync(token)); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
