using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Plugins.Host;

internal static class ObservationChecks
{
    internal static async Task RunAsync(string? enginePackage, string providerPackage)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-launch-status", "adapter-" + Guid.NewGuid().ToString("N")));
        var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(providerPackage, "plugin.json"), token))!.AsObject();
        var id = manifest["id"]!.GetValue<string>();
        var ownsEngine = manifest["exports"]!.AsArray().Any(item => item?.GetValue<string>() == "application-launch-engine");
        Check(ownsEngine == (enginePackage is null), "Select exactly one engine: owned standalone package or explicit legacy dependency fixture.");
        if (enginePackage is not null)
        {
            var engineId = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(enginePackage, "plugin.json"), token))!["id"]!.GetValue<string>();
            Copy(enginePackage, Path.Combine(packages, engineId));
        }
        Copy(providerPackage, Path.Combine(packages, id));
        var repository = Path.Combine(output, "repository"); var worktree = Path.Combine(output, "linked worktree");
        Directory.CreateDirectory(repository);
        await Git(repository, ["init", "--initial-branch=main"], token);
        await Git(repository, ["-c", "user.name=Own fixture", "-c", "user.email=fixture@example.test", "commit", "--allow-empty", "-m", "Own fixture"], token);
        await Git(repository, ["worktree", "add", "--no-track", "-b", "feature/TRAVELLINE-1-observation", worktree], token);
        var fastWorktree = Path.Combine(output, "fast linked worktree");
        await Git(repository, ["worktree", "add", "--detach", fastWorktree, "HEAD"], token);
        var project = Guid.NewGuid(); var ownerId = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(packages, id, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project }), token);
        await using var owner = new ObservationOwner(repository, worktree, project, ownerId);
        await using var fastOwner = new ObservationOwner(repository, fastWorktree, project, Guid.NewGuid()); fastOwner.Update("ready");
        var runs = Path.GetDirectoryName(Path.GetDirectoryName(owner.Manifest))!;
        var slowPaths = new List<string>();
        foreach (var runId in new[] { Guid.Parse("00000000-0000-4000-8000-000000000001"), Guid.Parse("00000000-0000-4000-8000-000000000002") })
        {
            var record = ObservationOwner.Record(runId, worktree, Guid.NewGuid(), Guid.NewGuid(), "InternalApi");
            var path = Path.Combine(runs, runId.ToString("N"), "run.json"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, record.ToJsonString(), token); slowPaths.Add(path);
        }
        var original = await File.ReadAllTextAsync(owner.Manifest, token);
        var legacy = Path.Combine(repository, ".todograph/runtime/stands", ownerId.ToString("N"), "stand.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!); await File.WriteAllTextAsync(legacy, "{\"schemaVersion\":2,\"state\":\"ready\"}", token);
        var legacyOriginal = await File.ReadAllTextAsync(legacy, token);
        var settings = new ObservationSettings();
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IPluginProjectContext>(new ObservationProjects(project, repository));
        builder.Services.AddSingleton<IGitWorktreeIdentityReader>(new ObservationForbiddenIdentity());
        builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };
        var pathBase = $"/api/plugins/{id}/projects/{project}/launch-observations";
        var query = "?directory=" + Uri.EscapeDataString(worktree);
        async Task<JsonObject> Read() => await Get(http, pathBase + query, token);
        var initial = await Read();
        Check(initial["state"]!.GetValue<string>() == "loading" && initial["activeCount"] is null, "Initial is not a confirmed zero.");
        async Task<JsonObject> ReadFast() => await Get(http, pathBase + "?directory=" + Uri.EscapeDataString(fastWorktree), token);
        await ReadFast();
        string? lastStage = null;
        await Until(async () =>
        {
            var value = await Read(); var state = Find(value, owner.Id)?["state"]?.GetValue<string>();
            var stage = $"{value["state"]} complete={value["complete"]} runs={value["runs"]?.AsArray().Count} owner={state} error={value["error"]}";
            if (stage != lastStage) Console.WriteLine(lastStage = stage);
            var fast = await ReadFast();
            return state == "building" && !value["complete"]!.GetValue<bool>() && fast["complete"]!.GetValue<bool>() &&
                Find(fast, fastOwner.Id)?["state"]?.GetValue<string>() == "ready";
        }, token);
        var watch = Stopwatch.StartNew(); var partial = await Read(); watch.Stop();
        Check(watch.Elapsed < TimeSpan.FromSeconds(1) && partial["sourceCoverage"]!.GetValue<string>() == "sm-local-launch-schema1-only", "GET waited for IPC or hid coverage.");
        await Until(async () => (await Read())["complete"]!.GetValue<bool>(), token);
        var full = await Read();
        Check(full["activeCount"]!.GetValue<int>() == 1 && full["unreachableCount"]!.GetValue<int>() == 2, "Wrong confirmed counts.");
        Check(Find(full, owner.Id)!["projectId"]!.GetValue<string>() == project.ToString() && Find(full, owner.Id)!["ownerId"]!.GetValue<string>() == ownerId.ToString(), "Managed scope lost.");
        Check(await File.ReadAllTextAsync(owner.Manifest, token) == original && await File.ReadAllTextAsync(legacy, token) == legacyOriginal, "Observer changed registrations or legacy history.");
        var descriptor = await Get(http, $"/api/plugin-catalog/{id}?projectId={project}", token);
        Check(descriptor.ToJsonString().Contains("launch.observations.read", StringComparison.Ordinal), "Public operation missing from host catalog.");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var publicRead = await scope.ServiceProvider.GetRequiredService<IPluginPublicApi>().ReadAsync(id, "launch.observations.read", "1.0", project, new JsonObject { ["directory"] = worktree }, token);
            Check(publicRead.ToJsonString().Contains("application-launch-observation-v1", StringComparison.Ordinal), "Controlled public read failed.");
        }
        using (var foreign = await http.GetAsync($"/api/plugins/{id}/projects/{Guid.NewGuid()}/launch-observations" + query, token))
            Check(foreign.StatusCode == HttpStatusCode.Forbidden, "Another project read source data.");
        using (var main = await http.GetAsync(pathBase + "?directory=" + Uri.EscapeDataString(repository), token))
            Check(main.StatusCode == HttpStatusCode.Conflict, "Main checkout accepted as linked worktree.");
        var unregistered = Path.Combine(output, "unregistered"); Directory.CreateDirectory(unregistered);
        var unregisteredPath = pathBase + "?directory=" + Uri.EscapeDataString(unregistered);
        var unvalidated = await Get(http, unregisteredPath, token);
        Check(unvalidated["state"]!.GetValue<string>() == "loading" && unvalidated["activeCount"] is null, "Unregistered path immediately exposed a result");
        await Until(async () => (await Get(http, unregisteredPath, token))["state"]!.GetValue<string>() == "unavailable", token);
        Check((await Get(http, unregisteredPath, token))["runs"]!.AsArray().Count == 0, "Unregistered path exposed registry data");
        owner.Update("ready");
        await Until(async () => Find(await Read(), owner.Id)?["state"]?.GetValue<string>() == "ready", token);
        var ready = await Read(); var observedAt = Find(ready, owner.Id)!["observedAt"]!.GetValue<string>();
        await settings.SetEnabledAsync(project, id, false, token);
        using (var disabled = await http.GetAsync(pathBase + query, token)) Check(disabled.StatusCode == HttpStatusCode.Forbidden, "Disabled provider read allowed.");
        // Текущий разрешённый проход может завершиться; следующие не должны начинаться.
        await Task.Delay(TimeSpan.FromSeconds(6), token); var requests = owner.Requests;
        await Task.Delay(TimeSpan.FromSeconds(3), token); Check(owner.Requests == requests, "Disabled worker continued reading IPC.");
        using (var locked = new FileStream(owner.Manifest, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await settings.SetEnabledAsync(project, id, true, token);
            var resumed = await Read(); var lastAt = Find(resumed, owner.Id)!["observedAt"]!.GetValue<string>();
            Check(string.CompareOrdinal(lastAt, observedAt) >= 0, "Last-good time moved backwards.");
            await Until(async () => Find(await Read(), owner.Id)?["state"]?.GetValue<string>() == "invalid", token);
            var failed = await Read();
            Check(Find(failed, owner.Id)!["observedAt"]!.GetValue<string>() == lastAt && Find(failed, owner.Id)!["lastConfirmedState"]!.GetValue<string>() == "ready", "Failed refresh lost last-good state/time.");
        }
        await Until(async () => Find(await Read(), owner.Id)?["state"]?.GetValue<string>() == "ready", token);
        foreach (var path in slowPaths) File.Delete(path);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var version = runtime.Read(id)!.Version;
        for (var round = 1; round <= 6; round++)
        {
            var next = new Version(Version.Parse(version).Major, Version.Parse(version).Minor + 1, 0).ToString();
            var status = await runtime.ReloadAsync(id, version, _ =>
            {
                manifest["version"] = next; File.WriteAllText(Path.Combine(packages, id, "plugin.json"), manifest.ToJsonString()); return Task.CompletedTask;
            }, TimeSpan.FromSeconds(15), token);
            Check(status.RetiredGenerations == round, "Private library/worker generation did not collect."); version = next;
            await Read();
            await Until(async () => Find(await Read(), owner.Id)?["state"]?.GetValue<string>() == "ready", token);
        }
        var shutdown = Stopwatch.StartNew(); await app.StopAsync(token); shutdown.Stop();
        Check(shutdown.Elapsed < TimeSpan.FromSeconds(3), "Observer shutdown did not cancel its readers.");
        Check(await File.ReadAllTextAsync(legacy, token) == legacyOriginal, "Legacy history mutated.");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, privateHostHttp = true, controlledPublicRead = true, sourceCoverageExplicit = true,
            partialBeforeSlowIpc = true, independentWorktreeBeforeSlowIpc = true, membershipOnly = true,
            unregisteredDenied = true, ownershipAndDisabled = true, lastGoodRecovery = true, collections = 6,
            standaloneOwnedEngine = ownsEngine,
            realServiceManagementStarted = false, productionPackagesInstalled = false, initialReadMilliseconds = watch.Elapsed.TotalMilliseconds,
        }), token);
        Console.WriteLine("PASS native library/private adapter snapshot API: " + output);
    }
    private static JsonObject? Find(JsonObject value, Guid id) => value["runs"]!.AsArray().OfType<JsonObject>().FirstOrDefault(run =>
        run["runId"]?.GetValue<string>() == id.ToString() || Path.GetFileName(Path.GetDirectoryName(run["manifestPath"]!.GetValue<string>())) == id.ToString("N"));
    private static async Task<JsonObject> Get(HttpClient http, string path, CancellationToken token)
    {
        using var response = await http.GetAsync(path, token); var text = await response.Content.ReadAsStringAsync(token);
        Check(response.IsSuccessStatusCode, $"{response.StatusCode} {path}: {text}"); return JsonNode.Parse(text)!.AsObject();
    }
    private static async Task Until(Func<Task<bool>> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(40));
        while (!await condition()) await Task.Delay(100, timeout.Token);
    }
    private static async Task Git(string directory, string[] arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo("git.exe") { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token); await output; Check(process.ExitCode == 0, await error);
    }
    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
