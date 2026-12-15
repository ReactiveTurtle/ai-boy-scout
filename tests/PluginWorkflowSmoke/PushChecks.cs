using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal static class PushChecks
{
    internal static async Task RunAsync(string output, string root, string worktree, Guid projectId, HttpClient http, bool browser, CancellationToken token)
    {
        var endpoint = $"/api/plugins/git-commit/projects/{projectId}";
        var query = "?directory=" + Uri.EscapeDataString(worktree);
        var options = await Get("push-options" + query);
        Check(options.GetProperty("remotes").GetArrayLength() == 0 && options.GetProperty("unavailable").GetString() is not null, "No remote is not a confirmed empty push");
        var counts = await Get("push-counts" + query);
        Check(counts.GetProperty("parentRef").GetString() == "refs/heads/main" && counts.GetProperty("parentCommits").GetInt64() == 0 && counts.GetProperty("branchCommits").GetInt64() == 0, "Parent counters start at verified zero, without upstream");
        var outgoing = await LocalCounts();
        Check(outgoing.GetProperty("commits").ValueKind == JsonValueKind.Null && outgoing.GetProperty("unavailable").GetString() is not null, "Missing remote is unknown, not zero outgoing commits");
        // A realistic inherited history must not consume the new-publication limit.
        var oldBaseline = await Git(root, "rev-parse", "main");
        var tree = await Git(root, "rev-parse", "HEAD^{tree}"); var inherited = oldBaseline;
        for (var i = 0; i < 205; i++) inherited = await Git(root, "commit-tree", tree, "-p", inherited, "-m", "Published ancestor " + i);
        await Git(root, "update-ref", "refs/heads/main", inherited);
        await Git(root, "update-ref", "refs/heads/feature/fixture", inherited);
        var remote = Path.Combine(output, "remote fixture.git"); await Git(root, "clone", "--bare", root, remote);
        await Git(root, "remote", "add", "fixture", remote);
        await Git(remote, "update-ref", "-d", "refs/heads/feature/fixture");
        Check((await LocalCounts()).GetProperty("commits").ValueKind == JsonValueKind.Null, "Missing tracking refs must not count the entire inherited history");
        await Git(root, "fetch", "--no-tags", "fixture"); // Explicit fixture setup, never a counter side effect.
        Check((await LocalCounts()).GetProperty("commits").GetInt64() == 0, "New branch excludes history published through another remote branch");
        var emptyBranch = await Preview();
        Check(emptyBranch.GetProperty("remoteHead").ValueKind == JsonValueKind.Null && emptyBranch.GetProperty("commits").GetArrayLength() == 0, "Creating a branch excludes 206 already-published ancestors");
        Check((await Post(Request(emptyBranch))).GetProperty("state").GetString() == "Completed" && await Git(remote, "rev-parse", "refs/heads/feature/fixture") == inherited, "New ref can be created with no new commits");
        // Host must not inherit these broad publishing defaults.
        await Git(root, "config", "push.followTags", "true"); await Git(root, "config", "push.autoSetupRemote", "true");
        await Git(root, "config", "remote.fixture.mirror", "true");
        await File.WriteAllTextAsync(Path.Combine(worktree, "push.txt"), "first\n", token); await Git(worktree, "add", "."); await Git(worktree, "commit", "-m", "Push only this approved commit");
        await Git(worktree, "tag", "-a", "never-publish-this-tag", "-m", "Local only");
        await File.WriteAllTextAsync(Path.Combine(worktree, "uncommitted.txt"), "keep local\n", token);
        var configBefore = await Git(root, "config", "--list"); var indexBefore = await Git(worktree, "write-tree");
        var preview = await Preview(); Check(preview.GetProperty("commits").GetArrayLength() == 1, "Exact ahead commit list");
        Check((await LocalCounts()).GetProperty("commits").GetInt64() == 1, "Local push estimate excludes 206 published ancestors");
        using (var disable = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-commit/enabled", new { enabled = false }, token)) Check(disable.IsSuccessStatusCode, "Fixture plugin disable");
        using (var disabledGet = await http.GetAsync(endpoint + "/push-options" + query, token)) Check(disabledGet.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin blocks push read");
        using (var disabledCounts = await http.GetAsync(endpoint + "/push-counts" + query, token)) Check(disabledCounts.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin blocks counts read");
        using (var disabledLocal = await http.GetAsync(endpoint + "/push-local-counts" + query, token)) Check(disabledLocal.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin blocks outgoing count read");
        using (var disabledPush = await http.PostAsJsonAsync(endpoint + "/push", Request(preview), token)) Check(disabledPush.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin blocks push mutation");
        using (var enable = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/git-commit/enabled", new { enabled = true }, token)) Check(enable.IsSuccessStatusCode, "Fixture plugin re-enable");
        var denied = Request(preview, confirmed: false);
        using (var response = await http.PostAsJsonAsync(endpoint + "/push", denied, token)) Check(response.StatusCode == HttpStatusCode.BadRequest, "No publication without confirmation");
        await File.AppendAllTextAsync(Path.Combine(worktree, "push.txt"), "second\n", token); await Git(worktree, "add", "push.txt"); await Git(worktree, "commit", "-m", "Changed after confirmation");
        using (var stale = await http.PostAsJsonAsync(endpoint + "/push", Request(preview), token)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale HEAD refused before native push");
        preview = await Preview(); var request = Request(preview);
        using (var foreign = new HttpRequestMessage(HttpMethod.Post, endpoint + "/push") { Content = JsonContent.Create(request) })
        { foreign.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin push refused"); }
        indexBefore = await Git(worktree, "write-tree");
        var pushed = await Post(request); Check(pushed.GetProperty("state").GetString() == "Completed" && pushed.GetProperty("result").GetProperty("count").GetInt32() == 2, "Confirmed push completed");
        var head = await Git(worktree, "rev-parse", "HEAD");
        Check(await Git(remote, "rev-parse", "refs/heads/feature/fixture") == head, "One exact remote ref updated");
        Check(await Git(remote, "tag", "--list") == "", "Tags not pushed despite followTags default");
        Check(await Git(remote, "rev-parse", "refs/heads/main") == await Git(root, "rev-parse", "main") && await Git(remote, "for-each-ref", "--format=%(refname)", "refs/heads") == "refs/heads/feature/existing-free\nrefs/heads/feature/fixture\nrefs/heads/main", "Mirror/default refspec did not publish or delete unrelated branches");
        Check(await Git(worktree, "for-each-ref", "--format=%(upstream)", "refs/heads/feature/fixture") == "", "No upstream created despite autoSetupRemote");
        Check(await Git(root, "config", "--list") == configBefore && await Git(worktree, "write-tree") == indexBefore && await File.ReadAllTextAsync(Path.Combine(worktree, "uncommitted.txt"), token) == "keep local\n", "Config/index/working files untouched");
        Check((await Post(request)).GetRawText() == pushed.GetRawText(), "Replay uses durable receipt");
        using (var changed = await http.PostAsJsonAsync(endpoint + "/push", request with { Confirmed = false }, token)) Check(changed.StatusCode == HttpStatusCode.Conflict, "Request ID cannot change arguments");
        Check((await Preview()).GetProperty("commits").GetArrayLength() == 0, "Up-to-date state is explicit");
        Check((await LocalCounts()).GetProperty("commits").GetInt64() == 0, "Already-pushed branch commits do not remain in outgoing counter");
        await Git(root, "config", "--add", "remote.fixture.pushurl", remote); await Git(root, "config", "--add", "remote.fixture.pushurl", remote);
        using (var many = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token)) Check(many.StatusCode == HttpStatusCode.Conflict, "Multiple push URLs refused");
        await Git(root, "config", "--unset-all", "remote.fixture.pushurl");
        // Rewrites must not make the displayed URL differ from the contacted URL.
        await Git(root, "config", "remote.fixture.pushurl", "tg-push-test:repo");
        await Git(root, "config", "url.tg-push-middle:.insteadOf", "tg-push-test:");
        await Git(root, "config", "url.tg-push-final:.insteadOf", "tg-push-middle:");
        using (var rewrite = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token)) Check(rewrite.StatusCode == HttpStatusCode.Conflict, "Chained URL rewrites refused before contacting an ambiguous destination");
        await Git(root, "config", "--remove-section", "url.tg-push-middle:"); await Git(root, "config", "--remove-section", "url.tg-push-final:");
        await Git(root, "config", "--unset-all", "remote.fixture.pushurl");
        await Git(root, "config", "remote.fixture.pushurl", "https://user:secret@example.invalid/repo.git");
        using (var credentials = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token))
        { var text = await credentials.Content.ReadAsStringAsync(token); Check(credentials.StatusCode == HttpStatusCode.Conflict && !text.Contains("secret"), "Credential URL is not returned or contacted"); }
        await Git(root, "config", "--unset-all", "remote.fixture.pushurl");
        // A pre-push hook failure is uncertain; exact replay must never rerun it.
        await File.AppendAllTextAsync(Path.Combine(worktree, "push.txt"), "third\n", token); await Git(worktree, "add", "push.txt"); await Git(worktree, "commit", "-m", "Hook rejected push");
        preview = await Preview(); var unknownRequest = Request(preview);
        var baseline = await Git(root, "rev-parse", "main");
        await Git(remote, "update-ref", "refs/heads/feature/fixture", baseline);
        using (var changedRemote = await http.PostAsJsonAsync(endpoint + "/push", Request(preview), token)) Check(changedRemote.StatusCode == HttpStatusCode.Conflict, "Changed remote HEAD invalidates confirmation");
        await Git(remote, "update-ref", "refs/heads/feature/fixture", head);
        var divergent = await Git(remote, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit-tree", await Git(remote, "rev-parse", head + "^{tree}"), "-p", head, "-m", "Remote-only history");
        await Git(remote, "update-ref", "refs/heads/feature/fixture", divergent);
        using (var diverged = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token)) Check(diverged.StatusCode == HttpStatusCode.Conflict, "Non-fast-forward or unknown remote history is not forced");
        await Git(remote, "update-ref", "refs/heads/feature/fixture", head);
        var hook = Path.Combine(root, ".git", "hooks", "pre-push"); var marker = Path.Combine(root, ".git", "push-hook-called");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\necho called >> '" + marker.Replace('\\', '/') + "'\nexit 1\n", token);
        for (var i = 0; i < 2; i++)
        { using var response = await http.PostAsJsonAsync(endpoint + "/push", unknownRequest, token); var receipt = await response.Content.ReadFromJsonAsync<JsonElement>(token); Check(response.StatusCode == HttpStatusCode.Conflict && receipt.GetProperty("state").GetString() == "Unknown", "Unknown outcome not retried"); }
        Check((await File.ReadAllLinesAsync(marker, token)).Length == 1 && await Git(remote, "rev-parse", "refs/heads/feature/fixture") == head, "Native hook retained; replay did not run push");
        File.Delete(hook);
        await Git(worktree, "checkout", "--detach");
        Check((await Get("push-options" + query)).GetProperty("unavailable").GetString() is not null, "Detached HEAD unavailable");
        Check((await LocalCounts()).GetProperty("commits").ValueKind == JsonValueKind.Null, "Detached HEAD is not a verified zero outgoing commits");
        counts = await Get("push-counts" + query); Check(counts.GetProperty("unavailable").GetString() is not null && counts.GetProperty("parentCommits").ValueKind == JsonValueKind.Null && counts.GetProperty("branchCommits").ValueKind == JsonValueKind.Null, "Unknown parent is not rendered as zero");
        await Git(worktree, "checkout", "feature/fixture");
        // Only unpublished history belongs to a new-branch preview, not its 206 ancestors.
        await Git(remote, "update-ref", "-d", "refs/heads/feature/fixture");
        var remoteOnly = await Git(remote, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit-tree", tree, "-p", inherited, "-m", "Unknown remote tip");
        await Git(remote, "update-ref", "refs/heads/unknown-locally", remoteOnly);
        preview = await Preview(); Check(preview.GetProperty("remoteHead").ValueKind == JsonValueKind.Null && preview.GetProperty("commits").GetArrayLength() == 3, "New remote branch excludes published ancestors and tolerates unknown tips");
        await Git(remote, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "tag", "-a", "published-baseline", inherited, "-m", "Published baseline");
        // The tag object is not initially local: fetch is explicit fixture setup,
        // not a plugin side effect. A known annotated tag must peel to its commit.
        await Git(root, "fetch", "--no-tags", remote, "refs/tags/published-baseline:refs/tags/published-baseline");
        await Git(remote, "update-ref", "-d", "refs/heads/main");
        Check((await Preview()).GetProperty("commits").GetArrayLength() == 3, "History reachable only through a known annotated tag is excluded");
        await Git(remote, "update-ref", "refs/heads/main", inherited);
        await Git(remote, "update-ref", "-d", "refs/tags/published-baseline");
        var emptyRemote = Path.Combine(output, "empty push destination.git"); await Git(root, "init", "--bare", emptyRemote);
        await Git(root, "update-ref", "refs/remotes/fixture/main", inherited);
        await Git(root, "config", "remote.fixture.pushurl", emptyRemote);
        Check((await LocalCounts()).GetProperty("commits").ValueKind == JsonValueKind.Null, "A different push destination cannot reuse fetch tracking refs");
        using (var emptyDestination = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token)) Check(emptyDestination.StatusCode == HttpStatusCode.Conflict && (await emptyDestination.Content.ReadAsStringAsync(token)).Contains("200"), "Stale tracking refs and another destination cannot hide unpublished history on an empty server");
        await Git(root, "config", "--unset-all", "remote.fixture.pushurl");
        preview = await Preview();
        await Git(remote, "update-ref", "refs/heads/added-after-preview", inherited);
        using (var staleBase = await http.PostAsJsonAsync(endpoint + "/push", Request(preview), token)) Check(staleBase.StatusCode == HttpStatusCode.Conflict && (await staleBase.Content.ReadAsStringAsync(token)).Contains("изменились"), "Changed advertised history invalidates a new-branch confirmation even with the same commit list");
        await Git(remote, "update-ref", "-d", "refs/heads/added-after-preview");
        var branchHead = await Git(worktree, "rev-parse", "HEAD"); var tooMany = branchHead;
        for (var i = 0; i < 201; i++) tooMany = await Git(root, "commit-tree", tree, "-p", tooMany, "-m", "Unpublished commit " + i);
        await Git(root, "update-ref", "refs/heads/feature/fixture", tooMany);
        using (var oversized = await http.GetAsync(endpoint + "/push-preview" + query + "&remote=fixture", token)) Check(oversized.StatusCode == HttpStatusCode.Conflict && (await oversized.Content.ReadAsStringAsync(token)).Contains("200"), "More than 200 actually unpublished commits are still refused");
        await Git(root, "update-ref", "refs/heads/feature/fixture", branchHead);
        preview = await Preview();
        Check((await Post(Request(preview))).GetProperty("state").GetString() == "Completed" && await Git(remote, "rev-parse", "refs/heads/feature/fixture") == await Git(worktree, "rev-parse", "HEAD"), "New remote branch created without tracking");
        await Git(remote, "update-ref", "refs/heads/feature/fixture", head);
        for (var i = 1; i <= 2; i++)
        { await File.WriteAllTextAsync(Path.Combine(root, "parent-only.txt"), $"Parent commit {i}\n", token); await Git(root, "add", "parent-only.txt"); await Git(root, "commit", "-m", "Parent advanced " + i); }
        counts = await Get("push-counts" + query);
        Check(counts.GetProperty("parentRef").GetString() == "refs/heads/main" && counts.GetProperty("parentCommits").GetInt64() == 2 && counts.GetProperty("branchCommits").GetInt64() == 3, "Counters show two new parent commits and three branch commits, independent of remote and uncommitted files");
        Check((await LocalCounts()).GetProperty("commits").GetInt64() == 0, "Counter stays a local estimate and does not silently contact/reset the server");
        await Git(root, "fetch", "--no-tags", "fixture");
        Check((await LocalCounts()).GetProperty("commits").GetInt64() == 1, "Three branch commits and one outgoing commit are distinct after explicit fetch");
        await Git(root, "remote", "add", "other", remote);
        Check((await LocalCounts()).GetProperty("commits").ValueKind == JsonValueKind.Null, "Several remotes without origin require an explicit choice");
        Check((await Get("push-local-counts" + query + "&remote=fixture")).GetProperty("commits").GetInt64() == 1, "Explicit remote resolves ambiguity without upstream");
        await Git(root, "remote", "rename", "fixture", "origin");
        Check((await LocalCounts()).GetProperty("remote").GetString() == "origin" && (await LocalCounts()).GetProperty("commits").GetInt64() == 1, "Origin is the default even with several remotes");
        await Git(root, "remote", "rename", "origin", "fixture"); await Git(root, "remote", "remove", "other");
        var shallowFile = Path.Combine(root, ".git", "shallow");
        await File.WriteAllTextAsync(shallowFile, branchHead + "\n", token);
        try { Check((await LocalCounts()).GetProperty("commits").ValueKind == JsonValueKind.Null, "Shallow history cannot confirm an outgoing estimate"); }
        finally { File.Delete(shallowFile); }
        if (browser)
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var arg in new[] { "tests/PluginWorkflowSmoke/push-browser.mjs", http.BaseAddress!.ToString(), projectId.ToString(), worktree, output, remote }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome push scenario");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "push-http-result.json"), JsonSerializer.Serialize(new { passed = true, remote, head, browser, configAndUpstreamPreserved = true, hooksAndUnknownReplay = true }), token);
        Console.WriteLine("PASS isolated native Git + HTTP push: " + output);

        async Task<JsonElement> Get(string path) { using var response = await http.GetAsync(endpoint + "/" + path, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonDocument.Parse(text).RootElement.Clone(); }
        Task<JsonElement> Preview() => Get("push-preview" + query + "&remote=fixture");
        Task<JsonElement> LocalCounts() => Get("push-local-counts" + query);
        PushRequest Request(JsonElement p, bool confirmed = true) => new(Guid.NewGuid(), worktree, "fixture", p.GetProperty("token").GetString()!, confirmed);
        async Task<JsonElement> Post(PushRequest body) { using var response = await http.PostAsJsonAsync(endpoint + "/push", body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, text); return JsonDocument.Parse(text).RootElement.Clone(); }
    }
    private sealed record PushRequest(Guid RequestId, string Directory, string Remote, string ExpectedToken, bool Confirmed);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); var text = await stdout; var error = await stderr; Check(process.ExitCode == 0, "Git fixture: " + error); return text.TrimEnd('\r', '\n');
    }
}
