using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;
using GitWorkspaces;

internal static class ConnectionFlowChecks
{
    public static async Task RunAsync(string output, string packages, string directory, string server, string mrUrl,
        GitLabFixture original, string[] args, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new Exception("This fixture verifies real Windows DPAPI; it must not substitute an unprotected key store.");
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var settings = new Settings(first, second);
        var data = Path.Combine(output, "connection-data"); var secondState = new GitLabFixture { AccessToken = "fixture-project-token-2-not-a-real-secret" };
        var remoteBuilder = WebApplication.CreateBuilder(); remoteBuilder.WebHost.UseUrls("http://127.0.0.1:0"); remoteBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
        await using var remote = remoteBuilder.Build(); remote.MapGet("/{**path}", (HttpContext context) => secondState.Handle(context));
        await remote.StartAsync(token); var secondServer = remote.Urls.Single(); secondState.Server = secondServer;
        using var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Critical));
        var (app, catalog) = Host();
        await using (app)
        using (catalog)
        {
            await app.StartAsync(token); using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var initial = await Send(client, HttpMethod.Get, Connection(first));
            Check(initial.GetProperty("source").GetString() == "Environment" && initial.GetProperty("authenticated").GetBoolean(), "Existing configured environment no longer works");
            var initialSecond = await Send(client, HttpMethod.Get, Connection(second));
            var firstSaved = await Save(client, first, server, original.AccessToken, Revision(initial));
            Check(firstSaved.GetProperty("source").GetString() == "Project" && firstSaved.GetProperty("verifiedAt").ValueKind == JsonValueKind.String, "Project connection not verified/saved");
            Check((await Send(client, HttpMethod.Get, Connection(second))).GetRawText() == initialSecond.GetRawText(), "First project's settings changed another project");
            var saved = await Save(client, second, secondServer, secondState.AccessToken, Revision(initialSecond));
            // The real synchronous reader coordinator makes publication wait
            // until its complete old connection record has been read/closed.
            var storeType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("TodoGraph.GitLabCommentsPlugin.ReviewStore")).Single(type => type is not null)!;
            var coordinate = storeType.GetMethod("WithSnapshotLock", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            using (var held = new ManualResetEventSlim())
            using (var releaseReader = new ManualResetEventSlim())
            {
                var previousRevision = Revision(firstSaved); string? observed = null;
                var oldReader = Task.Run(() => coordinate.Invoke(null, [Path.Combine(data, "connections", first.ToString("N") + ".json"), (Action)(() =>
                {
                    using var stream = new FileStream(Path.Combine(data, "connections", first.ToString("N") + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var old = JsonDocument.Parse(stream); observed = old.RootElement.GetProperty("revision").GetString(); held.Set();
                    if (!releaseReader.Wait(TimeSpan.FromSeconds(15), token)) throw new Exception("Test reader release timed out");
                })]), token);
                Check(held.Wait(TimeSpan.FromSeconds(15), token), "Coordinated settings reader not held");
                try
                {
                    var update = Save(client, first, server, null, previousRevision); await Task.Delay(100, token);
                    Check(!update.IsCompleted, "Settings writer did not wait for the coordinated reader");
                    releaseReader.Set(); await oldReader; firstSaved = await update;
                    Check(observed == previousRevision && Revision(firstSaved) != previousRevision, "Coordinated settings read saw a partial/new generation");
                }
                finally { releaseReader.Set(); await oldReader; }
            }
            var concurrentFailures = new ConcurrentQueue<string>(); var concurrentReads = 0;
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
                {
                    try
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            using var response = await client.GetAsync(Connection(first), stop.Token);
                            var text = await response.Content.ReadAsStringAsync(stop.Token); Interlocked.Increment(ref concurrentReads);
                            if (!response.IsSuccessStatusCode) concurrentFailures.Enqueue(((int)response.StatusCode) + ": " + text);
                            else
                            {
                                using var parsed = JsonDocument.Parse(text);
                                Check(parsed.RootElement.GetProperty("configured").GetBoolean() && !text.Contains(original.AccessToken), "Torn/secret-bearing concurrent connection read");
                            }
                        }
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                }, token)).ToArray();
                try { for (var index = 0; index < 30; index++) firstSaved = await Save(client, first, server, null, Revision(firstSaved)); }
                finally { stop.Cancel(); await Task.WhenAll(readers); }
            }
            Check(concurrentReads > 0 && concurrentFailures.IsEmpty, "Concurrent connection read/replace failed: " + string.Join("; ", concurrentFailures));
            var firstSubscription = await Send(client, HttpMethod.Post, Subscriptions(first), await WorktreeFixture.SubscribeBody(client, first, directory, mrUrl, token));
            var secondUrl = secondServer + "/group/subgroup/project/-/merge_requests/7";
            await Send(client, HttpMethod.Post, Subscriptions(second), await WorktreeFixture.SubscribeBody(client, second, directory, secondUrl, token));
            Check(original.Requests.All(item => item.Authenticated) && secondState.Requests.All(item => item.Authenticated), "Project token was sent to the wrong server");
            var originalId = firstSubscription.GetProperty("id").GetGuid();
            var discussion = firstSubscription.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "d-1");
            await Send(client, HttpMethod.Put, Subscriptions(first) + $"/{originalId}/mark", new { discussionId = "d-1", expectedVersion = discussion.GetProperty("version").GetString(), state = "Selected" });
            var revision = Revision(firstSaved);
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server, token = original.AccessToken, expectedRevision = "environment" }, HttpStatusCode.Conflict);
            Check(Revision(await Send(client, HttpMethod.Get, Connection(first))) == revision, "Stale save changed credentials");
            var beforeInvalid = original.Requests.Count;
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = "http://insecure.example", token = original.AccessToken, expectedRevision = revision }, HttpStatusCode.BadRequest);
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server + "?query=forbidden", token = original.AccessToken, expectedRevision = revision }, HttpStatusCode.BadRequest);
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server, token = "forbidden\r\nheader", expectedRevision = revision }, HttpStatusCode.BadRequest);
            Check(original.Requests.Count == beforeInvalid, "Invalid server/token triggered outbound request");
            var reads = secondState.Requests.Count;
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = secondServer, token = (string?)null, expectedRevision = revision }, HttpStatusCode.BadRequest);
            Check(secondState.Requests.Count == reads, "Keeping token sent it to a new server");
            foreach (var mode in new[] { "Unauthorized", "Throttle", "Redirect", "MalformedUser" })
            {
                original.Mode = mode;
                await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server, token = original.AccessToken, expectedRevision = revision }, HttpStatusCode.Conflict);
                Check(Revision(await Send(client, HttpMethod.Get, Connection(first))) == revision, mode + " replaced the last working settings");
            }
            original.Mode = "Normal"; Check(original.RedirectHits == 0, "Connection verification followed redirect");
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server, token = "fixture-rejected-token", expectedRevision = revision }, HttpStatusCode.Conflict);
            // A new explicit save can retain the existing secret only on its same normalized server.
            firstSaved = await Save(client, first, server + "/", null, revision); revision = Revision(firstSaved);
            var file = Path.Combine(data, "connections", first.ToString("N") + ".json");
            var persisted = await File.ReadAllTextAsync(file, token);
            Check(!persisted.Contains(original.AccessToken) && !persisted.Contains(secondState.AccessToken), "Token stored in plaintext");
            Check(Directory.GetFiles(Path.Combine(data, "connections", "keys"), "*.xml").All(path => File.ReadAllText(path).Contains("encryptedSecret")), "Data Protection key ring is not encrypted at rest");
            // Purpose binds encryption to both project and exact canonical instance.
            var otherFile = Path.Combine(data, "connections", second.ToString("N") + ".json"); var otherOriginal = await File.ReadAllTextAsync(otherFile, token);
            var swapped = JsonNode.Parse(otherOriginal)!; swapped["protectedToken"] = JsonNode.Parse(persisted)!["protectedToken"]!.DeepClone();
            await File.WriteAllTextAsync(otherFile, swapped.ToJsonString(), token);
            var unavailable = await Send(client, HttpMethod.Get, Connection(second));
            Check(!unavailable.GetProperty("configured").GetBoolean() && unavailable.GetProperty("error").ValueKind == JsonValueKind.String, "Another project's ciphertext was accepted or silently fell back");
            await File.WriteAllTextAsync(otherFile, otherOriginal, token);
            settings.Disabled.Add(first); var beforeDisabledReads = original.Requests.Count;
            await Reject(client, HttpMethod.Put, Connection(first), new { serverUrl = server, token = original.AccessToken, expectedRevision = revision }, HttpStatusCode.Forbidden);
            Check(original.Requests.Count == beforeDisabledReads, "Disabled settings operation contacted GitLab"); settings.Disabled.Remove(first);
            var foreignPath = Connection(first);
            using (var foreign = new HttpRequestMessage(HttpMethod.Put, foreignPath) { Content = JsonContent.Create(new { serverUrl = server, token = original.AccessToken, expectedRevision = revision }) })
            { foreign.Headers.Add("Origin", "https://foreign.example"); using var response = await client.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin secret setter admitted"); }
            await Reject(client, HttpMethod.Put, Connection(Guid.NewGuid()), new { serverUrl = server, token = original.AccessToken, expectedRevision = "environment" }, HttpStatusCode.NotFound);
            // Hold an in-flight page and switch credentials while it is running. The old
            // operation must keep its own token, and must not publish a late snapshot.
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            original.BeforeDiscussions = async () => { reached.TrySetResult(); await release.Task.WaitAsync(token); };
            var syncTask = Send(client, HttpMethod.Post, Subscriptions(first) + $"/{originalId}/sync");
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            firstSaved = await Save(client, first, secondServer, secondState.AccessToken, revision);
            original.BeforeDiscussions = null; release.SetResult();
            var oldResult = await syncTask;
            Check(oldResult.GetProperty("error").ValueKind == JsonValueKind.String && oldResult.GetProperty("historyCount").GetInt32() == 1,
                "Late old-connection snapshot applied after settings change");
            // The only unauthenticated request above was the deliberately rejected token.
            Check(original.Requests.Count(item => !item.Authenticated) == 1, "In-flight request mixed old server with new credentials");
            firstSaved = await Save(client, first, server, original.AccessToken, Revision(firstSaved));
            await Send(client, HttpMethod.Post, Connection(first) + "/disconnect", new { expectedRevision = Revision(firstSaved) });
            var disconnected = await Send(client, HttpMethod.Get, Connection(first));
            Check(!disconnected.GetProperty("configured").GetBoolean() && disconnected.GetProperty("source").GetString() == "Disconnected", "Disconnect fell back to environment credentials");
            var count = original.Requests.Count;
            var failedSync = await Send(client, HttpMethod.Post, Subscriptions(first) + $"/{originalId}/sync");
            Check(failedSync.GetProperty("error").ValueKind == JsonValueKind.String && original.Requests.Count == count &&
                failedSync.GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() == "Selected", "Disconnect contacted GitLab or lost local mark/history");
            await app.StopAsync(token);
        }
        // New real plugin instance, same isolated data: DPAPI decrypt and explicit
        // disconnect survive restart without consulting another project's account.
        var (restored, restoredCatalog) = Host();
        await using (restored)
        using (restoredCatalog)
        {
            await restored.StartAsync(token); using var client = new HttpClient { BaseAddress = new(restored.Urls.Single()) };
            Check((await Send(client, HttpMethod.Get, Connection(first))).GetProperty("source").GetString() == "Disconnected", "Restart revived disconnected environment account");
            var secondValue = await Send(client, HttpMethod.Get, Connection(second));
            Check(secondValue.GetProperty("authenticated").GetBoolean() && secondValue.GetProperty("serverUrl").GetString() == secondServer + "/", "Restart lost/decrypted wrong project account");
            await Send(client, HttpMethod.Post, Subscriptions(second) + "/" + (await Send(client, HttpMethod.Get, Subscriptions(second)))[0].GetProperty("id").GetGuid() + "/sync");
            if (args.Contains("--browser"))
            {
                var start = new ProcessStartInfo("node") { UseShellExecute = false };
                foreach (var value in new[] { "tests/GitLabCommentsPluginSmoke/connection-browser.mjs", restored.Urls.Single(), first.ToString(), second.ToString(), server, output }) start.ArgumentList.Add(value);
                using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Project connection browser failed");
            }
            await restored.StopAsync(token);
        }
        Check(original.Requests.Concat(secondState.Requests).All(item => item.Method == "GET"), "Settings verification wrote to GitLab");
        await File.WriteAllTextAsync(Path.Combine(output, "connection-result.json"), JsonSerializer.Serialize(new
        { passed = true, actualDpapi = true, twoProjects = true, noSecretInResponses = true, encryptedKeysAndToken = true, restart = true,
            staleSaveRejected = true, wrongServerKeepRejected = true, redirectRejected = true, disconnectNoFallback = true, pinnedInFlightCredentials = true,
            concurrentConnectionReadReplace = true, writerWaitedForCoordinatedOldSettingsRead = true, gitLabWrites = 0 }), token);
        Console.WriteLine("PASS project GitLab connection: real DPAPI, two projects, account validation, secret non-leak, revision guards, pinned in-flight credentials, disconnect/restart. " + output);

        (WebApplication, PluginCatalog) Host()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = original.AccessToken; builder.Configuration["GitLabComments:DataDirectory"] = data;
            builder.Configuration["GitLabComments:AutomaticCodeContexts"] = "false";
            builder.Services.AddSingleton<IPluginProjectContext>(new Context(first, second, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture());
            builder.Services.AddGitWorkspaces();
            builder.Services.RemoveAll<IHostedService>();
            var discovered = PluginCatalog.Discover(builder.Services, packages, loggers.CreateLogger("Plugins"));
            var host = builder.Build(); discovered.Map(host);
            host.MapGet("/api/projects", () => new[] { new { id = first, name = "Первый проект — настройка только для всех его worktree", fullPath = directory }, new { id = second, name = "Второй проект", fullPath = directory } });
            host.MapGet("/api/projects/{id:guid}/tasks", () => Array.Empty<object>());
            host.MapGet("/api/opencode/models", () => Array.Empty<object>());
            host.MapGet("/", () => Results.Content(FixturePage.Create(first, directory), "text/html"));
            return (host, discovered);
        }
        string Connection(Guid id) => $"/api/plugins/gitlab-connection/projects/{id}/connection";
        string Subscriptions(Guid id) => $"/api/plugins/gitlab-comments/projects/{id}/subscriptions";
        async Task<JsonElement> Save(HttpClient client, Guid id, string url, string? secret, string revision) =>
            await Send(client, HttpMethod.Put, Connection(id), new { serverUrl = url, token = secret, expectedRevision = revision });
        async Task<JsonElement> Send(HttpClient client, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path); if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, method + " " + path + " " + response.StatusCode + " " + text);
            Check(!text.Contains(original.AccessToken) && !text.Contains(secondState.AccessToken) && !text.Contains("fixture-rejected-token"), "API response exposed token");
            using var document = JsonDocument.Parse(text); return document.RootElement.Clone();
        }
        async Task Reject(HttpClient client, HttpMethod method, string path, object body, HttpStatusCode status)
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) }; using var response = await client.SendAsync(request, token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check(response.StatusCode == status, "Expected " + status + ", got " + response.StatusCode + ": " + text);
            Check(!text.Contains(original.AccessToken) && !text.Contains(secondState.AccessToken), "Failure response exposed token");
        }
    }
    private sealed class Context(Guid first, Guid second, string directory) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == first || id == second ? Task.FromResult(directory) : throw new KeyNotFoundException();
        public Task DemandIdleAsync(Guid id, string path, CancellationToken token) => throw new Exception("Connection settings must not mutate a worktree");
    }
    private sealed class Settings(Guid first, Guid second) : IPluginProjectSettings
    {
        public HashSet<Guid> Disabled = [];
        public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => id == first || id == second
            ? Task.FromResult<IReadOnlySet<string>>(Disabled.Contains(id) ? new HashSet<string> { "gitlab-connection" } : new HashSet<string>()) : throw new KeyNotFoundException();
        public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
    private static string Revision(JsonElement value) => value.GetProperty("revision").GetString()!;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
