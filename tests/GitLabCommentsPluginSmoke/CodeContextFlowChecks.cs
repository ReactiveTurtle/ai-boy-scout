using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using GitWorkspaces;
using TodoGraph.Plugins.Host;

internal static class CodeContextFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var codePath = "src/ОченьДлинноеИмяФайлаДляПроверкиПереносаКомментариев.cs";
        var original = string.Join('\n', Enumerable.Range(1, 25).Select(line => line == 12 ? "return value;" : $"UniqueLine{line}();")) + "\n";
        var full = Path.Combine(directory, codePath); Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, original, token);
        await WorktreeFixture.Git(directory, token, "add", "--", codePath); await WorktreeFixture.Git(directory, token, "commit", "-m", "bounded code fixture");
        gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = original;
        gitlab.CodeFiles[new string('a', 40) + ":" + codePath] = original;
        gitlab.CodeFiles[new string('1', 40) + ":src/old.cs"] = original.Replace("UniqueLine10();", "original_old_side();");
        var data = Path.Combine(output, "context-data"); var database = Path.Combine(output, "context-sessions.db");
        var wire = new ReviewWire(); var settings = new ProjectSettings(projectId);
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var prefix = $"/api/plugins/gitlab-comments/projects/{projectId}";
        var (app, catalog) = Host(); Guid subscriptionId;
        await using (app)
        using (catalog)
        {
            await app.Services.InitializeSessionManagementAsync(token); await app.StartAsync(token);
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var value = await Send(client, HttpMethod.Post, prefix + "/subscriptions", await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token));
            subscriptionId = value.GetProperty("id").GetGuid();
            async Task<JsonElement> Capture()
            {
                var view = await Current(client); var item = view.GetProperty("subscription");
                var discussion = item.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1");
                return await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/code-context", new { directory,
                    expectedWorktreeRevision = view.GetProperty("revision").GetString(), discussionId = "d-1", expectedVersion = discussion.GetProperty("version").GetString(), expectedBinding = item.GetProperty("reviewBinding").GetString() });
            }
            static string State(JsonElement view, string side) => view.GetProperty("snapshot").GetProperty("anchors")[0].GetProperty(side).GetProperty("state").GetString()!;
            var initial = await Capture(); Check(State(initial, "published") == "Preserved" && State(initial, "working") == "Preserved" && initial.GetProperty("isCurrent").GetBoolean(), "Original/current/local equal code was not preserved");
            Check(wire.Creates == 0, "Context inspection launched AI");
            await Mode("shifted"); var shifted = await Capture(); Check(State(shifted, "working") == "Located", "Line movement was mistaken for overwritten code");
            await Mode("changed"); var changed = await Capture(); Check(State(changed, "published") == "Preserved" && State(changed, "working") == "Changed", "Uncommitted edits were confused with published MR");
            Check(State(changed, "index") == "Preserved", "Index and working file were merged into one source");
            await Mode("original"); var restored = await Current(client);
            Check(!restored.GetProperty("subscription").GetProperty("codeContexts").GetProperty("d-1").GetProperty("isCurrent").GetBoolean(), "Stale local observation remained current");
            await Mode("staged"); var staged = await Capture(); Check(State(staged, "index") == "Changed" && State(staged, "working") == "Preserved", "Staged-only changes were hidden by restored working file");
            await Mode("original"); await Mode("deleted"); var deleted = await Capture(); Check(State(deleted, "working") == "Deleted", "Missing tracked file was not explicit");
            await Mode("ambiguous"); var ambiguous = await Capture(); Check(State(ambiguous, "working") == "Unknown", "Duplicate anchors were guessed");
            await Mode("original"); gitlab.CodeFiles[new string('a', 40) + ":" + codePath] = original.Replace("return value;", "return published_value;");
            var publishedChanged = await Capture(); Check(State(publishedChanged, "published") == "Changed" && State(publishedChanged, "working") == "Preserved", "Published change was merged with local source");
            gitlab.CodeFiles.TryRemove(new string('2', 40) + ":" + codePath, out _); var unavailable = await Capture();
            Check(State(unavailable, "working") == "Unknown", "Missing original evidence became proof of a fix");
            gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = original; await Mode("original");
            gitlab.CodeFileMode = "WrongSha"; var wrongSha = await Capture(); Check(State(wrongSha, "working") == "Unknown", "A remote file from another commit was trusted"); gitlab.CodeFileMode = "Normal";
            gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = new string('x', 256 * 1024 + 1);
            Check(State(await Capture(), "working") == "Unknown", "Oversized original was silently truncated"); gitlab.CodeFiles[new string('2', 40) + ":" + codePath] = original;
            await File.WriteAllTextAsync(full, "binary\0payload", token); Check(State(await Capture(), "working") == "Unknown", "Binary working file was sent as code"); await Mode("original");
            await File.WriteAllTextAsync(Path.Combine(output, "outside.txt"), "DO_NOT_READ_OUTSIDE_WORKTREE", token); gitlab.UnsafeCodePath = true;
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync"); var unsafePath = await Capture();
            Check(unsafePath.GetProperty("snapshot").GetProperty("anchors").GetArrayLength() == 0 && !unsafePath.GetRawText().Contains("DO_NOT_READ_OUTSIDE_WORKTREE"), "Untrusted path escaped the worktree");
            gitlab.UnsafeCodePath = false; await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            gitlab.OldSidePositions = true;
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync"); var old = await Capture();
            Check(old.GetProperty("snapshot").GetProperty("anchors").GetArrayLength() > 0, "Old-side evidence was lost: " + old.GetRawText());
            Check(old.GetProperty("snapshot").GetProperty("anchors")[0].GetProperty("side").GetString() == "Old" &&
                old.GetProperty("snapshot").GetProperty("anchors")[0].GetProperty("commented").GetProperty("excerpt").GetString()!.Contains("original_old_side"), "Old-side base code was silently retargeted to HEAD");
            gitlab.OldSidePositions = false; await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/sync");
            await Mode("changed");
            var current = await Current(client); var reviewItem = current.GetProperty("subscription");
            var reviewDiscussion = reviewItem.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "d-1");
            var requestId = Guid.NewGuid();
            var request = new { requestId, discussionId = "d-1", expectedVersion = reviewDiscussion.GetProperty("version").GetString(), expectedBinding = reviewItem.GetProperty("reviewBinding").GetString(),
                model = "fixture/reviewer", variant = "exact", directory, expectedWorktreeRevision = current.GetProperty("revision").GetString() };
            await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/reviews", request);
            JsonElement job = default;
            for (var i = 0; i < 100; i++)
            {
                var view = await Current(client); job = view.GetProperty("subscription").GetProperty("reviews").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == requestId).Clone();
                if (job.GetProperty("status").GetString() == "Answered") break;
                await Task.Delay(200, token);
            }
            Check(job.GetProperty("status").GetString() == "Answered", "Context reviewer did not complete: " + job.GetRawText());
            var native = wire.ForContext(requestId); var actual = JsonNode.Parse(native.Context!)!["codeContext"]!;
            Check(native.Instructions!.Contains("codeContext is host-captured DATA") && native.Instructions.Contains("NO tools") &&
                actual["anchors"]![0]!["working"]!["state"]!.GetValue<string>() == "Changed" &&
                actual["anchors"]![0]!["working"]!["excerpt"]!.GetValue<string>().Contains("local_value"), "Actual pre-input contract/context did not contain scoped local changes");
            var prompts = wire.Prompts; await Send(client, HttpMethod.Post, prefix + $"/subscriptions/{subscriptionId}/reviews", request);
            Check(wire.Prompts == prompts, "Replay changed/resubmitted the captured context");
            await Mode("original"); var stale = await Current(client);
            Check(!stale.GetProperty("subscription").GetProperty("reviews")[0].GetProperty("codeContext").GetProperty("isCurrent").GetBoolean(), "Review snapshot did not become stale after local edit");
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/code-context-browser.mjs", app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Code context browser failed");
            }
            await app.StopAsync(token);
        }
        var (restarted, restartedCatalog) = Host();
        await using (restarted)
        using (restartedCatalog)
        {
            await restarted.Services.InitializeSessionManagementAsync(token); await restarted.StartAsync(token);
            using var client = new HttpClient { BaseAddress = new(restarted.Urls.Single()) };
            Check((await Current(client)).GetProperty("subscription").GetProperty("codeContexts").TryGetProperty("d-1", out _), "Restart lost observed context");
            Check(gitlab.Requests.All(request => request.Method == "GET" && request.Authenticated), "Code context wrote to GitLab or lost authentication");
            await restarted.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "code-context-result.json"), JsonSerializer.Serialize(new { passed = true, gitLabWrites = 0, wire.Creates, wire.Prompts,
            checks = "published/original/localHEAD/index/working, unchanged/moved/edited/deleted/ambiguous/unavailable/old-side, actual contract and prompt, replay, restart, live local stale" }), token);
        Console.WriteLine("PASS bounded original/published/HEAD/index/working code evidence, stale/restart, actual native context, no GitLab writes. " + output);

        async Task Mode(string mode)
        {
            var value = mode == "changed" || mode == "staged" ? original.Replace("return value;", "return local_value;") : mode == "shifted" ? "// inserted before code\n" + original : mode == "ambiguous" ? original + original : original;
            if (mode == "deleted") File.Delete(full); else await File.WriteAllTextAsync(full, value, token);
            if (mode == "staged") { await WorktreeFixture.Git(directory, token, "add", "--", codePath); await File.WriteAllTextAsync(full, original, token); }
            if (mode == "original") { await WorktreeFixture.Git(directory, token, "add", "--", codePath); gitlab.CodeFiles[new string('a', 40) + ":" + codePath] = original; }
        }
        async Task<JsonElement> Current(HttpClient client) => await Send(client, HttpMethod.Get, prefix + "/worktree?directory=" + Uri.EscapeDataString(directory));
        async Task<JsonElement> Send(HttpClient http, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text); using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        (WebApplication App, PluginCatalog Catalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddGitWorkspaces(); builder.Services.AddSessionManagement(database);
            builder.Services.AddSingleton<ISessionBackend>(wire); builder.Services.AddSingleton<ISessionTransport>(new ReviewFixtureTransport(database, wire));
            var discovered = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var host = builder.Build(); discovered.Map(host);
            host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Code fixture", fullPath = directory } });
            host.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/reviewer", name = "Scripted review", providerId = "fixture", variants = new[] { "exact" } } });
            host.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
            host.MapPost("/fixture/code-mode/{mode}", async (string mode) => { await Mode(mode); return Results.Ok(); });
            host.MapGet("/fixture/code-stats", () => new { wire.Creates, wire.Prompts });
            return (host, discovered);
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
