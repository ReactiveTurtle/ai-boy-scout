using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;

internal static class RegistryChecks
{
    public static async Task RunAsync(HttpClient http, string path, IServiceProvider services, string output,
        string repository, string worktree, Guid projectId, Guid taskId, Func<string, string[], Task<string>> git, CancellationToken token)
    {
        Task<string> Git(string directory, params string[] arguments) => git(directory, arguments);
        var api = path + "/registry";
        async Task<T> Get<T>(string endpoint)
        {
            using var response = await http.GetAsync(endpoint, token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true,
                "Registry GET: " + response.StatusCode + " " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<T>(cancellationToken: token))!;
        }
        async Task<GitResourceConnection> Connect(ConnectGitResource request)
        {
            using var response = await http.PostAsJsonAsync(api + "/connect", request, token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true,
                "Registry connect: " + response.StatusCode + " " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<GitResourceConnection>(cancellationToken: token))!;
        }
        async Task Reject(ConnectGitResource request, HttpStatusCode expected)
        {
            using var response = await http.PostAsJsonAsync(api + "/connect", request, token);
            Check(response.StatusCode == expected, "Expected " + expected + ": " + await response.Content.ReadAsStringAsync(token));
        }
        async Task<object> Fingerprint()
        {
            var gitDir = await Git(worktree, "rev-parse", "--absolute-git-dir");
            return new { head = await Git(worktree, "rev-parse", "HEAD"), branch = await Git(worktree, "symbolic-ref", "HEAD"),
                refs = await Git(repository, "for-each-ref", "--format=%(refname) %(objectname)"),
                index = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(gitDir, "index"), token))),
                status = await Git(worktree, "--no-optional-locks", "status", "--porcelain=v1", "-z"),
                worktrees = await Git(repository, "worktree", "list", "--porcelain", "-z"),
                config = await Git(repository, "config", "--local", "--list", "--null") };
        }
        var before = await Fingerprint();
        var initial = await Get<GitRegistrySnapshot>(api);
        Check(initial.Resources.All(item => item.CreationOrigin == "Unknown" && item.Connection is null), "GET never invents creation or connections");
        Check(initial.Resources.Any(item => item.Kind == "Branch" && item.Name == "task/actual") &&
            initial.Resources.All(item => item.Kind != "Branch" || !item.Name.StartsWith("origin/")), "Only actual local branches, not remote-tracking labels");
        Check(initial.Resources.Single(item => item.Kind == "Worktree" && item.Name == worktree) is { Branch: "task/actual", Exists: true, IsMainWorktree: false }, "Actual linked worktree and branch");
        Check(initial.Resources.Single(item => item.Kind == "Worktree" && item.Name == repository).IsMainWorktree, "Primary worktree explicitly marked");

        var branchRequest = new ConnectGitResource(Guid.NewGuid(), "Branch", "task/actual");
        using var spoof = await http.PostAsJsonAsync(api + "/connect", new { branchRequest.RequestId, branchRequest.Kind, branchRequest.Name,
            consumerReference = "forged:other-task", creationOrigin = "CreatedByTodoGraph", repositoryPath = Path.Combine(output, "wrong") }, token);
        Check(spoof.IsSuccessStatusCode, "Connect accepts only its declared data; body cannot select repository/consumer/provenance");
        var branch = (await spoof.Content.ReadFromJsonAsync<GitResourceConnection>(cancellationToken: token))!;
        Check(branch is { CreationOrigin: "Unknown", Relationship: "Connected" }, "Connection is not proof of creation");
        Check(await Connect(branchRequest) == branch, "Same RequestId is an exact receipt replay");
        await Reject(branchRequest with { Name = "main" }, HttpStatusCode.Conflict);
        Check(await Connect(branchRequest with { RequestId = Guid.NewGuid() }) == branch, "New request to same object preserves first connection/time");
        var worktreeRequest = new ConnectGitResource(Guid.NewGuid(), "Worktree", worktree);
        var connectedWorktree = await Connect(worktreeRequest);
        Check(await Connect(worktreeRequest with { Name = worktree + Path.DirectorySeparatorChar }) == connectedWorktree, "Equivalent absolute worktree paths are idempotent");
        await Reject(new(Guid.Empty, "Branch", "main"), HttpStatusCode.BadRequest);
        await Reject(new(Guid.NewGuid(), "Created", "main"), HttpStatusCode.BadRequest);
        await Reject(new(Guid.NewGuid(), "Worktree", "relative/path"), HttpStatusCode.BadRequest);
        await Reject(new(Guid.NewGuid(), "Branch", "feature/not-present"), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "Branch", "TASK/ACTUAL"), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "Worktree", repository), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "Worktree", Path.Combine(output, "seed")), HttpStatusCode.Conflict);
        var connected = await Get<GitRegistrySnapshot>(api);
        Check(connected.Resources.Count(item => item.Connection is not null) == 2 && connected.Resources.All(item => item.CreationOrigin == "Unknown"), "Only the two explicit associations are saved");
        Check((await Get<GitConnectionHistory>(api + "/history")).Events.Count == 3, "Replay/conflicts/rejections do not append duplicate history");

        Guid otherTaskId;
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            otherTaskId = project.CreateTask("Другая задача для проверки границ Git-реестра", []).Id;
            await projects.SaveChangesAsync(token);
        }
        var otherApi = $"/api/projects/{projectId}/tasks/{otherTaskId}/git/registry";
        Check((await Get<GitRegistrySnapshot>(otherApi)).Resources.All(item => item.Connection is null), "Connections are not inherited by another task in the same repository");
        Check((await Get<GitConnectionHistory>(otherApi + "/history")).Events.Count == 0, "Other task history is empty");
        foreach (var suffix in new[] { "", "/history" })
        {
            using var foreign = await http.GetAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git/registry" + suffix, token);
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Foreign project/task cannot read registry/history");
        }
        using (var foreign = await http.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git/registry/connect", branchRequest, token))
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Foreign task cannot connect resources");
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, api + "/connect") { Content = JsonContent.Create(branchRequest) })
        {
            crossOrigin.Headers.Add("Origin", "https://malicious.example");
            using var response = await http.SendAsync(crossOrigin, token);
            Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin connect denied");
        }

        var concurrentRequest = new ConnectGitResource(Guid.NewGuid(), "Branch", "main");
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Connect(concurrentRequest)));
        Check(concurrent.All(item => item == concurrent[0]), "Concurrent retry creates one connection and one event");
        Check((await Get<GitConnectionHistory>(api + "/history")).Events.Count == 4, "Concurrent RequestId has exactly one history event");

        // All Git changes below belong ONLY to this disposable fixture, never to user projects.
        var temporaryBranch = "registry/временная-ветка";
        var temporaryWorktree = Path.Combine(output, "временный worktree реестра");
        await Git(repository, "branch", "--no-track", temporaryBranch, "HEAD");
        await Git(repository, "worktree", "add", "--", temporaryWorktree, temporaryBranch);
        var removedBranchRequest = new ConnectGitResource(Guid.NewGuid(), "Branch", temporaryBranch);
        var removedWorktreeRequest = new ConnectGitResource(Guid.NewGuid(), "Worktree", temporaryWorktree);
        var removedBranch = await Connect(removedBranchRequest);
        var removedWorktree = await Connect(removedWorktreeRequest);
        await Git(repository, "worktree", "remove", "--", temporaryWorktree);
        await Git(repository, "branch", "-d", "--", temporaryBranch);
        var missing = await Get<GitRegistrySnapshot>(api);
        Check(missing.Resources.Single(item => item.Connection?.Id == removedBranch.Id).Exists == false &&
            missing.Resources.Single(item => item.Connection?.Id == removedWorktree.Id).Exists == false, "Missing resources retain their historical connection, never appear current");
        Check(await Connect(removedBranchRequest) == removedBranch && await Connect(removedWorktreeRequest) == removedWorktree,
            "Retry returns the original receipt after removal, without recreating objects");
        await Reject(removedBranchRequest with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Git(repository, "branch", "--no-track", temporaryBranch, "task/actual");
        Check((await Get<GitRegistrySnapshot>(api)).Resources.Single(item => item.Kind == "Branch" && item.Name == temporaryBranch) is
            { Exists: true, CreationOrigin: "Unknown" }, "Recreated name is NOT proof of module creation or ownership");
        await Git(repository, "branch", "-D", "--", temporaryBranch); // Only the exact disposable fixture branch above.

        var detachedPath = Path.Combine(output, "detached worktree");
        await Git(repository, "worktree", "add", "--detach", "--", detachedPath, "HEAD");
        Check((await Get<GitRegistrySnapshot>(api)).Resources.Single(item => item.Kind == "Worktree" && item.Name == detachedPath).Branch is null, "Detached worktree is not assigned a guessed branch");
        await Git(repository, "worktree", "lock", "--reason", "registry fixture", "--", detachedPath);
        Check((await Get<GitRegistrySnapshot>(api)).Resources.Single(item => item.Kind == "Worktree" && item.Name == detachedPath).Locked, "Locked status remains explicit; connection grants no mutation rights");
        var detached = await Connect(new(Guid.NewGuid(), "Worktree", detachedPath));
        await Git(repository, "worktree", "unlock", "--", detachedPath);
        var movedPath = Path.Combine(output, "moved-detached-worktree");
        Directory.Move(detachedPath, movedPath);
        Check((await Get<GitRegistrySnapshot>(api)).Resources.Single(item => item.Kind == "Worktree" && item.Name == detachedPath) is
            { Exists: false, Prunable: true }, "Registered missing directory is explicitly prunable");
        await Reject(new(Guid.NewGuid(), "Worktree", detachedPath), HttpStatusCode.Conflict);
        Directory.CreateDirectory(detachedPath);
        await Git(detachedPath, "init", "--initial-branch=foreign");
        await Reject(new(Guid.NewGuid(), "Worktree", detachedPath), HttpStatusCode.Conflict);
        Directory.Move(detachedPath, Path.Combine(output, "foreign-replacement-evidence"));
        Directory.Move(movedPath, detachedPath);
        await Git(repository, "worktree", "remove", "--", detachedPath);

        for (var i = 0; i < 51; i++) await Connect(branchRequest with { RequestId = Guid.NewGuid() });
        var history = await Get<GitConnectionHistory>(api + "/history");
        Check(history.Events.Count == 50 && history.NextAfter == history.Events[^1].Sequence, "History is explicitly paged");
        var rest = await Get<GitConnectionHistory>(api + "/history?after=" + history.NextAfter);
        Check(rest.Events.Count == 8 && rest.NextAfter is null && history.Events.Concat(rest.Events).Select(item => item.Sequence).Distinct().Count() == 58,
            "History cursor has no duplicates or missing connection events");
        using (var invalidCursor = await http.GetAsync(api + "/history?after=-1", token))
            Check(invalidCursor.StatusCode == HttpStatusCode.BadRequest, "Invalid history cursor rejected");

        // Explicit oversized inventory, but historical receipts must remain readable/replayable.
        var head = await Git(repository, "rev-parse", "HEAD");
        await UpdateRefs(repository, string.Concat(Enumerable.Range(0, 2001).Select(i => $"create refs/heads/registry-limit/{i} {head}\n")), token);
        using (var tooMany = await http.GetAsync(api, token)) Check(tooMany.StatusCode == HttpStatusCode.Conflict, "Oversized inventory is explicit, never silently truncated");
        Check(await Connect(branchRequest) == branch && (await Get<GitConnectionHistory>(api + "/history")).Events.Count == 50,
            "Historical receipts do not require a successful current full inventory");
        await UpdateRefs(repository, string.Concat(Enumerable.Range(0, 2001).Select(i => $"delete refs/heads/registry-limit/{i}\n")), token);

        await using (var restarted = new ServiceCollection().AddLogging().AddGitWorkspaceRegistry(Path.Combine(output, "test.db")).BuildServiceProvider())
        {
            await restarted.InitializeGitWorkspaceRegistryAsync(token);
            await using var scope = restarted.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IGitWorkspaceRegistry>();
            Check(await registry.ConnectAsync(repository, "todograph:task:" + taskId.ToString("N"), branchRequest, token) == branch,
                "Independent registry after restart replays the exact persisted receipt without TodoGraph services");
        }
        var standaloneDb = Path.Combine(output, "standalone-git-registry.db");
        await using (var standalone = new ServiceCollection().AddLogging().AddGitWorkspaceRegistry(standaloneDb).BuildServiceProvider())
        {
            await standalone.InitializeGitWorkspaceRegistryAsync(token);
            await using var scope = standalone.CreateAsyncScope();
            var registry = scope.ServiceProvider.GetRequiredService<IGitWorkspaceRegistry>();
            Check((await registry.ReadAsync(repository, "independent-consumer", token)).Resources.All(item => item.Connection is null), "Standalone module requires no TodoGraph model or task table");
            await registry.ConnectAsync(repository, "independent-consumer", branchRequest, token);
        }
        await using (var sqlite = new SqliteConnection("Data Source=" + standaloneDb))
        {
            await sqlite.OpenAsync(token);
            using var command = sqlite.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('projects','project_tasks','process_runs')";
            Check(Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 0, "Module persistence does not create TodoGraph tables");
            command.CommandText = "SELECT COUNT(*) FROM git_workspace_module_migrations";
            Check(Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 2, "Own migration history applied exactly once");
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var task = (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == taskId);
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token);
            Check(task.WorktreePath is null && task.WorktreeBranch is null && run!.WorkingDirectory == worktree,
                "Registry connection does not silently change task/workflow working directory");
        }
        var after = await Fingerprint();
        Check(JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after), "Registry leaves HEAD, branch, refs, index, files, config and worktree registrations unchanged");
        await File.WriteAllTextAsync(Path.Combine(output, "registry-result.json"), JsonSerializer.Serialize(new { initial, connected, branch, connectedWorktree,
            missing, detached, history, rest, before, after }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS Git registry: actual branches/worktrees; Unknown != Connected; explicit task connections; ownership/CSRF; SQLite/restart/concurrency/idempotent history; removed/recreated/detached/limits; Git and workflow unchanged. Evidence " + output);
    }

    private static async Task UpdateRefs(string repository, string input, CancellationToken token)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git")
        { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add("update-ref"); start.ArgumentList.Add("--stdin");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
        await process.StandardInput.WriteAsync(input.AsMemory(), token); process.StandardInput.Close();
        await process.WaitForExitAsync(token);
        Check(process.ExitCode == 0, "Fixture batch refs failed: " + await stdout + await stderr);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
