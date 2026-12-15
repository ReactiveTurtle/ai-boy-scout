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

internal static class ReplyFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var data = Path.Combine(output, "reply-data"); var settings = new ProjectSettings(projectId);
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}";
        var (host, catalog) = Host(); Guid subscriptionId; JsonObject? unknown = null; JsonObject? interrupted = null;
        await using (host)
        using (catalog)
        {
            await host.StartAsync(token); using var client = new HttpClient { BaseAddress = new(host.Urls.Single()) };
            var subscribed = await Send(client, HttpMethod.Post, prefix + "/subscriptions", await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token));
            subscriptionId = subscribed.GetProperty("id").GetGuid();
            var path = prefix + $"/subscriptions/{subscriptionId}/replies";
            var request = await Request(client);
            Check((await Send(client, HttpMethod.Get, $"/api/plugins/gitlab-connection/projects/{projectId}/connection")).GetProperty("readOnly").GetBoolean(), "Writes enabled by upgrade");
            await Reject(client, path, request, HttpStatusCode.Conflict); Check(gitlab.ReplyWrites == 0, "Read-only connection posted a note");
            await Enable(client, true); request = await Request(client);
            var command = request.DeepClone().AsObject(); command["body"] = "Text\n/merge";
            await Reject(client, path, command, HttpStatusCode.BadRequest); Check(gitlab.ReplyWrites == 0, "Quick action reached GitLab");
            gitlab.ReplyMode = "Forbidden";
            var rejected = await Send(client, HttpMethod.Post, path, request);
            Check(rejected.GetProperty("state").GetString() == "Rejected", "403 treated as success");
            var before = gitlab.Requests.Count(item => item.Method == "POST");
            await Send(client, HttpMethod.Post, path, request);
            Check(gitlab.Requests.Count(item => item.Method == "POST") == before, "Rejected reply blindly replayed");
            gitlab.ReplyMode = "Normal";
            request = await Request(client);
            var completed = await Send(client, HttpMethod.Post, path, request);
            Check(completed.GetProperty("state").GetString() == "Completed" && completed.GetProperty("authorId").GetInt64() == 1 && completed.GetProperty("noteId").GetInt64() == 2001, "Reply identity missing");
            await Send(client, HttpMethod.Post, path, request); Check(gitlab.ReplyWrites == 1, "Duplicate POST created another note");
            var conflict = request.DeepClone().AsObject(); conflict["body"] = "Different";
            await Reject(client, path, conflict, HttpStatusCode.Conflict);
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            var view = await View(client);
            Check(Discussion(view.GetProperty("subscription")).GetProperty("notes").GetArrayLength() == 2 && view.GetProperty("subscription").GetProperty("marks").EnumerateObject().Count() == 0, "Reply did not sync or changed human marks");
            request = await Request(client); gitlab.Revision++;
            await Reject(client, path, request, HttpStatusCode.Conflict); Check(gitlab.ReplyWrites == 1, "Stale edition posted");
            request = await Request(client); var stale = request.DeepClone().AsObject(); stale["expectedWorktreeRevision"] = "stale";
            await Reject(client, path, stale, HttpStatusCode.Conflict);
            using (var foreign = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) })
            { foreign.Headers.Add("Origin", "https://foreign.example"); using var response = await client.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin reply admitted"); }
            settings.Disabled = true; await Reject(client, path, request, HttpStatusCode.Forbidden); settings.Disabled = false;
            // A connection revision changes DURING remote preflight: no mixed token write.
            gitlab.BeforeDiscussions = async () => { gitlab.BeforeDiscussions = null; await Enable(client, false); };
            await Reject(client, path, request, HttpStatusCode.Conflict); Check(gitlab.ReplyWrites == 1, "Connection race posted a note");
            await Enable(client, true);
            // Two concurrent requests cannot publish twice, even with different IDs.
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gitlab.BeforeReply = async () => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
            request = await Request(client); var sending = Send(client, HttpMethod.Post, path, request);
            await entered.Task.WaitAsync(token);
            await Reject(client, path, request, HttpStatusCode.Conflict);
            var other = await Request(client); await Reject(client, path, other, HttpStatusCode.Conflict);
            release.SetResult(); await sending; gitlab.BeforeReply = null; Check(gitlab.ReplyWrites == 2, "Concurrent writes duplicated reply");
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            foreach (var mode in new[] { "Unknown", "Malformed", "Redirect" })
            {
                gitlab.ReplyMode = mode; request = await Request(client);
                var result = await Send(client, HttpMethod.Post, path, request);
                Check(result.GetProperty("state").GetString() == "Unknown", mode + " must be unknown");
                before = gitlab.ReplyWrites; await Send(client, HttpMethod.Post, path, request); Check(gitlab.ReplyWrites == before, mode + " replayed POST");
                await Reject(client, path, await Request(client), HttpStatusCode.Conflict);
                if (mode == "Redirect") { unknown = request; break; }
                await Acknowledge(client, request); await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            }
            Check(gitlab.RedirectHits == 0, "Reply followed redirect with credentials");
            await host.StopAsync(token);
        }
        // Model a crash after durable Started but before the result receipt. It
        // must remain unknown on restart, not trigger another GitLab POST.
        var file = Path.Combine(data, subscriptionId.ToString("N") + ".json");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!;
        var job = saved["replies"]!.AsArray().Last()!.DeepClone(); interrupted = job["request"]!.DeepClone().AsObject();
        var crashId = Guid.NewGuid(); interrupted["requestId"] = crashId; job["requestId"] = crashId; job["request"] = interrupted.DeepClone(); job["state"] = "Started"; job["error"] = null;
        saved["replies"]!.AsArray().Add(job); await File.WriteAllTextAsync(file, saved.ToJsonString(), token);
        var (restarted, restartedCatalog) = Host();
        await using (restarted)
        using (restartedCatalog)
        {
            await restarted.StartAsync(token); using var client = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            var path = prefix + $"/subscriptions/{subscriptionId}/replies"; var count = gitlab.ReplyWrites;
            Check((await Send(client, HttpMethod.Post, path, unknown)).GetProperty("state").GetString() == "Unknown", "Restart lost unknown receipt");
            Check((await Send(client, HttpMethod.Post, path, interrupted)).GetProperty("state").GetString() == "Unknown" && gitlab.ReplyWrites == count, "Crash replay posted again");
            await Acknowledge(client, unknown!); await Acknowledge(client, interrupted!); gitlab.ReplyMode = "Normal";
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/reply-browser.mjs", restarted.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Reply browser failed");
            }
            await restarted.StopAsync(token);
        }
        Check(!await FileContainsSecret(data), "Token leaked to reply storage");
        await File.WriteAllTextAsync(Path.Combine(output, "reply-result.json"), JsonSerializer.Serialize(new { passed = true, getGuards = true, defaultReadOnly = true, idempotent = true,
            permissions = true, concurrency = true, unknownRestart = true, noQuickActions = true, noRedirect = true, realGitLabWrites = 0, fixtureWrites = gitlab.ReplyWrites }), token);
        Console.WriteLine("PASS explicit GitLab reply: real DLL/HTTP, guards, concurrency, receipts/restart, no blind replay. " + output);

        (WebApplication, PluginCatalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
            builder.Services.RemoveAll<IHostedService>();
            var found = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var app = builder.Build(); found.Map(app);
            app.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Ответы GitLab — изолированная проверка", fullPath = directory } });
            app.MapGet("/api/opencode/models", () => Array.Empty<object>());
            app.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            app.MapPost("/fixture/reply-mode/{mode}", (string mode) => { gitlab.ReplyMode = mode; return Results.Ok(); });
            return (app, found);
        }
        async Task Enable(HttpClient client, bool enabled)
        {
            var url = $"/api/plugins/gitlab-connection/projects/{projectId}/connection";
            var access = await Send(client, HttpMethod.Get, url);
            await Send(client, HttpMethod.Put, url, new { serverUrl = server, token = (string?)null, expectedRevision = access.GetProperty("revision").GetString(), allowWrites = enabled });
        }
        async Task<JsonElement> View(HttpClient client) => await Send(client, HttpMethod.Get, prefix + "/worktree?directory=" + Uri.EscapeDataString(directory));
        async Task<JsonObject> Request(HttpClient client)
        {
            var view = await View(client); var item = view.GetProperty("subscription"); var discussion = Discussion(item);
            var access = await Send(client, HttpMethod.Get, $"/api/plugins/gitlab-connection/projects/{projectId}/connection");
            return new JsonObject { ["requestId"] = Guid.NewGuid(), ["discussionId"] = "d-1", ["expectedVersion"] = discussion.GetProperty("version").GetString(),
                ["expectedBinding"] = item.GetProperty("reviewBinding").GetString(), ["directory"] = directory, ["expectedWorktreeRevision"] = view.GetProperty("revision").GetString(),
                ["expectedConnectionRevision"] = access.GetProperty("revision").GetString(), ["body"] = "Проверено: **ответ**\n\n```csharp\nreturn value;\n```" };
        }
        async Task Acknowledge(HttpClient client, JsonObject request) => _ = await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/replies/{request["requestId"]!.GetValue<Guid>()}/acknowledge",
            new { directory, expectedWorktreeRevision = (await View(client)).GetProperty("revision").GetString(), checkedInGitLab = true });
        async Task<JsonElement> Send(HttpClient client, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        async Task Reject(HttpClient client, string path, object body, HttpStatusCode status)
        { using var response = await client.PostAsJsonAsync(path, body, token); Check(response.StatusCode == status, "Expected " + status + ": " + await response.Content.ReadAsStringAsync(token)); }
        static JsonElement Discussion(JsonElement item) => item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1");
        static async Task<bool> FileContainsSecret(string data)
        {
            foreach (var file in Directory.EnumerateFiles(data, "*.json", SearchOption.AllDirectories))
                if ((await File.ReadAllTextAsync(file)).Contains(GitLabFixture.Secret)) return true;
            return false;
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
