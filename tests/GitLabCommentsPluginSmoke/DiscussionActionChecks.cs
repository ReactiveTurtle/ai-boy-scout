using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using GitWorkspaces;
using Inbox;
using TodoGraph.Plugins.Host;

internal static class DiscussionActionChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        using var accessDiagnostics = new AccessFailureDiagnostics(output);
        var data = Path.Combine(output, "action-data"); var settings = new ProjectSettings(projectId); var choices = new ActionChoices();
        var codePath = "src/ОченьДлинноеИмяФайлаДляПроверкиПереносаКомментариев.cs";
        var original = string.Join('\n', Enumerable.Range(1, 25).Select(line => line == 12 ? "return value;" : $"UniqueLine{line}();")) + "\n";
        var full = Path.Combine(directory, codePath); Directory.CreateDirectory(Path.GetDirectoryName(full)!); await File.WriteAllTextAsync(full, original, token);
        await WorktreeFixture.Git(directory, token, "add", "--", codePath); await WorktreeFixture.Git(directory, token, "commit", "-m", "automatic context fixture");
        gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = original; gitlab.CodeFiles[new string('a', 40) + ":" + codePath] = original;
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var (app, catalog) = Host(); Guid id;
        await using (app)
        using (catalog)
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}";
            var connectionUrl = $"/api/plugins/gitlab-connection/projects/{projectId}/connection";
            id = (await Send(http, HttpMethod.Post, prefix + "/subscriptions", await WorktreeFixture.SubscribeBody(http, projectId, directory, mrUrl, token))).GetProperty("id").GetGuid();
            var path = prefix + "/subscriptions/" + id;
            async Task<JsonElement> Current() => await Send(http, HttpMethod.Get, prefix + "/worktree?directory=" + Uri.EscapeDataString(directory));
            async Task<JsonElement> WaitContext(string state)
            {
                for (var i = 0; i < 300; i++)
                {
                    var view = await Current();
                    if (view.GetProperty("subscription").GetProperty("codeContexts").TryGetProperty("d-1", out var context) &&
                        context.GetProperty("snapshot").GetProperty("anchors").GetArrayLength() > 0 && context.GetProperty("snapshot").GetProperty("anchors")[0].GetProperty("working").GetProperty("state").GetString() == state) return view;
                    await Task.Delay(200, token);
                }
                throw new Exception("Automatic code context did not become " + state);
            }
            var current = await WaitContext("Preserved"); Check(gitlab.ResolutionWrites == 0 && gitlab.ReplyWrites == 0, "Automatic context wrote to GitLab");
            await File.WriteAllTextAsync(full, original.Replace("return value;", "return local_value;"), token);
            await WaitContext("Changed");
            await File.WriteAllTextAsync(full, original, token); await WaitContext("Preserved");
            var request = await Request("d-1", true);
            var receipt = await Send(http, HttpMethod.Post, path + "/resolutions", request);
            Check(receipt.GetProperty("state").GetString() == "AwaitingDecision" && gitlab.ResolutionWrites == 0 && choices.Requests.Count == 1, "Missing resolve opt-in did not create addressed waiting");
            var requestId = receipt.GetProperty("requestId").GetGuid();
            async Task<JsonElement> Control(Guid requestId, string action, string? optionId = null) => await Send(http, HttpMethod.Post, path + $"/resolutions/{requestId}/control",
                new { action, optionId, expectedConnectionRevision = action == "resume" ? (await Send(http, HttpMethod.Get, connectionUrl)).GetProperty("revision").GetString() : null });
            await Send(http, HttpMethod.Post, path + "/resolutions", request); Check(choices.Requests.Count == 1, "Replay duplicated AInbox request");
            receipt = await Control(requestId, "choice", "configure"); Check(receipt.GetProperty("state").GetString() == "ReadyToRetry", "Addressed choice was not applied");
            var connection = await Send(http, HttpMethod.Get, connectionUrl);
            await Send(http, HttpMethod.Put, connectionUrl, new { serverUrl = server, token = (string?)null, expectedRevision = connection.GetProperty("revision").GetString(), allowResolveDiscussions = true, allowWrites = true });
            receipt = await Control(requestId, "resume"); Check(receipt.GetProperty("state").GetString() == "Completed" && gitlab.ResolutionWrites == 1, "Explicit resumed resolve did not issue exactly one PUT");
            await Send(http, HttpMethod.Post, path + "/resolutions", request); Check(gitlab.ResolutionWrites == 1, "Completed replay repeated PUT");
            var reopened = await Send(http, HttpMethod.Post, path + "/resolutions", await Request("d-1", false));
            Check(reopened.GetProperty("state").GetString() == "Completed" && !gitlab.Resolved, "Reopen did not work");
            gitlab.ResolutionMode = "Unknown";
            var uncertainRequest = await Request("d-1", true);
            receipt = await Send(http, HttpMethod.Post, path + "/resolutions", uncertainRequest); var uncertainId = receipt.GetProperty("requestId").GetGuid(); var writes = gitlab.ResolutionWrites;
            Check(receipt.GetProperty("state").GetString() == "Unknown", "Lost PUT response did not preserve uncertainty");
            await Send(http, HttpMethod.Post, path + "/resolutions", uncertainRequest); Check(gitlab.ResolutionWrites == writes, "Unknown replay repeated PUT");
            receipt = await Control(uncertainId, "check"); Check(receipt.GetProperty("state").GetString() == "Observed" && gitlab.ResolutionWrites == writes, "Read-only reconciliation resent PUT or failed to observe status");
            gitlab.ResolutionMode = "Forbidden";
            receipt = await Send(http, HttpMethod.Post, path + "/resolutions", await Request("d-1", false));
            var deniedId = receipt.GetProperty("requestId").GetGuid(); Check(receipt.GetProperty("state").GetString() == "AwaitingDecision", "403 became terminal dead end");
            receipt = await Control(deniedId, "choice", "defer"); Check(receipt.GetProperty("state").GetString() == "Deferred", "Deferral was not durable");
            await Control(deniedId, "cancel");
            gitlab.ResolutionMode = "Normal";
            var stale = await Request("d-1", false); gitlab.Revision++;
            receipt = await Send(http, HttpMethod.Post, path + "/resolutions", stale); var staleId = receipt.GetProperty("requestId").GetGuid();
            Check(receipt.GetProperty("state").GetString() == "AwaitingDecision", "Changed discussion was mutated"); await Control(staleId, "cancel");
            choices.Available = false; gitlab.ResolutionMode = "Forbidden";
            receipt = await Send(http, HttpMethod.Post, path + "/resolutions", await Request("d-1", false)); var undelivered = receipt.GetProperty("requestId").GetGuid();
            Check(receipt.GetProperty("state").GetString() == "AwaitingDelivery" && receipt.GetProperty("deliveryError").ValueKind == JsonValueKind.String, "Undelivered request looked like waiting for a human");
            choices.Available = true; receipt = await Control(undelivered, "check"); Check(receipt.GetProperty("state").GetString() == "AwaitingDecision", "Delivery did not recover");
            await Control(undelivered, "choice", "cancel");
            gitlab.ResolutionMode = "Normal";
            var state = (await Current()).GetProperty("subscription");
            Check(state.GetProperty("marks").EnumerateObject().Count() == 0 && state.GetProperty("reviews").GetArrayLength() == 0, "Resolution/context altered local marks or launched AI");
            settings.Disabled = true; using (var response = await http.PostAsJsonAsync(path + "/resolutions", stale, token)) Check(response.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin admitted resolve"); settings.Disabled = false;
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/actions-browser.mjs", app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Discussion actions Chrome failed");
            }
            await app.StopAsync(token);
            async Task<object> Request(string discussionId, bool resolved)
            {
                await Send(http, HttpMethod.Post, path + "/sync"); var view = await Current(); var item = view.GetProperty("subscription");
                var d = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == discussionId);
                return new { requestId = Guid.NewGuid(), discussionId, expectedVersion = d.GetProperty("version").GetString(), expectedBinding = item.GetProperty("reviewBinding").GetString(), directory,
                    expectedWorktreeRevision = view.GetProperty("revision").GetString(), expectedConnectionRevision = (await Send(http, HttpMethod.Get, connectionUrl)).GetProperty("revision").GetString(),
                    expectedResolved = d.GetProperty("resolved").GetBoolean(), resolved };
            }
        }
        var (restarted, restartedCatalog) = Host();
        await using (restarted)
        using (restartedCatalog)
        {
            await restarted.StartAsync(token); using var http = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            var view = (await Send(http, HttpMethod.Get, $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions"))[0];
            Check(view.GetProperty("resolutions").GetArrayLength() >= 6 && view.GetProperty("codeContexts").EnumerateObject().Any(), "Restart lost action/context history");
            await restarted.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "actions-result.json"), JsonSerializer.Serialize(new { passed = true, gitlab.ResolutionWrites, inboxRequests = choices.Requests.Count,
            automaticCodeContext = true, checks = "opt-in/addressed wait/continue/resolve/reopen/403/defer/cancel/undelivered/recovery/stale/Unknown/no-repeat/restart/disabled/noAI/noMarks" }), token);
        Console.WriteLine("PASS automatic code context and guarded manual resolve/reopen with addressed AInbox recovery. " + output);

        (WebApplication App, PluginCatalog Catalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddSingleton<IInboxChoiceRequests>(choices); builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture()); builder.Services.AddGitWorkspaces();
            var found = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            // This test must never create or contact a native session.
            foreach (var service in builder.Services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "ReviewWorker").ToArray()) builder.Services.Remove(service);
            var host = builder.Build(); found.Map(host);
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Actions fixture", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted review", providerId = "fixture", variants = new[] { "exact" } } });
            host.MapPost("/fixture/local-edit", async () => { await File.WriteAllTextAsync(full, original.Replace("return value;", "return browser_value;"), token); return Results.Ok(); });
            host.MapPost("/fixture/resolution-mode/{mode}", (string mode) => { gitlab.ResolutionMode = mode; return Results.Ok(); });
            host.MapGet("/fixture/action-stats", () => new { gitlab.ResolutionWrites, gitlab.ReplyWrites });
            return (host, found);
        }
        async Task<JsonElement> Send(HttpClient http, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text); using var json = JsonDocument.Parse(text); return json.RootElement.Clone();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}

internal sealed class ActionChoices : IInboxChoiceRequests
{
    public bool Available = true;
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, InboxChoiceRequest> Requests = new();
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        if (!Available) throw new HttpRequestException("Synthetic AInbox unavailable");
        lock (Requests)
        {
            if (!Requests.TryGetValue(request.ExternalId, out var result)) Requests[request.ExternalId] = result = new(Requests.Count + 1, request.ExternalId, "pending", null);
            return Task.FromResult(result);
        }
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(Requests.Values.Where(r => status is null || r.Status == status).ToArray());
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    {
        var request = Requests.Values.Single(r => r.Id == id); var result = request with { Status = "answered", Reply = new(optionId, null, "fixture") }; Requests[request.ExternalId] = result; return Task.FromResult(result);
    }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    { var request = Requests.Values.Single(r => r.Id == id); Requests[request.ExternalId] = request with { Status = "applied" }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token)
    { var request = Requests.Values.Single(r => r.Id == id); Requests[request.ExternalId] = request with { Status = "cancelled" }; return Task.CompletedTask; }
}
