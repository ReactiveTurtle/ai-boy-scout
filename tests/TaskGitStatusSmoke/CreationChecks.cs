using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;

internal static class CreationChecks
{
    public static async Task RunAsync(HttpClient http, string path, IServiceProvider services, string output,
        string repository, string originalWorktree, Guid projectId, Guid taskId, Func<string, string[], Task<string>> git, CancellationToken token)
    {
        Task<string> Git(string directory, params string[] args) => git(directory, args);
        var api = path + "/creations";
        var database = Path.Combine(output, "test.db");
        var container = repository + "-worktrees";
        var startCommit = await Git(originalWorktree, "rev-parse", "HEAD~2");
        var latestBase = await Git(repository, "rev-parse", "origin/feature/base");
        Check(startCommit != latestBase && startCommit != await Git(originalWorktree, "rev-parse", "HEAD") &&
            startCommit != await Git(repository, "rev-parse", "HEAD"), "Fixture distinguishes explicit SHA from current HEAD/remote tip");

        async Task<HttpResponseMessage> Post(CreateGitWorkspace request, string? endpoint = null) =>
            await http.PostAsJsonAsync(endpoint ?? api, request, token);
        async Task<T> Get<T>(string endpoint)
        {
            using var response = await http.GetAsync(endpoint, token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true,
                "Creation GET: " + response.StatusCode + " " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<T>(cancellationToken: token))!;
        }
        async Task<GitWorkspaceCreation> Receipt(HttpResponseMessage response, HttpStatusCode expected)
        {
            Check(response.StatusCode == expected && response.Headers.CacheControl?.NoStore == true,
                "Creation receipt: " + response.StatusCode + " " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<GitWorkspaceCreation>(cancellationToken: token))!;
        }
        async Task Reject(CreateGitWorkspace request, HttpStatusCode expected, string? endpoint = null)
        {
            using var response = await Post(request, endpoint);
            Check(response.StatusCode == expected, "Expected " + expected + ": " + await response.Content.ReadAsStringAsync(token));
        }
        async Task<string> NewTaskApi(string title)
        {
            await using var scope = services.CreateAsyncScope();
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            var id = project.CreateTask(title, []).Id;
            await projects.SaveChangesAsync(token);
            return $"/api/projects/{projectId}/tasks/{id}/git/creations";
        }
        string Consumer(string endpoint) => "todograph:task:" + Guid.Parse(endpoint.Split('/')[5]).ToString("N");
        async Task<object> Fingerprint()
        {
            var mainGit = await Git(repository, "rev-parse", "--absolute-git-dir");
            var taskGit = await Git(originalWorktree, "rev-parse", "--absolute-git-dir");
            return new { mainHead = await Git(repository, "rev-parse", "HEAD"), mainBranch = await Git(repository, "symbolic-ref", "HEAD"),
                taskHead = await Git(originalWorktree, "rev-parse", "HEAD"), taskBranch = await Git(originalWorktree, "symbolic-ref", "HEAD"),
                mainIndex = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(mainGit, "index"), token))),
                taskIndex = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(taskGit, "index"), token))),
                mainStatus = await Git(repository, "--no-optional-locks", "status", "--porcelain=v1", "-z"),
                taskStatus = await Git(originalWorktree, "--no-optional-locks", "status", "--porcelain=v1", "-z"),
                mainFile = await File.ReadAllTextAsync(Path.Combine(repository, "shared.txt"), token),
                taskFile = await File.ReadAllTextAsync(Path.Combine(originalWorktree, "shared.txt"), token),
                originRefs = await Git(repository, "for-each-ref", "--format=%(refname) %(objectname)", "refs/remotes/"),
                config = await Git(repository, "config", "--local", "--list", "--null") };
        }

        var hookDirectory = Path.Combine(output, "creation-hooks"); Directory.CreateDirectory(hookDirectory);
        var hookMarker = Path.Combine(output, "post-checkout-ran.txt");
        var hook = Path.Combine(hookDirectory, "post-checkout");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nprintf ran > '" + hookMarker.Replace('\\', '/') + "'\n", token);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await Git(repository, "config", "core.hooksPath", hookDirectory);
        await Git(repository, "config", "branch.autoSetupMerge", "inherit");
        await Git(repository, "config", "branch.autoSetupRebase", "always");
        await Git(repository, "config", "branch.fixture/config-residue.remote", "origin");
        var hookControl = Path.Combine(output, "hook-control-worktree");
        await Git(repository, "worktree", "add", "--detach", "--", hookControl, startCommit);
        Check(File.Exists(hookMarker), "Control proves the real repository hook runs without the API override");
        File.Delete(hookMarker);

        var filterMarker = Path.Combine(output, "filter-ready.json");
        var filterScript = Path.Combine(output, "blocking-smudge.mjs");
        await File.WriteAllTextAsync(filterScript, """
            import {writeFile,rename} from 'node:fs/promises';
            import {createServer} from 'node:net';
            const chunks=[]; for await (const chunk of process.stdin) chunks.push(chunk);
            const server=createServer(); await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
            const marker=process.argv[2]; await writeFile(marker+'.tmp',JSON.stringify({pid:process.pid,port:server.address().port}));
            await rename(marker+'.tmp',marker);
            await new Promise(resolve=>server.once('close',resolve));
            process.stdout.write(Buffer.concat(chunks));
            """, token);
        await Git(repository, "config", "filter.workspace_test.smudge", "node \"" + filterScript.Replace('\\', '/') + "\" \"" + filterMarker.Replace('\\', '/') + "\"");
        await Git(repository, "config", "filter.workspace_test.clean", "cat");
        await Git(repository, "config", "filter.workspace_test.required", "true");
        var attributes = Path.Combine(output, "slow-attributes.txt"); var slowFile = Path.Combine(output, "slow-content.txt");
        await File.WriteAllTextAsync(attributes, "slow.dat filter=workspace_test\n", token);
        await File.WriteAllTextAsync(slowFile, "slow fixture content\n", token);
        var attributeBlob = await Git(repository, "hash-object", "-w", "--no-filters", "--", attributes);
        var contentBlob = await Git(repository, "hash-object", "-w", "--no-filters", "--", slowFile);
        var tree = await InputGit(repository, ["mktree"], $"100644 blob {attributeBlob}\t.gitattributes\n100644 blob {contentBlob}\tslow.dat\n", token);
        var slowCommit = await Git(repository, "commit-tree", tree, "-p", startCommit, "-m", "isolated smudge cancellation fixture");
        // Fixture-only setup is complete; subsequent API calls must not alter either existing checkout/config/remote refs.
        var before = await Fingerprint();
        await Git(repository, "replace", startCommit, await Git(repository, "rev-parse", "HEAD"));
        var request = new CreateGitWorkspace(Guid.NewGuid(), "api/подтверждённая-ветка", "новая рабочая папка", startCommit);
        GitWorkspaceCreation completed;
        using (var response = await Post(request)) completed = await Receipt(response, HttpStatusCode.OK);
        Check(completed is { State: "Completed", ConfirmedAt: not null } && completed.WorktreePath == Path.Combine(container, request.DirectoryName), "New branch/worktree at bounded sibling destination");
        Check(await Git(completed.WorktreePath, "rev-parse", "HEAD") == startCommit &&
            await Git(completed.WorktreePath, "branch", "--show-current") == request.Branch &&
            await Git(repository, "rev-parse", "refs/heads/" + request.Branch) == startCommit, "Exact confirmed SHA, never HEAD or newer origin");
        Check((await File.ReadAllTextAsync(Path.Combine(completed.WorktreePath, "shared.txt"), token)).Replace("\r\n", "\n") == "common\n", "Checkout content matches the requested old baseline");
        Check(File.Exists(Path.Combine(completed.WorktreePath, "base.txt")), "Replacement refs cannot change the meaning of the explicit commit SHA");
        await Git(repository, "replace", "-d", startCommit);
        Check(!File.Exists(hookMarker), "API disables repository hooks");
        Check(await Git(completed.WorktreePath, "status", "--porcelain=v1") == "", "Created worktree clean");
        Check(await Git(repository, "for-each-ref", "--format=%(upstream)", "refs/heads/" + request.Branch) == "",
            "Independent Git confirms no upstream despite inherited tracking settings");
        using (var replay = await Post(request with { StartCommit = startCommit.ToUpperInvariant() }))
            Check(await Receipt(replay, HttpStatusCode.OK) == completed, "Replay returns the original receipt/time, including normalized full SHA");
        await Reject(request with { Branch = "api/different" }, HttpStatusCode.Conflict);
        await Reject(request with { DirectoryName = "different" }, HttpStatusCode.Conflict);
        await Reject(request with { StartCommit = latestBase }, HttpStatusCode.Conflict);
        Check(await Get<GitWorkspaceCreation>(api + "/" + request.RequestId) == completed, "Read saved receipt");
        var registry = await Get<GitRegistrySnapshot>(path + "/registry");
        var ownEvidence = registry.Resources.Where(item => item.Creation?.OperationId == completed.OperationId).ToArray();
        Check(ownEvidence.Length == 2 && ownEvidence.All(item => item.CreationOrigin == "RecordedModuleCreation" &&
            item.Creation is { Creator: "GitWorkspaces", ForCurrentConsumer: true } && item.Creation.InitialCommit == startCommit && item.Exists),
            "Exactly two historical creation records, not a guessed Created flag");
        Check(ownEvidence.All(item => item.Connection is null), "Creation evidence is distinct from a connect receipt");
        using (var scope = services.CreateAsyncScope())
        {
            var task = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == taskId);
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token);
            Check(task.WorktreePath is null && run!.WorkingDirectory == originalWorktree, "Create does not silently redirect an active workflow");
        }

        var otherApi = await NewTaskApi("Другая задача для границ создания");
        using (var foreignReceipt = await http.GetAsync(otherApi + "/" + request.RequestId, token)) Check(foreignReceipt.StatusCode == HttpStatusCode.NotFound, "Receipt is consumer/task scoped");
        var otherRegistry = await Get<GitRegistrySnapshot>(otherApi.Replace("/creations", "/registry"));
        Check(otherRegistry.Resources.Where(item => item.Creation?.OperationId == completed.OperationId).All(item => item.Creation!.ForCurrentConsumer == false), "Other task sees historical producer, not an association to itself");
        using (var foreignProject = await http.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git/creations", request, token))
            Check(foreignProject.StatusCode == HttpStatusCode.NotFound, "Foreign project cannot create");
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, api) { Content = JsonContent.Create(request) })
        {
            crossOrigin.Headers.Add("Origin", "https://malicious.example");
            using var response = await http.SendAsync(crossOrigin, token);
            Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin creation denied");
        }
        await Reject(request with { RequestId = Guid.Empty }, HttpStatusCode.BadRequest);
        foreach (var invalid in new[] { "../escape", "C:\\escape", ".", "..", "NUL", "CON.txt", "CON .txt", "tail.", "tail ", "a/b", "a:b", "bad\nname" })
            await Reject(new(Guid.NewGuid(), "api/invalid-path", invalid, startCommit), HttpStatusCode.BadRequest);
        foreach (var invalid in new[] { "HEAD", "refs/heads/hidden", "--force", "bad..name", "@{-1}" })
            await Reject(new(Guid.NewGuid(), invalid, "invalid-branch", startCommit), HttpStatusCode.BadRequest);
        foreach (var invalid in new[] { "HEAD", "origin/feature/base", startCommit[..12] })
            await Reject(new(Guid.NewGuid(), "api/invalid-sha", "invalid-sha", invalid), HttpStatusCode.BadRequest);
        await Reject(new(Guid.NewGuid(), "api/missing-sha", "missing-sha", new string('a', startCommit.Length)), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "api/tree", "tree-sha", await Git(repository, "rev-parse", startCommit + "^{tree}")), HttpStatusCode.BadRequest);
        await Reject(new(Guid.NewGuid(), "main", "must-not-appear", startCommit), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "fixture/config-residue", "config-residue", startCommit), HttpStatusCode.Conflict);
        Check(!Directory.Exists(Path.Combine(container, "must-not-appear")), "Existing branch rejection does not create a destination");
        var existingFile = Path.Combine(container, "existing-file"); await File.WriteAllTextAsync(existingFile, "preserve", token);
        Directory.CreateDirectory(Path.Combine(container, "existing-directory"));
        await Reject(new(Guid.NewGuid(), "api/file-collision", "existing-file", startCommit), HttpStatusCode.Conflict);
        await Reject(new(Guid.NewGuid(), "api/directory-collision", "existing-directory", startCommit), HttpStatusCode.Conflict);
        Check(await File.ReadAllTextAsync(existingFile, token) == "preserve", "Existing file preserved");
        var movedContainer = Path.Combine(output, "moved-api-container");
        Directory.Move(container, movedContainer);
        try
        {
            await DirectoryLink(container, movedContainer, token);
            await Reject(new(Guid.NewGuid(), "api/junction-ancestor", "junction-ancestor", startCommit), HttpStatusCode.Conflict);
            Check(!Directory.Exists(Path.Combine(movedContainer, "junction-ancestor")), "Reparse ancestor cannot redirect API writes");
        }
        finally
        {
            if (Directory.Exists(container) && (File.GetAttributes(container) & FileAttributes.ReparsePoint) != 0) Directory.Delete(container);
            if (!Directory.Exists(container)) Directory.Move(movedContainer, container);
        }
        var stale = Path.Combine(container, "stale-registration");
        await Git(repository, "-c", "core.hooksPath=/dev/null", "worktree", "add", "--detach", "--", stale, startCommit);
        Directory.Move(stale, Path.Combine(output, "moved-stale-worktree"));
        await Reject(new(Guid.NewGuid(), "api/stale-registration", "stale-registration", startCommit), HttpStatusCode.Conflict);
        var nested = Path.Combine(repository, "nested-control");
        await Git(repository, "-c", "core.hooksPath=/dev/null", "worktree", "add", "--detach", "--", nested, startCommit);
        await using (var scope = services.CreateAsyncScope())
        {
            try
            {
                await scope.ServiceProvider.GetRequiredService<IGitWorkspaceCreator>().CreateAsync(nested, "fixture:nested",
                    new(Guid.NewGuid(), "api/nested-blocked", "nested-blocked", startCommit), token);
                throw new Exception("Creation inside the primary checkout was accepted.");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("внутри существующей рабочей копии", StringComparison.Ordinal)) { }
        }
        await Git(repository, "worktree", "remove", "--", nested);
        Check(!Directory.Exists(Path.Combine(repository, "nested-control-worktrees")), "Nested caller cannot create inside another existing checkout");
        Check((await Get<GitWorkspaceCreationHistory>(api)).Items.Count == 1, "Rejected preflights do not acquire creation receipts");

        // An external delete/recreate cannot turn the historical receipt into present identity/ownership.
        await Git(repository, "worktree", "remove", "--", completed.WorktreePath);
        await Git(repository, "update-ref", "-d", "refs/heads/" + completed.Branch, startCommit);
        await Git(repository, "branch", "--no-track", completed.Branch, latestBase);
        await Git(repository, "-c", "core.hooksPath=/dev/null", "worktree", "add", "--", completed.WorktreePath, completed.Branch);
        var recreated = await Get<GitRegistrySnapshot>(path + "/registry");
        Check(recreated.Resources.Where(item => item.Creation?.OperationId == completed.OperationId).All(item =>
            item.Head == latestBase && item.Creation!.InitialCommit == startCommit), "Historical evidence and current mutable Git state stay distinct");
        using (var replay = await Post(request)) Check(await Receipt(replay, HttpStatusCode.OK) == completed, "Replay never resets an externally changed resource");
        Check(await Git(repository, "rev-parse", "refs/heads/" + completed.Branch) == latestBase, "External replacement preserved");

        // Real checkout filter holds Git after the durable intent, allowing concurrent replay and caller cancellation.
        var cancelApi = await NewTaskApi("Отмена создания в изолированном Git-фильтре");
        var cancelRequest = new CreateGitWorkspace(Guid.NewGuid(), "api/cancelled", "cancelled-worktree", slowCommit);
        using var watcher = new FileSystemWatcher(output, Path.GetFileName(filterMarker)) { EnableRaisingEvents = true };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Created += (_, _) => ready.TrySetResult(); watcher.Renamed += (_, _) => ready.TrySetResult();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = http.PostAsJsonAsync(cancelApi, cancelRequest, cancellation.Token);
        var first = await Task.WhenAny(ready.Task, pending).WaitAsync(TimeSpan.FromSeconds(25), token);
        if (first == pending) { using var early = await pending; throw new Exception("Expected real filter to block checkout: " + await early.Content.ReadAsStringAsync(token)); }
        await ready.Task;
        using var filterState = JsonDocument.Parse(await File.ReadAllTextAsync(filterMarker, token));
        var filterPid = filterState.RootElement.GetProperty("pid").GetInt32();
        var inProgress = await Get<GitWorkspaceCreation>(cancelApi + "/" + cancelRequest.RequestId);
        Check(inProgress is { State: "Unconfirmed", ConfirmedAt: null }, "Durable intent is visible before Git success, never Created");
        using (var duplicate = await Post(cancelRequest, cancelApi)) Check((await Receipt(duplicate, HttpStatusCode.Accepted)).OperationId == inProgress.OperationId, "Concurrent retry does not launch another Git command");
        cancellation.Cancel();
        try { using var unexpected = await pending; throw new Exception("Cancelled caller unexpectedly succeeded."); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        GitWorkspaceCreation cancelled;
        var wait = Stopwatch.StartNew();
        do
        {
            cancelled = await Get<GitWorkspaceCreation>(cancelApi + "/" + cancelRequest.RequestId);
            if (cancelled.State != "Unconfirmed") break;
            await Task.Delay(40, token); // Bounded condition wait for the actual persisted cancellation receipt.
        } while (wait.Elapsed < TimeSpan.FromSeconds(20));
        Check(cancelled is { State: "Uncertain", ConfirmedAt: null }, "Cancelled native mutation is recorded as uncertain, never auto-completed");
        var exitWait = Stopwatch.StartNew();
        while (IsAlive(filterPid) && exitWait.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20, token);
        Check(!IsAlive(filterPid), "Cancellation kills the real Git filter process tree");
        using (var replay = await Post(cancelRequest, cancelApi)) Check(await Receipt(replay, HttpStatusCode.Conflict) == cancelled, "Uncertain outcome is not auto-retried");
        await Reject(cancelRequest with { RequestId = Guid.NewGuid(), Branch = "api/cancel-bypass", DirectoryName = "cancel-bypass" }, HttpStatusCode.Conflict, cancelApi);

        // Actual Git succeeds, but a test-only SQLite trigger rejects confirmation. Evidence must roll back.
        var failureApi = await NewTaskApi("Отказ SQLite после успешного Git");
        var failure = new CreateGitWorkspace(Guid.NewGuid(), "api/unconfirmed-storage", "unconfirmed-storage", startCommit);
        await Sql(database, $"CREATE TRIGGER fixture_reject_confirmation BEFORE UPDATE OF State ON git_workspace_creations WHEN NEW.State='Completed' AND NEW.ConsumerReference='{Consumer(failureApi)}' BEGIN SELECT RAISE(FAIL,'fixture confirmation failure'); END;", token);
        GitWorkspaceCreation storageFailure;
        using (var response = await Post(failure, failureApi)) storageFailure = await Receipt(response, HttpStatusCode.Conflict);
        await Sql(database, "DROP TRIGGER fixture_reject_confirmation", token);
        Check(storageFailure is { State: "Uncertain", ConfirmedAt: null } && await Git(storageFailure.WorktreePath, "rev-parse", "HEAD") == startCommit, "Git success without durable confirmation is not claimed as Completed");
        var failedRegistry = await Get<GitRegistrySnapshot>(failureApi.Replace("/creations", "/registry"));
        Check(failedRegistry.Resources.Where(item => item.Name == failure.Branch || item.Name == storageFailure.WorktreePath)
            .All(item => item.Creation is null && item.CreationOrigin == "Unknown"), "No creation evidence leaked from the rolled-back transaction");
        using (var replay = await Post(failure, failureApi)) Check(await Receipt(replay, HttpStatusCode.Conflict) == storageFailure, "Storage uncertainty is stable on replay");

        // Prepared interrupted intent models persisted state after a lost host, without guessing success from names.
        var interruptedApi = await NewTaskApi("Восстановление прерванного намерения");
        var interrupted = new CreateGitWorkspace(Guid.NewGuid(), "api/interrupted", "interrupted", startCommit);
        var common = Path.GetFullPath(await Git(repository, "rev-parse", "--path-format=absolute", "--git-common-dir"));
        var repoKey = OperatingSystem.IsWindows() ? common.ToUpperInvariant() : common;
        await SeedIntent(database, repoKey, Consumer(interruptedApi), interrupted, Path.Combine(container, interrupted.DirectoryName), token);
        Check((await Get<GitWorkspaceCreation>(interruptedApi + "/" + interrupted.RequestId)).State == "Unconfirmed", "Read does not mutate interrupted state or invent activity/success");
        GitWorkspaceCreation recovered;
        using (var replay = await Post(interrupted, interruptedApi)) recovered = await Receipt(replay, HttpStatusCode.Conflict);
        Check(recovered.State == "Uncertain" && !Directory.Exists(recovered.WorktreePath), "Free lease plus old intent becomes uncertain, with no native retry");

        var pagingApi = await NewTaskApi("Постраничная история создания");
        for (var i = 0; i < 51; i++) await SeedIntent(database, repoKey, Consumer(pagingApi),
            new(Guid.NewGuid(), "fixture/history/" + i, "history-" + i, startCommit), Path.Combine(container, "history-" + i), token);
        var history = await Get<GitWorkspaceCreationHistory>(pagingApi);
        Check(history.Items.Count == 50 && history.NextAfter is not null, "Creation history is explicitly paged");
        var remainder = await Get<GitWorkspaceCreationHistory>(pagingApi + "?after=" + history.NextAfter);
        Check(remainder.Items.Count == 1 && remainder.NextAfter is null && history.Items.Concat(remainder.Items).Select(item => item.OperationId).Distinct().Count() == 51, "Creation cursor handles timestamp ties without duplicates");
        using (var invalidCursor = await http.GetAsync(api + "?after=-1", token)) Check(invalidCursor.StatusCode == HttpStatusCode.BadRequest, "Invalid creation history cursor rejected");
        await using (var restarted = new ServiceCollection().AddLogging().AddGitWorkspaceRegistry(database).BuildServiceProvider())
        {
            await restarted.InitializeGitWorkspaceRegistryAsync(token);
            await using var scope = restarted.CreateAsyncScope();
            var creator = scope.ServiceProvider.GetRequiredService<IGitWorkspaceCreator>();
            Check(await creator.CreateAsync(repository, "todograph:task:" + taskId.ToString("N"), request, token) == completed, "Independent restarted module returns the same historical receipt without recreating/resetting Git");
        }
        var after = await Fingerprint();
        Check(JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after), "Existing primary/task HEAD, branch, index, files, config and remote refs unchanged");
        Check(!File.Exists(hookMarker), "No API call enabled project hooks");
        await File.WriteAllTextAsync(Path.Combine(output, "creation-result.json"), JsonSerializer.Serialize(new { startCommit, latestBase, completed,
            ownEvidence, inProgress, cancelled, storageFailure, recovered, history, remainder, before, after, filterScript }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS Git creation API: exact SHA/new branch+worktree/no upstream; durable intent/confirmed historical evidence; hooks disabled; collisions/path/ownership guards; concurrent replay, actual filter cancellation, SQLite confirmation failure, interrupted intent/restart/history; existing checkouts/config/origin unchanged. Evidence " + output);
    }

    private static bool IsAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
    private static async Task DirectoryLink(string link, string target, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        var start = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Check(process.ExitCode == 0, "Fixture junction creation failed: " + await stdout + await stderr);
    }
    private static async Task<string> InputGit(string root, string[] args, string input, CancellationToken token)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git")
        { WorkingDirectory = root, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
        await process.StandardInput.WriteAsync(input.AsMemory(), token); process.StandardInput.Close();
        await process.WaitForExitAsync(token);
        Check(process.ExitCode == 0, "Fixture Git stdin: " + await stderr);
        return (await stdout).Trim();
    }
    private static async Task Sql(string database, string sql, CancellationToken token)
    {
        await using var connection = new SqliteConnection("Data Source=" + database);
        await connection.OpenAsync(token);
        using var command = connection.CreateCommand(); command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
    private static async Task SeedIntent(string database, string repoKey, string consumer, CreateGitWorkspace request, string path, CancellationToken token)
    {
        await using var connection = new SqliteConnection("Data Source=" + database);
        await connection.OpenAsync(token);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO git_workspace_creations(Id,RepositoryKey,ConsumerReference,RequestId,Branch,DirectoryName,WorktreePath,WorktreeKey,StartCommit,State,RecordedAt)
            VALUES($id,$repo,$consumer,$request,$branch,$directory,$path,$key,$sha,'Unconfirmed',$time)
            """;
        command.Parameters.AddWithValue("$id", Guid.NewGuid()); command.Parameters.AddWithValue("$repo", repoKey);
        command.Parameters.AddWithValue("$consumer", consumer); command.Parameters.AddWithValue("$request", request.RequestId);
        command.Parameters.AddWithValue("$branch", request.Branch); command.Parameters.AddWithValue("$directory", request.DirectoryName);
        command.Parameters.AddWithValue("$path", path); command.Parameters.AddWithValue("$key", OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);
        command.Parameters.AddWithValue("$sha", request.StartCommit); command.Parameters.AddWithValue("$time", 1_800_000_000_000L);
        await command.ExecuteNonQueryAsync(token);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
