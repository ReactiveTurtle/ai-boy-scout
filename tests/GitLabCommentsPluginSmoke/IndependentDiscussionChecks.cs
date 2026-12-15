using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using GitWorkspaces;
using TodoGraph.Plugins.Host;

internal static class IndependentDiscussionChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var data = Path.Combine(output, "independent-data"); var database = Path.Combine(output, "independent-sessions.db");
        var settings = new ProjectSettings(projectId); var profiles = new AiProfileFixture(); var wire = new ReviewWire();
        gitlab.DiscussionLimit = 3; gitlab.CompactDiscussionStates = true;
        const string codePath = "src/ОченьДлинноеИмяФайлаДляПроверкиПереносаКомментариев.cs";
        var original = string.Join('\n', Enumerable.Range(1, 25).Select(i => i == 12 ? "return value;" : i == 13 ? "// <img src=x onerror=\"globalThis.codeInjected=true\">" : $"UniqueLine{i}();")) + "\n";
        var full = Path.Combine(directory, codePath); Directory.CreateDirectory(Path.GetDirectoryName(full)!); await File.WriteAllTextAsync(full, original, token);
        await WorktreeFixture.Git(directory, token, "add", "--", codePath); await WorktreeFixture.Git(directory, token, "commit", "-m", "independent discussion evidence");
        gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = original; gitlab.CodeFiles[new string('a', 40) + ":" + codePath] = original;
        gitlab.CodeFiles[new string('1', 40) + ":src/old.cs"] = string.Join('\n', Enumerable.Range(1, 25).Select(i => $"OriginalOldLine{i}();")) + "\n";
        using var logs = LoggerFactory.Create(o => o.SetMinimumLevel(LogLevel.Critical));
        var (app, catalog) = Host(); Guid id;
        await using (app)
        using (catalog)
        {
            await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}";
            id = (await Send(http, HttpMethod.Post, prefix + "/subscriptions", await WorktreeFixture.SubscribeBody(http, projectId, directory, mrUrl, token))).GetProperty("id").GetGuid();
            var path = prefix + "/subscriptions/" + id;
            async Task<JsonElement> Current() => await Send(http, HttpMethod.Get, prefix + "/worktree?directory=" + Uri.EscapeDataString(directory));
            var view = await Current(); var item = view.GetProperty("subscription");
            object Review(string discussionId) => new { requestId = Guid.NewGuid(), discussionId,
                expectedVersion = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == discussionId).GetProperty("version").GetString(),
                expectedBinding = item.GetProperty("reviewBinding").GetString(), directory, expectedWorktreeRevision = view.GetProperty("revision").GetString(), model = "fixture/reviewer", variant = "exact" };
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gitlab.BeforeDiscussions = async () => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
            wire.NextMode = "Hold";
            var timer = Stopwatch.StartNew(); var firstRequest = Review("d-1");
            var first = await Send(http, HttpMethod.Post, path + "/reviews", firstRequest).WaitAsync(TimeSpan.FromSeconds(3), token);
            Check(first.GetProperty("phase").GetString() == "PreparingContext" && wire.Creates == 0, "POST did not return durable intent before remote context/session creation");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            var secondRequest = Review("d-2"); var second = await Send(http, HttpMethod.Post, path + "/reviews", secondRequest).WaitAsync(TimeSpan.FromSeconds(3), token);
            Check(wire.Creates == 0 && !release.Task.IsCompleted, "Independent enqueue waited for a blocked remote context");
            var third = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-3");
            var closeRequest = new { requestId = Guid.NewGuid(), discussionId = "d-3", expectedVersion = third.GetProperty("version").GetString(), expectedBinding = item.GetProperty("reviewBinding").GetString(), expectedMarkRevision = "none", state = "Done" };
            var closed = await Send(http, HttpMethod.Put, path + "/local-status", closeRequest);
            await Send(http, HttpMethod.Put, path + "/local-status", closeRequest);
            var firstDiscussion = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1");
            await Send(http, HttpMethod.Put, path + "/local-status", new { requestId = Guid.NewGuid(), discussionId = "d-1", expectedVersion = firstDiscussion.GetProperty("version").GetString(), expectedBinding = item.GetProperty("reviewBinding").GetString(), expectedMarkRevision = "none", state = "Done" });
            Check(closed.GetProperty("state").GetString() == "Done" && gitlab.ResolutionWrites == 0 && gitlab.ReplyWrites == 0, "Local close performed a GitLab write");
            release.TrySetResult(); gitlab.BeforeDiscussions = null;
            await Until(() => wire.Creates == 2 && wire.Prompts == 2);
            wire.CompleteAll(); wire.NextMode = "Normal";
            await WaitAnswered(first.GetProperty("id").GetGuid()); await WaitAnswered(second.GetProperty("id").GetGuid());
            var sentInstructions = wire.ForContext(first.GetProperty("id").GetGuid()).Instructions!;
            Check(sentInstructions.Contains("recommendationSchema 7") && sentInstructions.Contains("INVESTIGATE FIRST") && sentInstructions.Contains("independent verdict about the COMMENT") && sentInstructions.Contains("exactly FOUR fields"), "Typed relevance/research instruction was not delivered before input");
            Check(sentInstructions.Contains("FIRST ASSESS THE RELEVANCE OF THE COMMENT ITSELF") && sentInstructions.Contains("Requirements or accepted scope changed") &&
                sentInstructions.Contains("reviewer explicitly withdrew") && sentInstructions.Contains("Confirmed duplicate") && sentInstructions.Contains("not proof of a fix or local acceptance") &&
                sentInstructions.Contains("without claiming a successful build"), "Actual pre-input instructions omitted comment relevance beyond code freshness");
            Check((await Current()).GetProperty("subscription").GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() == "Done", "Late AI result reopened a discussion closed by the human during preparation");
            var creates = wire.Creates; await Send(http, HttpMethod.Post, path + "/reviews", firstRequest); Check(wire.Creates == creates, "Receipt replay created a second session");
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                var script = args.Contains("--review-controls") ? "review-controls-browser.mjs" : args.Contains("--comment-source") ? "comment-code-browser.mjs" : "independent-browser.mjs";
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/" + script, app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Compact independent Chrome scenario failed");
            }
            Check(gitlab.ResolutionWrites == 0 && gitlab.ReplyWrites == 0, "UI scenario wrote to GitLab");
            await app.StopAsync(token);
            async Task WaitAnswered(Guid requestId)
            {
                for (var attempt = 0; attempt < 200; attempt++)
                {
                    var current = (await Current()).GetProperty("subscription"); var job = current.GetProperty("reviews").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == requestId);
                    if (job.GetProperty("status").GetString() == "Answered") return;
                    if (job.GetProperty("status").GetString() is "Failed" or "Unknown") throw new Exception(job.GetRawText());
                    await Task.Delay(200, token);
                }
                throw new Exception("Review did not answer");
            }
        }
        var beforeRestart = wire.Creates; var beforePrompts = wire.Prompts;
        var (restarted, restartedCatalog) = Host();
        await using (restarted)
        using (restartedCatalog)
        {
            await restarted.Services.InitializeSessionManagementAsync(token); await restarted.StartAsync(token);
            using var http = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            var value = (await Send(http, HttpMethod.Get, $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions"))[0];
            Check(value.GetProperty("marks").GetProperty(args.Contains("--browser") ? "d-1" : "d-3").GetProperty("state").GetString() == "Done", "Restart lost local close");
            Check(wire.Creates == beforeRestart && wire.Prompts == beforePrompts, "Restart repeated session/input"); await restarted.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "independent-result.json"), JsonSerializer.Serialize(new { passed = true, immediateDurableReceipt = true,
            twoIndependentContexts = true, actualSessionManagement = true, scriptedNativeTransport = true, noGitLabWrites = true, localCloseReplay = true, restart = true, wire.Creates, wire.Prompts }), token);
        Console.WriteLine("PASS immediate durable per-discussion queue, blocked context independence, local-only close, actual SessionManagement and restart/no-replay. " + output);

        (WebApplication App, PluginCatalog Catalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddSingleton<IPluginAiProfiles>(profiles);
            builder.Services.AddGitWorkspaces(); builder.Services.AddSessionManagement(database); builder.Services.AddSingleton<ISessionBackend>(wire); builder.Services.AddSingleton<ISessionTransport>(new ReviewFixtureTransport(database, wire));
            var found = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var host = builder.Build(); found.Map(host);
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html")); host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Independent review fixture", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted review", providerId = "fixture", variants = new[] { "exact" } } });
            host.MapPost("/fixture/ai-mode/{mode}", (string mode) => { wire.NextMode = mode; return Results.Ok(); });
            host.MapPost("/fixture/complete", () => { wire.CompleteAll(); wire.NextMode = "Normal"; return Results.Ok(); });
            host.MapGet("/fixture/independent-stats", () => new { wire.Creates, wire.Prompts, gitlab.ResolutionWrites, gitlab.ReplyWrites });
            host.MapPost("/fixture/local-edit", async () => { await File.WriteAllTextAsync(full, original.Replace("return value;", "return changed_value;"), token); return Results.Ok(); });
            host.MapPost("/fixture/original-old-side", () => { gitlab.OldSidePositions = true; return Results.Ok(); });
            return (host, found);
        }
        async Task Until(Func<bool> condition) { for (var i = 0; i < 250; i++) { if (condition()) return; await Task.Delay(200, token); } throw new Exception("Concurrent native sessions did not reach input"); }
        async Task<JsonElement> Send(HttpClient http, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            using var json = JsonDocument.Parse(text); return json.RootElement.Clone();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
