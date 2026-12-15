using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

internal static class MrSearchFlowChecks
{
    private const string SelectedBranch = "feature/review", NeighborBranch = "feature/other";
    private const string OldTime = "2026-01-01T00:00:00Z";
    private const string MetadataBranch = "feature/metadata-timeout";

    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var addressed = args.Contains("--addressed-tags");
        Guid? otherProject = addressed ? Guid.NewGuid() : null;
        var settings = new ProjectSettings(projectId, otherProject);
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret;
        builder.Configuration["GitLabComments:DataDirectory"] = Path.Combine(output, "search-data");
        var snapshots = Path.Combine(output, "background-reads");
        if (addressed || args.Contains("--tags")) builder.Configuration["BackgroundReadCache:DataDirectory"] = snapshots;
        var projects = new Projects(projectId, directory, otherProject);
        var addressedContext = addressed ? new AddressedProjectContext(projects, settings, projectId, directory, new HttpContextAccessor()) : null;
        if (addressedContext is not null) builder.Services.AddSingleton(addressedContext.Http);
        builder.Services.AddSingleton<IPluginProjectContext>(addressedContext is null ? projects : addressedContext);
        builder.Services.AddSingleton<IPluginProjectSettings>(addressedContext is null ? settings : addressedContext);
        builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture()); builder.Services.AddGitWorkspaces();
        var summary = new IdentitySearchChecks.ForbiddenSummary();
        if (args.Contains("--identity-search"))
        {
            builder.Services.RemoveAll<ModuleContracts.GitWorkspaces.IGitWorktreeSummaryReader>();
            builder.Services.AddSingleton<ModuleContracts.GitWorkspaces.IGitWorktreeSummaryReader>(summary);
        }
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        builder.Services.RemoveAll<IHostedService>();
        using var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app);
        app.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Автопоиск MR ветки", fullPath = directory } });
        app.MapGet("/api/opencode/models", () => Array.Empty<object>());
        app.MapGet("/", () => Results.Content(FixturePage.Create(projectId, directory), "text/html"));
        var fixture = addressed ? await SeedAddressedTags(snapshots, directory, projectId, server, token) : default;
        await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        if (args.Contains("--identity-search"))
        {
            await IdentitySearchChecks.Run(http, directory, projectId, server, gitlab, settings, projects, summary, token, args.Contains("--identity-search-probe"));
            return;
        }
        if (otherProject is { } secondProject)
        {
            await CheckAddressedTags(http, fixture, directory, projectId, secondProject, addressedContext!, gitlab, token);
            return;
        }
        var api = $"/api/plugins/gitlab-comments/projects/{projectId}/";
        string Search(string path) => api + "merge-requests?directory=" + Uri.EscapeDataString(path);
        async Task<JsonElement> Find() { using var response = await http.GetAsync(Search(directory), token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonSerializer.Deserialize<JsonElement>(text); }
        async Task Reject(HttpStatusCode status) { using var response = await http.GetAsync(Search(directory), token); Check(response.StatusCode == status, await response.Content.ReadAsStringAsync(token)); }

        Check((await Find()).GetProperty("warning").ValueKind == JsonValueKind.String && gitlab.Requests.Count == 0, "Missing remote made outbound requests or looked successful");
        await WorktreeFixture.Git(directory, token, "remote", "add", "origin", server + "/group/subgroup/project.git");
        var one = await Find(); Check(one.GetProperty("candidates").GetArrayLength() == 1, "Exact branch not found");
        Check(!one.GetProperty("candidates")[0].GetProperty("draft").GetBoolean(), "Review-ready MR marked as draft");
        gitlab.SearchMode = "Draft";
        Check((await Find()).GetProperty("candidates")[0].GetProperty("draft").GetBoolean(), "Draft MR indistinguishable from review-ready MR");
        gitlab.SearchMode = "Large";
        Check((await Find()).GetProperty("candidates")[0].GetProperty("title").GetString()!.Length == 1100000, "Large SDK response truncated");
        using (var denied = await http.GetAsync($"/api/plugins/gitlab-connection/projects/{projectId}/read?revision=environment&resource=user", token))
            Check(denied.StatusCode == HttpStatusCode.Forbidden, "Direct access to authenticated transport");
        gitlab.SearchMode = "Normal";
        Check(!one.GetRawText().Contains(GitLabFixture.Secret) && string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "status", "--porcelain")), "Search exposed token or changed Git");
        await WorktreeFixture.Git(directory, token, "remote", "add", "alias", server + "/group/subgroup/project.git");
        var before = gitlab.Requests.Count; await Find(); Check(gitlab.Requests.Count - before == 2, "Remote aliases not deduplicated");
        foreach (var mode in new[] { "WrongSource", "Fork" }) { gitlab.SearchMode = mode; Check((await Find()).GetProperty("candidates").GetArrayLength() == 0, mode + " candidate leaked"); }
        gitlab.SearchMode = "Closed"; Check((await Find()).GetProperty("candidates")[0].GetProperty("state").GetString() == "closed", "Closed MR history missing");
        gitlab.SearchMode = "Many"; Check((await Find()).GetProperty("candidates").GetArrayLength() == 101, "Pagination truncated");
        gitlab.SearchMode = "ManyNoHeaders"; Check((await Find()).GetProperty("candidates").GetArrayLength() == 101, "Missing pagination headers truncated results");
        foreach (var mode in new[] { "BadPages", "Malformed", "Foreign", "Duplicate" }) { gitlab.SearchMode = mode; await Reject(mode == "Foreign" ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict); }
        gitlab.SearchMode = "Normal";
        gitlab.BeforeSearch = async () => { gitlab.BeforeSearch = null; await WorktreeFixture.Git(directory, token, "commit", "--allow-empty", "-m", "change during search"); };
        await Reject(HttpStatusCode.Conflict);
        var freshSearch = await Find();
        var view = await http.GetFromJsonAsync<JsonElement>(api + "worktree?directory=" + Uri.EscapeDataString(directory), token);
        object AutomaticBody() => new { mergeRequestUrl = freshSearch.GetProperty("candidates")[0].GetProperty("url").GetString(), directory,
            expectedWorktreeToken = view.GetProperty("token").GetString(), expectedWorktreeRevision = view.GetProperty("revision").GetString(),
            discovery = new { projectId = 42, connectionRevision = freshSearch.GetProperty("connectionRevision").GetString(), projects = new[] { "group/subgroup/project" } } };
        foreach (var mode in new[] { "ForkMr", "ClosedMr" })
        {
            gitlab.Mode = mode;
            using var denied = await http.PostAsJsonAsync(api + "subscriptions", AutomaticBody(), token);
            Check(denied.StatusCode == HttpStatusCode.Conflict, "Changed source project/state admitted automatic binding");
        }
        gitlab.Mode = "Normal";
        gitlab.BeforeDiscussions = async () =>
        {
            gitlab.BeforeDiscussions = null;
            await WorktreeFixture.Git(directory, token, "remote", "remove", "origin");
            await WorktreeFixture.Git(directory, token, "remote", "remove", "alias");
        };
        using (var denied = await http.PostAsJsonAsync(api + "subscriptions", AutomaticBody(), token))
            Check(denied.StatusCode == HttpStatusCode.Conflict, "Remote changed during read admitted automatic binding");
        await WorktreeFixture.Git(directory, token, "remote", "add", "origin", server + "/group/subgroup/project.git");
        before = gitlab.Requests.Count; settings.Disabled = true; await Reject(HttpStatusCode.Forbidden); settings.Disabled = false;
        Check(gitlab.Requests.Count == before, "Disabled search called GitLab");
        await WorktreeFixture.Git(directory, token, "switch", "--detach"); before = gitlab.Requests.Count; await Reject(HttpStatusCode.Conflict);
        Check(gitlab.Requests.Count == before, "Detached search called GitLab"); await WorktreeFixture.Git(directory, token, "switch", "feature/review");
        // Exercise URL canonicalization without network or a plugin implementation reference.
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "GitLabMrSearch.Plugin");
        var accessType = assembly.GetType("TodoGraph.GitLabCommentsPlugin.GitLabAccess")!;
        var access = Activator.CreateInstance(accessType, [projectId, System.Text.Json.Nodes.JsonNode.Parse("""{"serverUrl":"https://gitlab.example/gitlab/","revision":"fixture","authenticated":false}""")]);
        var parse = assembly.GetType("TodoGraph.GitLabCommentsPlugin.GitLabRemotes")!.GetMethod("RemoteProject")!;
        foreach (var url in new[] { "https://gitlab.example/gitlab/group/subgroup/project.git", "git@gitlab.example:group/subgroup/project.git", "ssh://git@gitlab.example:2222/group/subgroup/project.git" })
            Check((string?)parse.Invoke(null, [access, url]) == "group/subgroup/project", "Remote parsing failed " + url);
        foreach (var url in new[] { "https://foreign.example/group/project.git", "https://secret@gitlab.example/gitlab/group/project.git", "git@gitlab.example:../group/project.git", "C:\\repo", "https://gitlab.example/gitlab/group%2Fother/project.git" })
            Check(parse.Invoke(null, [access, url]) is null, "Unsafe remote accepted " + url);
        var directories = new Dictionary<string, string> { ["unique"] = directory };
        foreach (var name in new[] { "empty", "multiple", "failure", "other" })
        {
            var path = Path.Combine(output, "worktree-" + name); directories[name] = path;
            await WorktreeFixture.Git(directory, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/" + name, path, "HEAD");
            Check(string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/" + name)), "Fixture assigned tracking");
        }
        gitlab.Branches[8] = "feature/multiple"; gitlab.Branches[9] = "feature/multiple"; gitlab.Branches[10] = "feature/other";
        Check((await http.GetFromJsonAsync<JsonElement>(api + "subscriptions", token)).GetArrayLength() == 0, "Search persisted an unsolicited binding");
        if (args.Contains("--tags"))
        {
            gitlab.SearchMode = "Tags";
            await File.WriteAllTextAsync(Path.Combine(output, "search-targets.json"), JsonSerializer.Serialize(directories), token);
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/mr-tags.mjs", app.Urls.Single(), projectId.ToString(), output, args[Array.IndexOf(args, "--tags") + 1] }) start.ArgumentList.Add(argument);
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome MR tag checks failed");
        }
        if (args.Contains("--browser"))
        {
            await File.WriteAllTextAsync(Path.Combine(output, "search-targets.json"), JsonSerializer.Serialize(directories), token);
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/GitLabCommentsPluginSmoke/mr-search-browser.mjs", app.Urls.Single(), projectId.ToString(), output }) start.ArgumentList.Add(argument);
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome search checks failed");
        }
        Check(gitlab.Requests.All(item => item.Method == "GET" && item.Authenticated), "Search wrote GitLab or lost authentication");
        Check(string.IsNullOrWhiteSpace(await WorktreeFixture.Git(directory, token, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/review")), "Search changed tracking");
        await File.WriteAllTextAsync(Path.Combine(output, "search-result.json"), JsonSerializer.Serialize(new { passed = true, exactSourceProject = true, pagination = true, changedWorktreeRejected = true, disabled = true, detached = true, remoteParsing = true, noGitLabWrites = true }), token);
        Console.WriteLine("PASS deterministic exact-branch MR search: real Git/HTTP/plugin DLL, pagination, project/branch/remote/disable guards. " + output);
    }

    private static async Task<(string Neighbor, string Missing, string File, string Legacy)> SeedAddressedTags(
        string snapshots, string repository, Guid project, string server, CancellationToken token)
    {
        var neighbor = Path.Combine(Path.GetDirectoryName(repository)!, "neighbor-worktree");
        var missing = Path.Combine(Path.GetDirectoryName(repository)!, "removed-worktree");
        await WorktreeFixture.Git(repository, token, "remote", "add", "origin", server + "/group/subgroup/project.git");
        await WorktreeFixture.Git(repository, token, "worktree", "add", "--no-track", "-b", NeighborBranch, neighbor, "HEAD");
        var root = Path.Combine(snapshots, "gitlab-mr-search", "read-snapshots");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(project + "\n\ncatalog"))) + ".json");
        object OldRow(string path, string branch, int iid) => new { path, branch, pending = true, observedAt = OldTime,
            items = new[] { new { iid, state = "merged", url = server + $"/group/subgroup/project/-/merge_requests/{iid}" } } };
        var legacy = JsonSerializer.Serialize(new { projectId = project, repository, directory = "", part = "catalog", updatedAt = OldTime,
            snapshot = new { rows = new[] { OldRow(repository, SelectedBranch, 101), OldRow(neighbor, NeighborBranch, 102),
                OldRow(repository, NeighborBranch, 103), OldRow(missing, NeighborBranch, 104) } } });
        await File.WriteAllTextAsync(file, legacy, token);
        return (neighbor, missing, file, legacy);
    }

    private static async Task CheckAddressedTags(HttpClient http, (string Neighbor, string Missing, string File, string Legacy) fixture,
        string repository, Guid project, Guid otherProject, AddressedProjectContext context, GitLabFixture gitlab, CancellationToken token)
    {
        var (neighbor, missing, file, legacy) = fixture;
        string Api(Guid id) => $"/api/plugins/gitlab-mr-search/projects/{id}/";
        string DirectoryQuery(string path) => "directory=" + Uri.EscapeDataString(path);
        string RefreshUrl(string path, string branch) => Api(project) + "tags/refresh?" + DirectoryQuery(path) + "&branch=" + Uri.EscapeDataString(branch);
        Task<JsonElement> Read() => http.GetFromJsonAsync<JsonElement>(Api(project) + "tags", token);
        async Task<JsonElement> Admit(string path, string branch, CancellationToken ct)
        {
            using var response = await http.PostAsync(RefreshUrl(path, branch), null, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            Check(response.StatusCode == HttpStatusCode.Accepted, $"Refresh {branch}: expected 202, received {(int)response.StatusCode} {text}");
            var row = JsonSerializer.Deserialize<JsonElement>(text);
            Check(Text(row, "path") == path && Text(row, "branch") == branch && Attempt(row) != Guid.Empty, text);
            return row;
        }
        Task<JsonElement> Refresh() => Admit(repository, SelectedBranch, token);
        static JsonElement Row(JsonElement view, string path, string branch) => view.GetProperty("snapshot").GetProperty("rows").EnumerateArray()
            .Single(row => Text(row, "path") == path && Text(row, "branch") == branch);
        static string? Text(JsonElement json, string key) => json.GetProperty(key).GetString();
        static Guid Attempt(JsonElement row) => row.GetProperty("attemptId").GetGuid();
        static int Iid(JsonElement row) => row.GetProperty("items")[0].GetProperty("iid").GetInt32();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        gitlab.BeforeBranchSearch = branch => { calls.Enqueue(branch); return Task.CompletedTask; };
        try
        {
            var passive = await Read();
            var neighborBefore = Row(passive, neighbor, NeighborBranch).GetRawText();
            Check(!passive.GetProperty("updating").GetBoolean(), "Legacy pending rows must not resume a sweep");
            foreach (var row in passive.GetProperty("snapshot").GetProperty("rows").EnumerateArray())
                Check(Text(row, "state") == "Ready" && !row.TryGetProperty("pending", out _), row.GetRawText());
            Check((await Read()).GetRawText() == passive.GetRawText() && gitlab.Requests.Count == 0 && calls.IsEmpty &&
                await File.ReadAllTextAsync(file, token) == legacy, "Repeated GET must be passive and leave the legacy file intact");
            foreach (var url in new[] { Api(project) + "tags/refresh", RefreshUrl("relative", SelectedBranch), RefreshUrl(repository, "feature/../invalid") })
            {
                using var invalid = await http.PostAsync(url, null, token);
                Check(invalid.StatusCode == HttpStatusCode.BadRequest, $"Structurally invalid refresh: expected 400, received {(int)invalid.StatusCode}");
            }
            Check(!context.Worker.Entered.Task.IsCompleted, "Structurally invalid refresh entered worker validation");
            Check((await Read()).GetRawText() == passive.GetRawText() && gitlab.Requests.Count == 0 && calls.IsEmpty &&
                await File.ReadAllTextAsync(file, token) == legacy, "Rejected refresh changed the queue or snapshot, or called GitLab");

            using (var metadataLimit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                metadataLimit.CancelAfter(TimeSpan.FromSeconds(12)); // Longer than the server deadline; only a test failure bound.
                try
                {
                    using var response = await http.PostAsync(RefreshUrl(repository, MetadataBranch), null, metadataLimit.Token);
                    Check(response.StatusCode == HttpStatusCode.Conflict, $"Stalled metadata: expected 409, received {(int)response.StatusCode}");
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(metadataLimit.Token);
                    Check(Text(error, "error") == "Не удалось вовремя получить сведения о проекте. Повторите вручную.", "Wrong metadata timeout error");
                    Check(context.Metadata.Entered.Task.IsCompletedSuccessfully && context.MetadataCanceled.Task.IsCompletedSuccessfully &&
                        !context.Metadata.Release.Task.IsCompleted, "The second metadata lookup must end by server cancellation, not fixture release");
                }
                finally { context.Metadata.Release.TrySetResult(); }
            }
            Check(!context.Worker.Entered.Task.IsCompleted && (await Read()).GetRawText() == passive.GetRawText() &&
                gitlab.Requests.Count == 0 && calls.IsEmpty && await File.ReadAllTextAsync(file, token) == legacy,
                "Metadata timeout admitted a job, changed the snapshot, or called GitLab");

            var staleAddresses = new[] { (Path: repository, Branch: NeighborBranch), (Path: missing, Branch: NeighborBranch),
                (Path: missing, Branch: "feature/queued-one"), (Path: missing, Branch: "feature/queued-two") };
            var staleAttempts = new List<Guid>();
            using (var phase = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                phase.CancelAfter(TimeSpan.FromSeconds(12)); // Failure bound only; synchronization comes from the gates.
                var ct = phase.Token;
                // Both interactive calls stop at the exact repository lookup, before Git or GitLab.
                var firstFind = Find(project, repository, ct);
                var secondFind = Find(otherProject, neighbor, ct);
                try
                {
                    await Task.WhenAll(context.Interactive.Entered.Task, context.SecondInteractive.Entered.Task).WaitAsync(ct);
                    // This branch exists, but is registered to the neighbor. The worker must check the pair, not just the branch.
                    var first = await Admit(repository, NeighborBranch, ct);
                    staleAttempts.Add(Attempt(first));
                    Check(Text(first, "state") == "Queued", first.GetRawText());
                    await CheckStaleState("Queued");
                    Check(!context.Worker.Entered.Task.IsCompleted && !firstFind.IsCompleted && !secondFind.IsCompleted,
                        "POST and the Queued read must complete while both interactive slots are held and before worker validation");

                    context.Interactive.Release.TrySetResult();
                    await CheckStopped(firstFind);
                    await context.Worker.Entered.Task.WaitAsync(ct);
                    await CheckStaleState("Running");

                    foreach (var (path, branch) in staleAddresses.Skip(1))
                    {
                        var queued = await Admit(path, branch, ct);
                        Check(Text(queued, "state") == "Queued", queued.GetRawText());
                        staleAttempts.Add(Attempt(queued));
                    }
                    using (var full = await http.PostAsync(RefreshUrl(missing, "feature/over-quota"), null, ct))
                        Check(full.StatusCode == HttpStatusCode.TooManyRequests, $"Fifth project attempt: expected 429, received {(int)full.StatusCode}");
                    var duplicate = await Admit(repository, NeighborBranch, ct);
                    Check(Text(duplicate, "state") == "Running" && Attempt(duplicate) == staleAttempts[0], "Duplicate at quota did not coalesce with the running attempt");
                    Check(!context.Worker.Release.Task.IsCompleted, "Running duplicate POST must return while worker validation is held");
                    var queuedDuplicate = await Admit(missing, NeighborBranch, ct);
                    Check(Text(queuedDuplicate, "state") == "Queued" && Attempt(queuedDuplicate) == staleAttempts[1], "Duplicate at quota did not coalesce with the queued attempt");

                    var busy = await Find(otherProject, repository, ct);
                    Check(busy.Status == HttpStatusCode.Conflict && ErrorContains(busy.Body, "Поиск MR занят"),
                        $"Interactive find must share the worker's owner-wide limit: expected busy 409, received {(int)busy.Status}");
                    context.SecondInteractive.Release.TrySetResult();
                    await CheckStopped(secondFind);
                }
                finally
                {
                    context.Interactive.Release.TrySetResult();
                    context.SecondInteractive.Release.TrySetResult();
                    context.Worker.Release.TrySetResult();
                    await Task.WhenAll((Task)firstFind, secondFind).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                async Task CheckStaleState(string state)
                {
                    var view = await http.GetFromJsonAsync<JsonElement>(Api(project) + "tags", ct);
                    var row = Row(view, repository, NeighborBranch);
                    Check(view.GetProperty("updating").GetBoolean() && Text(row, "state") == state &&
                        Attempt(row) == staleAttempts[0] && Iid(row) == 103 && Text(row, "observedAt") == OldTime, row.GetRawText());
                    Check(Row(view, neighbor, NeighborBranch).GetRawText() == neighborBefore, "Neighbor changed while stale address was " + state);
                }

                static async Task CheckStopped(Task<(HttpStatusCode Status, string Body)> find)
                {
                    var stopped = await find;
                    Check(stopped.Status == HttpStatusCode.Conflict && ErrorContains(stopped.Body, AddressedProjectContext.StopFind),
                        $"Held find must stop at the fixture seam: expected fixture 409, received {(int)stopped.Status}");
                }

                static bool ErrorContains(string body, string expected) =>
                    JsonSerializer.Deserialize<JsonElement>(body).TryGetProperty("error", out var error) &&
                    error.GetString()?.Contains(expected, StringComparison.Ordinal) == true;

                async Task<(HttpStatusCode Status, string Body)> Find(Guid id, string path, CancellationToken requestToken)
                {
                    using var response = await http.GetAsync(Api(id) + "merge-requests?" + DirectoryQuery(path), requestToken);
                    return (response.StatusCode, await response.Content.ReadAsStringAsync(requestToken));
                }
            }
            var stale = await ReadIdle();
            for (var i = 0; i < staleAddresses.Length; i++)
            {
                var (path, branch) = staleAddresses[i];
                var row = Row(stale, path, branch);
                Check(Attempt(row) == staleAttempts[i] && Text(row, "state") == "Error" &&
                    Text(row, "error")?.Contains("ветка больше недоступны", StringComparison.Ordinal) == true, row.GetRawText());
                if (i < 2) CheckRetained(row, Row(passive, path, branch));
            }
            Check(Row(stale, neighbor, NeighborBranch).GetRawText() == neighborBefore &&
                Row(stale, repository, SelectedBranch).GetRawText() == Row(passive, repository, SelectedBranch).GetRawText() &&
                stale.GetProperty("snapshot").GetProperty("rows").GetArrayLength() == 6 &&
                gitlab.Requests.Count == 0 && calls.IsEmpty && await File.ReadAllTextAsync(file, token) == legacy,
                "Stale validation touched GitLab, another row, or the snapshot, or the quota rejection added a row");

            var attempt = Attempt(await Refresh());
            var done = await ReadIdle();
            var refreshed = Row(done, repository, SelectedBranch);
            Check(Text(refreshed, "state") == "Ready" && refreshed.GetProperty("attemptId").GetGuid() == attempt && Iid(refreshed) == 7 &&
                refreshed.GetProperty("observedAt").GetDateTimeOffset() > DateTimeOffset.Parse(OldTime), refreshed.GetRawText());
            Check(Row(done, neighbor, NeighborBranch).GetRawText() == neighborBefore, "Neighbor snapshot changed");

            var saved = await File.ReadAllTextAsync(file, token);
            gitlab.SearchMode = "Malformed"; // A valid addressed attempt reaches GitLab but its response cannot be used.
            var failedAttempt = (await Refresh()).GetProperty("attemptId").GetGuid();
            var failed = await ReadIdle();
            var errorRow = Row(failed, repository, SelectedBranch);
            Check(failedAttempt != Guid.Empty && failedAttempt != attempt && errorRow.GetProperty("attemptId").GetGuid() == failedAttempt &&
                Text(errorRow, "state") == "Error" && !string.IsNullOrWhiteSpace(Text(errorRow, "error")), errorRow.GetRawText());
            Check(errorRow.GetProperty("items").GetRawText() == refreshed.GetProperty("items").GetRawText() &&
                Text(errorRow, "observedAt") == Text(refreshed, "observedAt") && await File.ReadAllTextAsync(file, token) == saved,
                "Failed refresh replaced prior items, time, or persisted snapshot");
            Check(failed.GetProperty("snapshot").GetProperty("rows").GetArrayLength() == done.GetProperty("snapshot").GetProperty("rows").GetArrayLength() &&
                Row(failed, neighbor, NeighborBranch).GetRawText() == neighborBefore, "Failed refresh changed its neighbor or added a job row");

            gitlab.SearchMode = "Normal";
            await WorktreeFixture.Git(repository, token, "remote", "remove", "origin");
            var noRemoteAttempt = (await Refresh()).GetProperty("attemptId").GetGuid();
            var noRemote = await ReadIdle();
            var noRemoteRow = Row(noRemote, repository, SelectedBranch);
            Check(noRemoteAttempt != failedAttempt && noRemoteRow.GetProperty("attemptId").GetGuid() == noRemoteAttempt &&
                Text(noRemoteRow, "state") == "Error" && Text(noRemoteRow, "error")?.Contains("Нет подходящего remote", StringComparison.Ordinal) == true &&
                noRemoteRow.GetProperty("items").GetRawText() == refreshed.GetProperty("items").GetRawText() &&
                Text(noRemoteRow, "observedAt") == Text(refreshed, "observedAt") && Row(noRemote, neighbor, NeighborBranch).GetRawText() == neighborBefore &&
                await File.ReadAllTextAsync(file, token) == saved, "No compatible remote must preserve the previous tag and leave the neighbor untouched");
            Check(calls.SequenceEqual(new[] { SelectedBranch, SelectedBranch }) && gitlab.Requests.All(r => r.Method == "GET" && r.Authenticated),
                "Only the two selected attempts with a compatible remote may look up GitLab branches");
            Console.WriteLine("PASS addressed MR tags: passive GET, malformed 400, metadata deadline 409, stale 202 then Error without GitLab or data loss, shared cap in both directions, quota and coalescing. " + file);

            async Task<JsonElement> ReadIdle()
            {
                while (true)
                {
                    var view = await Read();
                    if (!view.GetProperty("updating").GetBoolean()) return view;
                    await Task.Delay(50, token);
                }
            }

            static void CheckRetained(JsonElement row, JsonElement before) =>
                Check(row.GetProperty("items").GetRawText() == before.GetProperty("items").GetRawText() && Text(row, "observedAt") == Text(before, "observedAt"),
                    "Stale validation replaced previously observed items or timestamp: " + row.GetRawText());
        }
        finally
        {
            context.Worker.Release.TrySetResult();
            context.Interactive.Release.TrySetResult();
            context.SecondInteractive.Release.TrySetResult();
            gitlab.BeforeBranchSearch = null;
            gitlab.SearchMode = "Normal";
        }
    }

    private sealed class AddressedProjectContext(Projects projects, ProjectSettings settings, Guid project, string repository, IHttpContextAccessor http)
        : IPluginProjectContext, IPluginProjectSettings
    {
        internal const string StopFind = "Fixture stopped interactive find before Git";
        public IHttpContextAccessor Http => http;
        public Gate Worker { get; } = new();
        public Gate Interactive { get; } = new();
        public Gate SecondInteractive { get; } = new();
        public Gate Metadata { get; } = new();
        public TaskCompletionSource MetadataCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object metadataKey = new();

        public async Task<string> RepositoryAsync(Guid id, CancellationToken token)
        {
            // The tag worker demands the project repository before its exact Git validation; HTTP admission must not wait on it.
            if (id == project && http.HttpContext is null) await Worker.HoldAsync(token);
            if (http.HttpContext?.Request is { } request && request.Path.Value?.EndsWith("/merge-requests", StringComparison.Ordinal) == true)
            {
                if (id == project) await Interactive.HoldAsync(token);
                else if (request.Query["directory"].ToString() != repository) await SecondInteractive.HoldAsync(token);
                throw new InvalidOperationException(StopFind);
            }
            return await projects.RepositoryAsync(id, token);
        }

        public Task DemandIdleAsync(Guid id, string path, CancellationToken token) => projects.DemandIdleAsync(id, path, token);

        public async Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token)
        {
            if (http.HttpContext is { } request && HttpMethods.IsPost(request.Request.Method) &&
                request.Request.Path.Value?.EndsWith("/tags/refresh", StringComparison.Ordinal) == true &&
                request.Request.Query["branch"].ToString() == MetadataBranch)
            {
                // Allow the host route guard; stall the endpoint's separate availability check under its server deadline.
                if (!request.Items.TryAdd(metadataKey, true))
                {
                    try { await Metadata.HoldAsync(token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested && !request.RequestAborted.IsCancellationRequested)
                    {
                        MetadataCanceled.TrySetResult();
                        throw;
                    }
                }
            }
            return await settings.DisabledAsync(id, token);
        }

        public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => settings.SetEnabledAsync(id, pluginId, enabled, token);

        public sealed class Gate
        {
            public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public async Task HoldAsync(CancellationToken token)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(token);
            }
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
