using System.Net;
using System.Text.Json;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

internal static class IdentitySearchChecks
{
    internal sealed class ForbiddenSummary : IGitWorktreeSummaryReader
    {
        internal int Calls;
        public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token)
        { Interlocked.Increment(ref Calls); throw new InvalidOperationException("Full Git summary must not be used by find."); }
        public Task<GitWorktreeListEntry> ReadWorktreeAsync(string repository, string directory, CancellationToken token)
        { Interlocked.Increment(ref Calls); throw new InvalidOperationException("Full Git summary must not be used by find."); }
    }

    private sealed class ReadyIdentity(string directory, string head) : IGitWorktreeSummaryReader
    {
        public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token) => throw new Exception("Unexpected inventory read");
        public Task<GitWorktreeListEntry> ReadWorktreeAsync(string repository, string path, CancellationToken token) =>
            path == directory ? Task.FromResult(new GitWorktreeListEntry(directory, true, head, "feature/review", true, false, false,
                new("Ready", null, true, false, 0, false, null, "None", null, null, null, DateTimeOffset.UtcNow))) : throw new Exception("Wrong path");
    }

    internal static async Task Run(HttpClient http, string directory, Guid project, string server, GitLabFixture gitlab,
        ProjectSettings settings, IPluginProjectContext projects, ForbiddenSummary summary, CancellationToken token, bool probe = false)
    {
        string Route(string path) => $"/api/plugins/gitlab-mr-search/projects/{project}/merge-requests?directory=" + Uri.EscapeDataString(path);
        async Task<JsonElement> Find(string? path = null)
        {
            using var response = await http.GetAsync(Route(path ?? directory), token);
            var body = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, body + $"; summaryCalls={summary.Calls}; GitLabRequests={gitlab.Requests.Count}");
            return JsonSerializer.Deserialize<JsonElement>(body);
        }
        async Task Reject(string path, HttpStatusCode expected = HttpStatusCode.Conflict)
        {
            using var response = await http.GetAsync(Route(path), token);
            Check(response.StatusCode == expected, await response.Content.ReadAsStringAsync(token));
        }

        await WorktreeFixture.Git(directory, token, "remote", "add", "origin", server + "/group/subgroup/project.git");
        var found = await Find();
        Check(found.GetProperty("candidates").GetArrayLength() == 1, "Search unavailable without full summary");
        Check(summary.Calls == 0, "Search called the full summary reader");
        if (probe) { Console.WriteLine("PASS first identity-only find; summaryCalls=0"); return; }
        // The existing consumer compares the token with its own PluginGit.Observe result.
        var head = await WorktreeFixture.Git(directory, token, "rev-parse", "HEAD");
        var observed = await PluginGit.Observe(projects, new ReadyIdentity(directory, head.Trim()), project, directory, token);
        Check(found.GetProperty("token").GetString() == observed.Token, "Existing consumer token contract changed");
        await File.WriteAllTextAsync(Path.Combine(directory, "untracked-search.txt"), "not an MR identity", token);
        Check((await Find()).GetProperty("candidates").GetArrayLength() == 1, "Dirty/untracked worktree blocked search");
        gitlab.BeforeSearch = async () =>
        {
            gitlab.BeforeSearch = null;
            await WorktreeFixture.Git(directory, token, "add", "untracked-search.txt");
        };
        await Reject(directory); // Same HEAD/branch, changed index must still invalidate the token.
        Check((await Find()).GetProperty("candidates").GetArrayLength() == 1, "New index state not readable");
        gitlab.BeforeSearch = async () =>
        {
            gitlab.BeforeSearch = null;
            await WorktreeFixture.Git(directory, token, "commit", "-m", "change identity during search");
        };
        await Reject(directory);
        gitlab.BeforeSearch = async () =>
        {
            gitlab.BeforeSearch = null;
            await WorktreeFixture.Git(directory, token, "remote", "remove", "origin");
        };
        await Reject(directory);
        await WorktreeFixture.Git(directory, token, "remote", "add", "origin", server + "/group/subgroup/project.git");

        var before = gitlab.Requests.Count;
        await Reject(Path.Combine(directory, ".git"));
        var foreign = Path.Combine(Path.GetDirectoryName(directory)!, "foreign-search"); Directory.CreateDirectory(foreign);
        await WorktreeFixture.PrepareAsync(foreign, token);
        await Reject(foreign);
        await WorktreeFixture.Git(directory, token, "switch", "--detach");
        await Reject(directory);
        Check(gitlab.Requests.Count == before, "Invalid identity caused outbound GitLab reads");
        await WorktreeFixture.Git(directory, token, "switch", "feature/review");
        settings.DisabledPlugin = "gitlab-mr-search"; settings.Disabled = true;
        await Reject(directory, HttpStatusCode.Forbidden);
        settings.Disabled = false;
        Check(gitlab.Requests.Count == before, "Disabled search caused outbound reads");
        Check(summary.Calls == 0, "A rejection path used full status");
        Check(gitlab.Requests.All(request => request.Method == "GET" && request.Authenticated), "Search wrote GitLab or lost authentication");
        Console.WriteLine("PASS identity-only find: full-summary trap never called; consumer token compatible; index/HEAD/remotes/foreign/detached/disabled guards retained.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
