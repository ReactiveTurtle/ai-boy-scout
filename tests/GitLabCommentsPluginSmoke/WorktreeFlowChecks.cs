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
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Plugins.Host;

internal static class WorktreeFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var second = Path.Combine(output, "вторая рабочая копия");
        var fresh = Path.Combine(output, "новая рабочая копия без MR");
        await WorktreeFixture.Git(directory, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/second", second, "HEAD");
        Check(string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/second")), "New fixture worktree inherited tracking");
        gitlab.Branches[8] = "feature/second"; gitlab.Branches[11] = "feature/other"; gitlab.Branches[12] = "feature/fresh";
        var data = Path.Combine(output, "worktree-data"); var database = Path.Combine(output, "worktree-sessions.db");
        var wire = new ReviewWire(); var settings = new ProjectSettings(projectId);
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        Guid rootSubscription; Guid secondSubscription; Guid legacyId;
        var (app, catalog) = Host();
        await using (app)
        using (catalog)
        {
            await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var api = $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions";
            var reads = gitlab.Requests.Count;
            await Reject(client, api, new { mergeRequestUrl = mrUrl }, HttpStatusCode.BadRequest);
            Check(gitlab.Requests.Count == reads, "Project-only subscribe still bypasses worktree binding");
            var first = await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token)); rootSubscription = first.GetProperty("id").GetGuid();
            var secondUrl = mrUrl[..mrUrl.LastIndexOf('/')] + "/8";
            var other = await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, second, secondUrl, token)); secondSubscription = other.GetProperty("id").GetGuid();
            var rootView = await View(client, directory); var secondView = await View(client, second);
            Check(rootView.GetProperty("subscription").GetProperty("id").GetGuid() == rootSubscription && secondView.GetProperty("subscription").GetProperty("id").GetGuid() == secondSubscription, "Worktree contexts mixed MR");
            await Reject(client, api, await WorktreeFixture.SubscribeBody(client, projectId, second, mrUrl, token), HttpStatusCode.Conflict);
            Check((await View(client, second)).GetProperty("subscription").GetProperty("id").GetGuid() == secondSubscription, "Wrong source-branch changed existing binding");
            using (var nested = await client.GetAsync(WorktreePath(Path.Combine(directory, "nested")), token)) Check(nested.StatusCode == HttpStatusCode.BadRequest, "Nested directory accepted as a worktree");
            var staleBody = await WorktreeFixture.SubscribeBody(client, projectId, second, secondUrl, token);
            await WorktreeFixture.Git(second, token, "commit", "--allow-empty", "-m", "advance isolated worktree");
            await Reject(client, api, staleBody, HttpStatusCode.Conflict);
            // Preserve a real pre-worktree-format subscription as unassigned history.
            var legacy = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(data, rootSubscription.ToString("N") + ".json"), token))!;
            legacyId = Guid.NewGuid(); legacy["id"] = legacyId; var legacyUrl = mrUrl[..mrUrl.LastIndexOf('/')] + "/10"; legacy["url"] = legacyUrl;
            foreach (var snapshot in legacy["history"]!.AsArray()) { snapshot!["url"] = legacyUrl; snapshot["iid"] = 10; }
            await File.WriteAllTextAsync(Path.Combine(data, legacyId.ToString("N") + ".json"), legacy.ToJsonString(), token);
            Check((await View(client, directory)).GetProperty("unassigned").EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == legacyId), "Legacy project history was guessed or lost");
            var firstDiscussion = first.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "d-1");
            await Send(client, HttpMethod.Put, api + $"/{rootSubscription}/mark", new { discussionId = "d-1", expectedVersion = firstDiscussion.GetProperty("version").GetString(), state = "Selected" });
            var replacement = await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl[..mrUrl.LastIndexOf('/')] + "/9", token));
            var changed = await View(client, directory);
            Check(changed.GetProperty("previous").EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == rootSubscription && item.GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() == "Selected"), "Replacement lost prior marks/history");
            await Reject(client, api, new { mergeRequestUrl = mrUrl, directory, expectedWorktreeToken = changed.GetProperty("token").GetString(), expectedWorktreeRevision = rootView.GetProperty("revision").GetString() }, HttpStatusCode.Conflict);
            Check((await View(client, second)).GetProperty("subscription").GetProperty("id").GetGuid() == secondSubscription, "Replacement affected another worktree");
            var requestId = Guid.NewGuid(); var otherDiscussion = other.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "d-1");
            object Review(string target, string revision) => new { requestId, discussionId = "d-1", expectedVersion = otherDiscussion.GetProperty("version").GetString(),
                expectedBinding = other.GetProperty("reviewBinding").GetString(), model = "fixture/reviewer", variant = "exact", directory = target, expectedWorktreeRevision = revision };
            await Reject(client, api + $"/{secondSubscription}/reviews", Review(directory, changed.GetProperty("revision").GetString()!), HttpStatusCode.Conflict);
            Check(wire.Creates == 0, "Wrong worktree launched reviewer");
            secondView = await View(client, second); await Send(client, HttpMethod.Post, api + $"/{secondSubscription}/reviews", Review(second, secondView.GetProperty("revision").GetString()!));
            await WaitReview(client, second, requestId);
            Check(wire.Creates == 1 && wire.Prompts == 1 && wire.Chats.Values.Single().Info["location"]?["directory"]?.GetValue<string>() == second, "Review session not registered in its selected worktree");
            var complete = (await View(client, second)).GetProperty("subscription").GetProperty("reviews")[0];
            Check(complete.GetProperty("status").GetString() == "Answered", "Worktree reviewer did not complete");
            // Persist the old job shape, with its original project directory. It must
            // remain replayable/runnable, but must not admit a new unbound request.
            var secondFile = Path.Combine(data, secondSubscription.ToString("N") + ".json");
            var saved = JsonNode.Parse(await File.ReadAllTextAsync(secondFile, token))!;
            var legacyJob = saved["reviews"]![0]!.DeepClone(); var legacyRequestId = Guid.NewGuid();
            legacyJob["id"] = legacyRequestId; legacyJob["request"]!["requestId"] = legacyRequestId;
            legacyJob["request"]!.AsObject().Remove("directory"); legacyJob["request"]!.AsObject().Remove("expectedWorktreeRevision");
            legacyJob["directory"] = directory; legacyJob["phase"] = "Queued"; legacyJob["status"] = "Queued";
            legacyJob["chatId"] = null; legacyJob["completedAt"] = null; legacyJob["reply"] = null; legacyJob["error"] = null;
            var legacyContext = JsonNode.Parse(legacyJob["context"]!.GetValue<string>())!; legacyContext["requestId"] = legacyRequestId;
            legacyJob["context"] = legacyContext.ToJsonString(); saved["reviews"]!.AsArray().Add(legacyJob);
            await File.WriteAllTextAsync(secondFile, saved.ToJsonString(), token);
            var legacyRequest = legacyJob["request"]!.DeepClone();
            var legacyReplay = await Send(client, HttpMethod.Post, api + $"/{secondSubscription}/reviews", legacyRequest);
            Check(legacyReplay.GetProperty("id").GetGuid() == legacyRequestId && wire.Creates == 1, "Legacy replay created another job");
            await WaitReview(client, second, legacyRequestId);
            Check(wire.Creates == 2 && wire.Prompts == 2 && wire.ForContext(legacyRequestId).Info["location"]?["directory"]?.GetValue<string>() == directory,
                "Legacy job was retargeted to its new worktree binding");
            legacyRequest["requestId"] = Guid.NewGuid();
            await Reject(client, api + $"/{secondSubscription}/reviews", legacyRequest, HttpStatusCode.BadRequest);
            Check(wire.Creates == 2, "A new legacy-shaped request launched reviewer");
            // Reusing the same path and same branch must not inherit an old binding.
            await WorktreeFixture.Git(directory, token, "worktree", "remove", second);
            await WorktreeFixture.Git(directory, token, "worktree", "add", second, "feature/second");
            Check(!(await View(client, second)).GetProperty("isCurrent").GetBoolean(), "Recreated worktree inherited an old incarnation's binding");
            await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, second, secondUrl, token));
            await WorktreeFixture.Git(directory, token, "-c", "branch.autoSetupMerge=false", "switch", "--no-track", "-c", "feature/other");
            Check(string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/other")), "Fixture switch assigned upstream");
            Check(!(await View(client, directory)).GetProperty("isCurrent").GetBoolean(), "Branch switch silently retargeted own MR");
            await Reject(client, api, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token), HttpStatusCode.Conflict);
            await Send(client, HttpMethod.Post, api, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl[..mrUrl.LastIndexOf('/')] + "/11", token));
            settings.Disabled = true;
            using (var denied = await client.GetAsync(WorktreePath(directory), token)) Check(denied.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin exposed worktree MR route"); settings.Disabled = false;
            await WorktreeFixture.Git(directory, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/fresh", fresh, "HEAD");
            Check(string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/fresh")), "Fresh fixture branch inherited tracking");
            await app.StopAsync(token);
        }
        var (restored, restoredCatalog) = Host();
        await using (restored)
        using (restoredCatalog)
        {
            await restored.Services.InitializeSessionManagementAsync(token); await restored.StartAsync(token);
            using var client = new HttpClient { BaseAddress = new(restored.Urls.Single()) };
            var first = await View(client, directory); var other = await View(client, second);
            Check(first.GetProperty("isCurrent").GetBoolean() && first.GetProperty("subscription").GetProperty("snapshot").GetProperty("iid").GetInt64() == 11 &&
                other.GetProperty("isCurrent").GetBoolean() && other.GetProperty("subscription").GetProperty("id").GetGuid() == secondSubscription, "Restart lost distinct worktree binding");
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/worktree-browser.mjs", restored.Urls.Single(), projectId.ToString(), directory, second, fresh, output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Worktree MR browser failed");
            }
            await restored.StopAsync(token);
        }
        Check(gitlab.Requests.All(item => item.Method == "GET" && item.Authenticated), "Worktree binding mutated GitLab or lost auth");
        await File.WriteAllTextAsync(Path.Combine(output, "worktree-result.json"), JsonSerializer.Serialize(new { passed = true, twoRealWorktrees = true,
            oneOwnMr = true, sourceBranchGuard = true, contextRevisionGuard = true, pathReuseGuard = true, branchSwitchGuard = true,
            legacyHistoryUnassigned = true, previousMarksPreserved = true, reviewerDirectory = second, restart = true, gitLabWrites = 0 }), token);
        Console.WriteLine("PASS own MR per actual worktree: branch/context/incarnation guards, separate reviewer directory, legacy history, restart. " + output);

        (WebApplication, PluginCatalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture(new("fixture/reviewer", "exact")));
            builder.Services.AddGitWorkspaces(); builder.Services.AddSessionManagement(database); builder.Services.AddSingleton<ISessionBackend>(wire); builder.Services.AddSingleton<ISessionTransport>(new ReviewFixtureTransport(database, wire));
            builder.Services.RemoveAll<IHostedService>();
            var found = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var host = builder.Build(); found.Map(host);
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "MR только выбранного worktree", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted reviewer", providerId = "fixture", variants = new[] { "exact" } } });
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            return (host, found);
        }
        async Task WaitReview(HttpClient client, string path, Guid requestId)
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < until)
            {
                var view = await View(client, path);
                if (view.GetProperty("subscription").GetProperty("reviews").EnumerateArray().Any(job => job.GetProperty("id").GetGuid() == requestId && job.GetProperty("status").GetString() == "Answered")) return;
                await Task.Delay(50, token);
            }
            throw new Exception("Actual private worker did not answer the addressed review " + requestId);
        }
        string WorktreePath(string path) => $"/api/plugins/gitlab-comments/projects/{projectId}/worktree?directory=" + Uri.EscapeDataString(path);
        async Task<JsonElement> View(HttpClient client, string path) => await Send(client, HttpMethod.Get, WorktreePath(path));
        async Task<JsonElement> Send(HttpClient client, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        async Task Reject(HttpClient client, string path, object body, HttpStatusCode expected)
        { using var response = await client.PostAsJsonAsync(path, body, token); Check(response.StatusCode == expected, "Expected " + expected + ": " + await response.Content.ReadAsStringAsync(token)); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
