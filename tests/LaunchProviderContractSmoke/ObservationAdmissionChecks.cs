using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class ObservationAdmissionChecks
{
    internal static async Task RunAsync(string package)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/standalone-observation-admission", Guid.NewGuid().ToString("N")));
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(package, "plugin.json"), token))!;
        var id = manifest["id"]!.GetValue<string>(); var plugins = Path.Combine(root, "plugins"); var destination = Path.Combine(plugins, id);
        foreach (var file in Directory.GetFiles(package, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(package, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        Check(manifest["exports"]!.AsArray().Any(item => item?.GetValue<string>() == "application-launch-engine"), "Admission proof requires the standalone owned engine.");
        var project = Guid.NewGuid(); var repository = Path.Combine(root, "repository"); Directory.CreateDirectory(repository);
        await File.WriteAllTextAsync(Path.Combine(destination, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project }), token);
        for (var index = 0; index < 64; index++) Directory.CreateDirectory(Path.Combine(root, "worktree-" + index));
        var membership = new DelayedMembership(root, repository); var settings = new ObservationSettings();
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IGitWorktreeMembershipReader>(membership);
        builder.Services.AddSingleton<IGitWorktreeIdentityReader>(new ObservationForbiddenIdentity());
        builder.Services.AddSingleton<IPluginProjectContext>(new ObservationProjects(project, repository)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var catalog = PluginCatalog.Discover(builder.Services, plugins, logger.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
        string PathFor(int number) => $"/api/plugins/{id}/projects/{project}/launch-observations?directory=" + Uri.EscapeDataString(Path.Combine(root, "worktree-" + number));
        async Task<JsonObject> Read(int number)
        {
            using var response = await http.GetAsync(PathFor(number), token);
            var raw = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, $"Read {number}: {response.StatusCode} {raw}");
            return JsonNode.Parse(raw)!.AsObject();
        }

        // Только repository membership заменён управляемой задержкой. Реальный private
        // host, HTTP, bounded worker и нейтральный registry reader исполняются из пакета.
        async Task Loading(int number)
        {
            var raw = await http.GetStringAsync(PathFor(number), token).WaitAsync(TimeSpan.FromSeconds(3), token);
            var view = JsonNode.Parse(raw)!;
            Check(view["state"]!.GetValue<string>() == "loading" && view["complete"]!.GetValue<bool>() == false &&
                view["activeCount"] is null && view["runs"]!.AsArray().Count == 0, "Unvalidated path exposed a result");
        }
        await Loading(0);
        await Until(() => membership.Active == 1, token);
        await Task.WhenAll(Enumerable.Range(1, 5).Select(Loading));
        Check(membership.Total == 1, "GET performed foreground or per-card membership validation");
        membership.Release();
        await UntilAsync(async () => (await Read(0))["complete"]!.GetValue<bool>(), token);
        Check((await Read(0))["activeCount"]!.GetValue<int>() == 0, "Validated empty registry was not confirmed");
        await Until(() => membership.Active == 1 && membership.Total == 2, token);
        var lastGood = (await Read(0))["catalogObservedAt"]!.GetValue<string>();
        await Loading(5);
        Check((await Read(0))["state"]!.GetValue<string>() == "ready", "Existing snapshot waited for the shared membership read");
        membership.Denied = Path.Combine(root, "worktree-1"); membership.Release();
        await UntilAsync(async () => (await Read(1))["state"]!.GetValue<string>() == "unavailable" && (await Read(5))["complete"]!.GetValue<bool>(), token);
        Check((await Read(1))["activeCount"] is null && (await Read(1))["runs"]!.AsArray().Count == 0, "Unvalidated registry exposed confirmed data");
        lastGood = (await Read(0))["catalogObservedAt"]!.GetValue<string>();
        await Until(() => membership.Active == 1 && membership.Total == 3, token);
        membership.Failure = true; membership.Release();
        await UntilAsync(async () => (await Read(0))["state"]!.GetValue<string>() == "unavailable", token);
        var failed = await Read(0);
        Check(failed["catalogObservedAt"]!.GetValue<string>() == lastGood && failed["activeCount"] is null && !failed["complete"]!.GetValue<bool>(),
            "Membership failure fabricated a fresh/empty result or discarded last-good time");
        await Until(() => membership.Active == 1 && membership.Total == 4, token);
        membership.Failure = false; membership.Denied = null;
        await settings.SetEnabledAsync(project, id, false, token); membership.Release();
        await Until(() => membership.Active == 0, token);
        using (var disabled = await http.GetAsync(PathFor(0), token)) Check(disabled.StatusCode == HttpStatusCode.Forbidden, "Disabled provider allowed a read");
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        Check(membership.Total == 4, "Disabled background worker continued membership reads");
        await settings.SetEnabledAsync(project, id, true, token);
        await Until(() => membership.Active == 1 && membership.Total == 5, token); membership.Release();
        await UntilAsync(async () => (await Read(0))["state"]!.GetValue<string>() == "ready" && (await Read(1))["state"]!.GetValue<string>() == "ready", token);
        lastGood = (await Read(0))["catalogObservedAt"]!.GetValue<string>();
        await Until(() => membership.Active == 1 && membership.Total == 6, token);
        membership.AgeSeconds = 31; membership.Release();
        await UntilAsync(async () => (await Read(0))["error"]?.GetValue<string>().Contains("устарела") == true, token);
        Check((await Read(0))["catalogObservedAt"]!.GetValue<string>() == lastGood, "Stale membership advanced source time");
        await Until(() => membership.Active == 1 && membership.Total == 7, token);
        membership.AgeSeconds = 0; membership.WrongRepository = true; membership.Release();
        await UntilAsync(async () => (await Read(0))["error"]?.GetValue<string>().Contains("текущего репозитория") == true, token);
        Check((await Read(0))["catalogObservedAt"]!.GetValue<string>() == lastGood, "Foreign repository snapshot was used");
        await Until(() => membership.Active == 1 && membership.Total == 8, token);
        membership.WrongRepository = false; membership.AgeSeconds = -60;
        membership.Release();
        await UntilAsync(async () => (await Read(0))["error"]?.GetValue<string>().Contains("устарела") == true, token);
        await Until(() => membership.Active == 1 && membership.Total == 9, token);
        membership.AgeSeconds = 0; membership.Release();
        await UntilAsync(async () => (await Read(0))["state"]!.GetValue<string>() == "ready", token);
        // Сначала подтверждаем восстановление соседа после отрицательного membership.
        // Иначе четыре slow IPC могут первыми занять readers, а ready ещё не было.
        await Until(() => membership.Active == 1 && membership.Total == 10, token);
        var ipc = new DelayedRegistryReplies(); var owners = new List<ObservationOwner>();
        var watch = new Stopwatch();
        try
        {
            for (var index = 6; index <= 10; index++)
            {
                owners.Add(new ObservationOwner(repository, Path.Combine(root, "worktree-" + index), project, Guid.NewGuid(), beforeResponse: ipc.WaitAsync));
                await Loading(index);
            }
            membership.Release();
            // Snapshot текущего цикла снят до регистрации новых owners. Следующий
            // цикл включает все пять, не полагаясь на скорость HTTP/порядок dictionary.
            await Until(() => membership.Active == 1 && membership.Total == 11, token);
            membership.Release();
            await Until(() => ipc.Active == 4, token);
            await Loading(11); // Пятый IPC ждёт слота, но новый GET не ждёт reader queue.
            Check((await Read(0))["state"]!.GetValue<string>() == "ready", "Slow registries hid a completed neighbour");
            await Task.Delay(200, token);
            Check(ipc.Maximum == 4 && owners.Sum(owner => owner.Requests) == 4, "More than four worktree registries bypassed the owner limit");
            ipc.Release();
            await UntilAsync(async () => (await Read(10))["complete"]!.GetValue<bool>() && owners.All(owner => owner.Requests > 0), token);
            for (var index = 12; index < 64; index++) await Read(index);
            using (var overLimit = await http.GetAsync(PathFor(64), token))
                Check(overLimit.StatusCode == HttpStatusCode.Conflict && (await overLimit.Content.ReadAsStringAsync(token)).Contains("64"), "Context limit was not explicit.");
            await Read(0);
            await Until(() => membership.Active > 0, token);
            watch.Start(); await app.StopAsync(token); watch.Stop();
            Check(membership.Active == 0 && membership.Maximum == 1 && watch.Elapsed < TimeSpan.FromSeconds(3), "Worker stop failed to cancel its shared reader or exceeded repository concurrency.");
        }
        finally
        {
            ipc.Release();
            foreach (var owner in owners) await owner.DisposeAsync();
        }
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, standalonePrivateHostHttp = true, registrationActive = 1, registrationQueue = 32,
            repositoryValidationMaximum = membership.Maximum, contextLimit = 64, overflowExplicit = true,
            existingSnapshotIndependent = true, firstGetIndependentOfGit = true, shutdownMilliseconds = watch.Elapsed.TotalMilliseconds,
            oneMembershipReadPerRepositoryCycle = true, membershipFailurePreservesLastGood = true, disabledDuringMembershipRechecked = true,
            staleFutureAndForeignRepositoryRejected = true, actualRegistryMaximum = ipc.Maximum, waitingRegistryDoesNotBlockApi = true,
            membershipIsControlledFixture = true, nativeWorktreeValidationProven = false, realServiceManagementStarted = false,
            productionPackagesInstalled = false,
        }), token);
        Console.WriteLine("PASS shared repository observer: early GET, membership/failure/disabled guards, limits and shutdown: " + root);
    }
    private static async Task Until(Func<bool> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private static void Check(bool value, string error) { if (!value) throw new Exception(error); }
    private static async Task UntilAsync(Func<Task<bool>> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!await condition()) await Task.Delay(20, timeout.Token);
    }
    private sealed class DelayedMembership(string root, string repository) : IGitWorktreeMembershipReader
    {
        private readonly SemaphoreSlim gate = new(0, 1);
        private int active, maximum, total;
        internal volatile string? Denied;
        internal volatile bool Failure;
        internal volatile int AgeSeconds;
        internal volatile bool WrongRepository;
        internal int Active => Volatile.Read(ref active);
        internal int Maximum => Volatile.Read(ref maximum);
        internal int Total => Volatile.Read(ref total);
        internal void Release() => gate.Release();
        public async Task<GitWorktreeMembershipSnapshot> ReadAsync(string directory, CancellationToken token)
        {
            Check(directory == repository, "Observer did not pass its confirmed repository context");
            var count = Interlocked.Increment(ref active); Interlocked.Increment(ref total);
            int previous; do { previous = Maximum; if (count <= previous) break; } while (Interlocked.CompareExchange(ref maximum, count, previous) != previous);
            try
            {
                await gate.WaitAsync(token);
                if (Failure) return new(repository, "Unavailable", "Controlled Git unavailable", null, []);
                var rows = Enumerable.Range(0, 64).Select(number => Path.Combine(root, "worktree-" + number)).Select(path =>
                    new GitWorktreeMembership(path, path == Denied ? "Unavailable" : "Ready", path == Denied ? "Controlled unregistered worktree" : null)).ToArray();
                return new(WrongRepository ? repository + "-foreign" : repository, "Ready", null, DateTimeOffset.UtcNow.AddSeconds(-AgeSeconds), rows);
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }
    private sealed class DelayedRegistryReplies
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int active, maximum;
        internal int Active => Volatile.Read(ref active);
        internal int Maximum => Volatile.Read(ref maximum);
        internal void Release() => release.TrySetResult();
        internal async Task WaitAsync(CancellationToken token)
        {
            var count = Interlocked.Increment(ref active);
            int previous; do { previous = Maximum; if (count <= previous) break; } while (Interlocked.CompareExchange(ref maximum, count, previous) != previous);
            try { await release.Task.WaitAsync(token); }
            finally { Interlocked.Decrement(ref active); }
        }
    }
}
