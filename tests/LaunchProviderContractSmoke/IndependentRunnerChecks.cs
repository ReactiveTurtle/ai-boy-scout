using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;
using TodoGraph.Plugins.Host;

internal static class IndependentRunnerChecks
{
    internal static async Task RunAsync(string enginePackage, string providerPackage)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts", "sm-component-runner", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var repository = Path.Combine(output, "repository с пробелами"); Directory.CreateDirectory(repository);
        var worktree = Path.Combine(output, "linked worktree"); var packages = Path.Combine(output, "plugins");
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var (source, id) in new[] { (enginePackage, "application-launch"), (providerPackage, "service-management-launch") })
            Copy(source, Path.Combine(packages, id));
        await Git(repository, "init", "--initial-branch=main"); await Git(repository, "config", "user.name", "Launcher fixture"); await Git(repository, "config", "user.email", "fixture@example.invalid");
        var api = Path.Combine(repository, "src/Api/ServiceManagement.ExtranetApi"); Directory.CreateDirectory(api);
        await File.WriteAllTextAsync(Path.Combine(api, "ServiceManagement.ExtranetApi.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>ExtranetApi</AssemblyName><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>
            """, token);
        await File.WriteAllTextAsync(Path.Combine(api, "Program.cs"), """
            var app = WebApplication.Create(args); app.MapGet("/health/readiness", () => "owned-api"); app.MapGet("/extranet/ready", () => "owned-api"); app.MapGet("/extranet/swagger/index.html", () => "fixture-swagger"); app.Run();
            """, token);
        foreach (var component in new[] { "InternalApi", "PublicApi" })
        {
            var sibling = Path.Combine(repository, "src/Api/ServiceManagement." + component); Directory.CreateDirectory(sibling);
            await File.WriteAllTextAsync(Path.Combine(sibling, "ServiceManagement." + component + ".csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>" + component + "</AssemblyName><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>", token);
            await File.WriteAllTextAsync(Path.Combine(sibling, "Program.cs"), "var app = WebApplication.Create(args); app.MapGet(\"/health/readiness\", () => \"owned-" + component + "\"); app.Run();", token);
        }
        var ui = Path.Combine(repository, "src/ExtranetWeb"); Directory.CreateDirectory(Path.Combine(ui, "ClientApp"));
        await File.WriteAllTextAsync(Path.Combine(ui, "ClientApp/input.txt"), "owned-ui", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "Gulpfile.js"), "// own build input", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "package-lock.json"), "{}", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "package.json"), """{"scripts":{"build:dev":"node build.cjs"}}""", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "build.cjs"), "const f=require('fs');f.writeFileSync('build.count',String(Number(f.existsSync('build.count')?f.readFileSync('build.count','utf8'):'0')+1));f.mkdirSync('wwwroot',{recursive:true});f.writeFileSync('wwwroot/index.html',f.readFileSync('ClientApp/input.txt'));", token);
        await File.WriteAllTextAsync(Path.Combine(ui, "server.js"), "const http=require('http'),fs=require('fs');http.createServer((q,r)=>r.end(fs.readFileSync('wwwroot/index.html'))).listen(Number(process.argv[2]),'127.0.0.1');", token);
        await Git(repository, "add", "."); await Git(repository, "commit", "-m", "owned application fixture");
        await Git(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/TRAVELLINE-1-component-fixture", worktree);
        Directory.CreateDirectory(Path.Combine(worktree, "src/ExtranetWeb/node_modules"));
        var project = Project.Create("Owned component launcher fixture", repository); var owner = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(packages, "service-management-launch", PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project.Id }), token);
        var baseline = JsonSerializer.Deserialize<ApplicationProfile>(await File.ReadAllTextAsync("C:/projects/service-management/.todograph/launch/prepared/observable-20261126-c7a46e/before.json", token), json)!;
        var files = baseline.Files!.ToDictionary(file => file.Path, file => file.Content);
        var toolsSource = "C:/projects/service-management/.todograph/plugins/service-management-launch/launcher-v2";
        foreach (var name in new[] { "README-independent.md", "Run-IndependentComponent.ps1", "Build-Stand.ps1", "Launch-Progress.ps1", "Launch-Links.ps1", "Ui-BuildFingerprint.mjs", "Run-NginxComponent.ps1", "Invoke-StandDocker.ps1", "Read-ComponentRoutes.ps1", "Read-StandTcpListeners.ps1", "Write-DynamicNginxConfig.ps1", "nginx-owner-v2.sh" })
            files["local-stand/" + name] = (await File.ReadAllTextAsync(Path.Combine(toolsSource, name), token)).TrimStart('\uFEFF');
        var profiles = new ApplicationProfileStore(Path.Combine(output, "legacy"));
        var componentNames = new[] { "ExtranetApi", "ExtranetWeb", "InternalApi", "PublicApi", "nginx" };
        var profile = profiles.Write(project, new ApplicationProfile(componentNames.Select(name => new ApplicationServiceProfile(name, ".", $"& (Join-Path $PSScriptRoot 'files/local-stand/Run-IndependentComponent.ps1') -Worktree $env:TODOGRAPH_TASK_WORKTREE -ProjectId ([guid]$env:TODOGRAPH_PROJECT_ID) -OwnerId ([guid]$env:TODOGRAPH_TASK_ID) -Component '{name}' -ProfileVersion $env:TODOGRAPH_APPLICATION_PROFILE_VERSION", [])).ToArray())
        { IndependentComponents = true, StartComponents = componentNames.Select(name => new ApplicationLaunchComponent(name, [])).ToArray(), Files = files.Select(pair => new ApplicationProfileFile(pair.Key, pair.Value)).ToArray() });
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IPluginProjectContext>(new Context(project.Id, repository)); builder.Services.AddSingleton<IPluginProjectSettings, Settings>();
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>();
        var handles = new List<IManagedApplicationProcess>(); var checks = new List<string>(); var timings = new Dictionary<string, long>();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        var manifestRoot = Path.Combine(repository, ".todograph/runtime/stands", owner.ToString("N"), "components");
        IManagedApplicationProcess? web = null; IManagedApplicationProcess? backend = null; IManagedApplicationProcess? nginx = null;
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Start UI without API/nginx. Real launcher/build/Node, not replacement script output.
            web = await Start("ExtranetWeb"); var firstWeb = await Ready("ExtranetWeb", web); var webPids = web.Read().ProcessIds;
            var webLinks = await Links(web); Check(webLinks.Length == 1 && webLinks[0] == $"http://localhost:{firstWeb.Port}", "Owned UI link is not the current localhost port");
            Check(await http.GetStringAsync("http://127.0.0.1:" + firstWeb.Port + "/index.html", token) == "owned-ui", "UI HTTP failed");
            var watch = Stopwatch.StartNew(); backend = await Start("ExtranetApi"); var firstApi = await Ready("ExtranetApi", backend); timings["fixtureApiColdMs"] = watch.ElapsedMilliseconds;
            Check(await http.GetStringAsync("http://127.0.0.1:" + firstApi.Port + "/health/readiness", token) == "owned-api", "API HTTP failed");
            var apiLinks = await Links(backend); Check(apiLinks.SequenceEqual(new[] { $"http://localhost:{firstApi.Port}", $"http://localhost:{firstApi.Port}/extranet/swagger/index.html" }), "API/Swagger URLs do not match the actual current port");
            Check(await http.GetStringAsync(apiLinks[1], token) == "fixture-swagger", "Emitted localhost Swagger link did not reach own fixture");
            Check(web.Read().ProcessIds.SequenceEqual(webPids), "API start changed UI Job members");
            checks.Add("actual project-provider/isolated host/engine/Windows Job/production runner and build; UI alone before API; private API artifacts and own HTTP; UI PID unchanged");
            using (var duplicate = await Start("ExtranetApi"))
            {
                await Until(() => Task.FromResult(duplicate.Read().Output.Any(line => line.Contains("component-failed", StringComparison.Ordinal))), "duplicate component did not refuse");
                duplicate.Stop(); Check(await http.GetStringAsync("http://127.0.0.1:" + firstApi.Port + "/health/readiness", token) == "owned-api", "duplicate affected original API");
                handles.Remove(duplicate);
            }
            var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(worktree.ToLowerInvariant())));
            var fencePath = Path.Combine(repository, ".todograph/launch/worktree-leases", key + ".lock");
            try { using var forbidden = File.Open(fencePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); throw new Exception("legacy Exclusive acquired beneath components"); } catch (IOException) { }
            checks.Add("duplicate same-component Job refuses before overwriting manifest/build; shared independent lifetime lease denies legacy Exclusive");
            nginx = await Start("nginx");
            string? nginxDirectory = null; JsonElement nginxState = default;
            await Until(async () =>
            {
                var component = await Read("nginx"); if (component is null) return false;
                nginxDirectory = component.Value.GetProperty("runDirectory").GetString(); directories.Add(nginxDirectory!);
                var path = Path.Combine(nginxDirectory!, "nginx.json"); if (!File.Exists(path)) return false;
                var current = await ReadJson(path); if (current is null) return false; nginxState = current.Value;
                return nginxState.GetProperty("state").GetString() == "ready" && nginxState.GetProperty("routes").TryGetProperty("ExtranetApi", out _);
            }, "managed nginx did not adopt own component manifests");
            var container = nginxState.GetProperty("containerId").GetString(); var nginxPort = nginxState.GetProperty("port").GetInt32();
            Check((await Links(nginx)).Single() == $"http://travelline:{nginxPort}/secure/servicemanagement/", "nginx launch URL does not open ServiceManagement at the current verified Docker port");
            Check(await Fetch(nginxPort, "/secure/servicemanagement/") == "owned-ui", "Direct ServiceManagement link did not reach the owned UI");
            await Until(async () => await Fetch(nginxPort, "/secure/servicemanagement/extranet/ready") == "owned-api", "nginx API HTTP failed");
            var siblings = new List<(string Name, IManagedApplicationProcess Handle, int Port, int[] Pids)>();
            foreach (var name in new[] { "InternalApi", "PublicApi" })
            {
                var handle = await Start(name); var ready = await Ready(name, handle);
                siblings.Add((name, handle, ready.Port, handle.Read().ProcessIds));
            }
            var beforeBuild = componentNames.ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(manifestRoot, name + ".json")));
            var apiPids = backend.Read().ProcessIds; var nginxPids = nginx.Read().ProcessIds;
            using var nginxManifestBefore = JsonDocument.Parse(beforeBuild["nginx"]);
            using var nginxOwner = Process.GetProcessById(nginxManifestBefore.RootElement.GetProperty("owner").GetProperty("pid").GetInt32());
            _ = nginxOwner.Handle; // Pin the exact launcher generation, not a transient docker polling child.
            var buildCount = Path.Combine(worktree, "src/ExtranetWeb/build.count"); Check(File.ReadAllText(buildCount) == "1", "Cold UI did not build exactly once");
            await File.WriteAllTextAsync(Path.Combine(worktree, "src/ExtranetWeb/ClientApp/input.txt"), "owned-ui-rebuilt", token);
            var target = profile.Services.Single(item => item.Name == "ExtranetWeb");
            var actionRequest = new ApplicationServiceLaunchRequest(project.Id, owner, "TRAVELLINE-1 fixture", worktree, profile.Version, "ExtranetWeb", ".", target.ScriptPath!, [], ["ExtranetWeb"]) { ComponentName = "ExtranetWeb" };
            var operationId = Guid.NewGuid();
            var buildAction = await providers.StartActionAsync("service-management-launch", new(operationId, "rebuild-ui", "sm-ui-build-only-v1", actionRequest), token);
            handles.Add(buildAction);
            await Until(() => Task.FromResult(buildAction.Read().ProcessIds.Length == 0), "Package-owned UI rebuild did not finish", 60000);
            var buildResult = buildAction.Read(); await File.WriteAllLinesAsync(Path.Combine(output, "build-action.output.log"), buildResult.Output, token);
            Check(buildResult.ExitCode == 0, "Package-owned build-only action failed: " + string.Join("\n", buildResult.Output));
            Check(File.ReadAllText(buildCount) == "2" && !buildResult.Output.Any(line => line.Contains("ui-cached", StringComparison.Ordinal)), "Explicit rebuild used cache-hit instead of execution");
            buildAction.Dispose(); handles.Remove(buildAction);
            var afterBuildIds = new { web = web.Read().ProcessIds, api = backend.Read().ProcessIds, nginx = nginx.Read().ProcessIds };
            await File.WriteAllTextAsync(Path.Combine(output, "build-action-generations.json"), JsonSerializer.Serialize(new { before = new { web = webPids, api = apiPids, nginx = nginxPids }, after = afterBuildIds, nginxOwnerPid = nginxOwner.Id, nginxOwnerHasExited = nginxOwner.HasExited }, json), token);
            Check(afterBuildIds.web.SequenceEqual(webPids) && afterBuildIds.api.SequenceEqual(apiPids) && !nginxOwner.HasExited && afterBuildIds.nginx.Contains(nginxOwner.Id), "Build action changed live component generation");
            foreach (var sibling in siblings)
            {
                Check(sibling.Handle.Read().ProcessIds.SequenceEqual(sibling.Pids), "Build action changed sibling API PIDs");
                Check(await http.GetStringAsync("http://127.0.0.1:" + sibling.Port + "/health/readiness", token) == "owned-" + sibling.Name, "Build action broke sibling HTTP");
            }
            foreach (var name in componentNames) Check(beforeBuild[name].SequenceEqual(File.ReadAllBytes(Path.Combine(manifestRoot, name + ".json"))), "Build action rewrote live component manifest");
            Check((await ReadJson(Path.Combine(nginxDirectory!, "nginx.json")))!.Value.GetProperty("containerId").GetString() == container, "Build action replaced nginx container");
            Check(await Fetch(nginxPort, "/secure/servicemanagement/index.html") == "owned-ui-rebuilt" && await Fetch(nginxPort, "/secure/servicemanagement/extranet/ready") == "owned-api", "Build action broke live nginx routes or did not publish changed UI");
            checks.Add("actual package-owned StartActionAsync/Run-UIBuild/forced npm build executes despite valid UI cache; all five managed generations, ports, manifests and Docker container preserved; live API/UI/nginx HTTP remains available");
            backend.Stop(); backend.Dispose(); handles.Remove(backend); backend = null;
            await Until(async () => { try { return (await http.GetAsync($"http://127.0.0.1:{nginxPort}/secure/servicemanagement/extranet/ready", token)).StatusCode == HttpStatusCode.ServiceUnavailable; } catch (HttpRequestException) { return false; } }, "stopped managed API not removed from nginx");
            Check(await Fetch(nginxPort, "/secure/servicemanagement/index.html") == "owned-ui-rebuilt", "API Stop broke UI route");
            watch.Restart(); backend = await Start("ExtranetApi"); var nextApi = await Ready("ExtranetApi", backend); timings["fixtureApiWarmMs"] = watch.ElapsedMilliseconds;
            Check((await Links(backend))[1] == $"http://localhost:{nextApi.Port}/extranet/swagger/index.html", "Restart retained an old generation's launch port");
            await Until(async () => await Fetch(nginxPort, "/secure/servicemanagement/extranet/ready") == "owned-api", "new managed API not routed");
            Check(web.Read().ProcessIds.SequenceEqual(webPids), "API restart changed UI Job");
            var after = (await ReadJson(Path.Combine(nginxDirectory!, "nginx.json")))!.Value;
            Check(after.GetProperty("containerId").GetString() == container, "API restart replaced nginx container");
            web.Stop(); web.Dispose(); handles.Remove(web); web = null;
            watch.Restart(); web = await Start("ExtranetWeb"); await Ready("ExtranetWeb", web); timings["fixtureUiWarmAfterRebuildMs"] = watch.ElapsedMilliseconds;
            Check(web.Read().Output.Any(line => line.Contains("ui-cached", StringComparison.Ordinal)), "warm UI did not reuse verified build");
            Check(File.ReadAllText(buildCount) == "2", "Start repeated npm build after a successful explicit rebuild of changed UI");
            Check(await http.GetStringAsync("http://127.0.0.1:" + (await Ready("ExtranetWeb", web)).Port + "/index.html", token) == "owned-ui-rebuilt", "Warm Start returned stale UI");
            Check(await http.GetStringAsync("http://127.0.0.1:" + nextApi.Port + "/health/readiness", token) == "owned-api", "UI restart broke API");
            checks.Add("managed nginx consumes real schema2 manifests; exact Job Stop gives 503 without changing sibling UI; fresh API generation adopted without replacing nginx; UI warm restart uses verified cache");
            watch.Restart(); nginx.Stop(); timings["confirmedNginxStopMs"] = watch.ElapsedMilliseconds;
            Check(string.IsNullOrWhiteSpace(await Command(output, "docker.exe", ["ps", "-aq", "--filter", "id=" + container])), "Stop acknowledged before exact nginx container removal");
            nginx.Dispose(); handles.Remove(nginx); nginx = null;
            Check(await http.GetStringAsync("http://127.0.0.1:" + nextApi.Port + "/health/readiness", token) == "owned-api", "nginx Stop affected API");
            checks.Add("managed nginx Stop waits for exact helper cleanup before closing its Job; container is removed while API remains live; abrupt-owner watchdog separately proven in042");
            var nginxService = profile.Services.Single(item => item.Name == "nginx");
            var nginxRecovery = new ApplicationServiceLaunchRequest(project.Id, owner, "TRAVELLINE-1 fixture", worktree, profile.Version, "nginx", ".", nginxService.ScriptPath!, [], ["nginx"]) { ComponentName = "nginx" };
            var clearedNginx = await providers.CheckRecoveryAsync("service-management-launch", nginxRecovery, token);
            Check(clearedNginx.CanClose, "Dead nginx recovery was blocked by live sibling component leases: " + clearedNginx.Summary);
            using (var busyLease = File.Open(Path.Combine(repository, ".todograph/launch/worktree-leases", key + ".nginx.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(!(await providers.CheckRecoveryAsync("service-management-launch", nginxRecovery, token)).CanClose, "Recovery ignored the original component lease");
            Check(await http.GetStringAsync("http://127.0.0.1:" + nextApi.Port + "/health/readiness", token) == "owned-api", "Nginx recovery checker touched live API");
            await File.WriteAllTextAsync(Path.Combine(output, "nginx-recovery-live-siblings.json"), JsonSerializer.Serialize(clearedNginx, json), token);
            checks.Add("actual project checker confirms dead nginx with live API/UI siblings, refuses held exact component lease, never stops/restarts siblings");
            var webService = profile.Services.Single(item => item.Name == "ExtranetWeb");
            var recoveryRequest = new ApplicationServiceLaunchRequest(project.Id, owner, "TRAVELLINE-1 fixture", worktree, profile.Version, "ExtranetWeb", ".", webService.ScriptPath!, [], ["ExtranetWeb"]) { ComponentName = "ExtranetWeb" };
            Check(!(await providers.CheckRecoveryAsync("service-management-launch", recoveryRequest, token)).CanClose, "Project recovery accepted a live recorded process generation");
            web.Stop(); backend.Stop();
            foreach (var sibling in siblings) { sibling.Handle.Stop(); sibling.Handle.Dispose(); handles.Remove(sibling.Handle); }
            await Until(() => Task.FromResult(web.Read().ProcessIds.Length == 0 && backend.Read().ProcessIds.Length == 0), "Own Jobs did not stop");
            await File.WriteAllLinesAsync(Path.Combine(output, "web.output.log"), web.Read().Output, token);
            await File.WriteAllLinesAsync(Path.Combine(output, "api.output.log"), backend.Read().Output, token);
            web.Dispose(); handles.Remove(web); web = null; backend.Dispose(); handles.Remove(backend); backend = null;
            var recoveryObservations = new List<ApplicationLaunchRecoveryCheck>();
            ApplicationLaunchRecoveryCheck? cleared = null;
            await Until(async () =>
            {
                cleared = await providers.CheckRecoveryAsync("service-management-launch", recoveryRequest, token); recoveryObservations.Add(cleared);
                await File.WriteAllTextAsync(Path.Combine(output, "recovery-observations.json"), JsonSerializer.Serialize(recoveryObservations, json), token);
                return cleared.CanClose;
            }, "Project recovery remained unconfirmed after exact Jobs Stop", 10000);
            await File.WriteAllTextAsync(Path.Combine(output, "recovery-check.json"), JsonSerializer.Serialize(cleared, json), token);
            Check(cleared!.CanClose && cleared.Fingerprint.Length == 64, "Project recovery did not verify dead own generations/free fence/no container: " + cleared.Summary);
            checks.Add("actual project recovery checker via guarded isolated export refuses live process generation, then verifies old manifest/free lease/no owner containers after exact Jobs Stop; check itself never starts/stops an application");
            var cancelledNginx = await Start("nginx");
            watch.Restart(); cancelledNginx.Stop(); timings["earlyNginxStopMs"] = watch.ElapsedMilliseconds;
            Check(string.IsNullOrWhiteSpace(await Command(output, "docker.exe", ["ps", "-aq", "--filter", "label=sm.todograph.project=" + project.Id])), "Early nginx Stop left a container");
            var cancelledState = (await Read("nginx"))!.Value;
            Check(cancelledState.GetProperty("runId").GetString() != nginxState.GetProperty("runId").GetString(), "Early Stop accepted the previous generation's stale manifest");
            directories.Add(cancelledState.GetProperty("runDirectory").GetString()!);
            await File.WriteAllLinesAsync(Path.Combine(output, "cancelled-nginx.output.log"), cancelledNginx.Read().Output, token);
            cancelledNginx.Dispose(); handles.Remove(cancelledNginx);
            checks.Add("immediate Stop of replacement nginx binds new PID/creation/executable rather than accepting old confirmed manifest; returns only after no container remains");
            checks.Add("production runner publishes actual-port localhost/UI/API/Swagger links only after checks; nginx advertises travelline:<owned-port>/secure/servicemanagement/ and direct HTTP reaches owned UI; restarted API emits its new port; own localhost Swagger HTTP confirmed");
            // The optimization may combine restore/build, never bypass the locked dependency graph.
            var lockProbeProject = Path.Combine(worktree, "src/Api/ServiceManagement.ExtranetApi/ServiceManagement.ExtranetApi.csproj");
            var lockProbeSource = await File.ReadAllTextAsync(lockProbeProject, token);
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(lockProbeProject)!, "packages.lock.json"), """{"version":1,"dependencies":{"net10.0":{}}}""", token);
            await File.WriteAllTextAsync(lockProbeProject, lockProbeSource.Replace("</Project>", "<ItemGroup><PackageReference Include=\"Fixture.LockProbe\" Version=\"1.0.0\" /></ItemGroup></Project>", StringComparison.Ordinal), token);
            var lockProbe = await Start("ExtranetApi");
            await Until(() => Task.FromResult(lockProbe.Read().Output.Any(line => line.Contains("component-failed", StringComparison.Ordinal))), "Changed NuGet graph was not refused before application Start", 45000);
            var refusedManifest = (await Read("ExtranetApi"))!.Value; var refusedDirectory = refusedManifest.GetProperty("runDirectory").GetString()!; directories.Add(refusedDirectory);
            var buildText = await File.ReadAllTextAsync(Path.Combine(refusedDirectory, "ExtranetApi-build.stdout.log"), token);
            Check(buildText.Contains("NU1004", StringComparison.Ordinal), "Combined build did not report locked-graph mismatch NU1004");
            Check(refusedManifest.GetProperty("listener").ValueKind == JsonValueKind.Null, "Application listener started despite failed locked restore");
            await File.WriteAllLinesAsync(Path.Combine(output, "lock-probe.output.log"), lockProbe.Read().Output, token);
            lockProbe.Stop(); lockProbe.Dispose(); handles.Remove(lockProbe);
            checks.Add("one dotnet implicit locked restore/incremental build; owned fixture dependency change refuses NU1004 before application listener startup, no unchecked cached binary fallback");
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualProductionRunner = true, realServiceManagementStarted = false, installed = false, checks, timings }, json), token);
            Console.WriteLine("PASS managed independent launcher pipeline: " + output);
        }
        finally
        {
            foreach (var handle in handles)
            {
                await File.WriteAllLinesAsync(Path.Combine(output, handle.Read().InstanceId + ".output.log"), handle.Read().Output);
                try { handle.Stop(); }
                catch (Exception error) { await File.AppendAllTextAsync(Path.Combine(output, "cleanup-errors.log"), error.GetType().FullName + "\n"); }
                finally { try { handle.Dispose(); } catch (Exception error) { await File.AppendAllTextAsync(Path.Combine(output, "cleanup-errors.log"), error.GetType().FullName + "\n"); } }
            }
            await app.StopAsync(CancellationToken.None);
            foreach (var directory in directories) if (Directory.Exists(directory)) Copy(directory, Path.Combine(output, "runs", Path.GetFileName(directory)));
            await File.WriteAllTextAsync(Path.Combine(output, "cleanup.json"), await Command(output, "docker.exe", ["ps", "-aq", "--filter", "label=sm.todograph.project=" + project.Id]));
        }
        async Task<IManagedApplicationProcess> Start(string component)
        {
            var service = profile.Services.Single(item => item.Name == component);
            var handle = await providers.StartAsync("service-management-launch", new(project.Id, owner, "TRAVELLINE-1 fixture", worktree, profile.Version, component, ".", service.ScriptPath!, [], [component]) { ComponentName = component }, token);
            handles.Add(handle); return handle;
        }
        async Task<JsonElement?> Read(string name)
        {
            var path = Path.Combine(manifestRoot, name + ".json"); if (!File.Exists(path)) return null;
            return await ReadJson(path);
        }
        async Task<(int Port, string Run)> Ready(string name, IManagedApplicationProcess handle)
        {
            JsonElement? state = null;
            await Until(async () =>
            {
                state = await Read(name);
                if (state is not null) directories.Add(state.Value.GetProperty("runDirectory").GetString()!);
                if (handle.Read().Output.Any(line => line.Contains("component-failed", StringComparison.Ordinal))) throw new Exception(string.Join("\n", handle.Read().Output));
                return state is not null && handle.Read().ProcessIds.Contains(state.Value.GetProperty("owner").GetProperty("pid").GetInt32()) &&
                    state.Value.GetProperty("state").GetString() == "ready" && state.Value.GetProperty("probe").ValueKind != JsonValueKind.Null;
            }, "component readiness timed out: " + name, 150000);
            return (state!.Value.GetProperty("listener").GetProperty("port").GetInt32(), state.Value.GetProperty("runId").GetString()!);
        }
        async Task<string?> Fetch(int port, string path) { try { return await http.GetStringAsync($"http://127.0.0.1:{port}{path}", token); } catch (HttpRequestException) { return null; } }
        async Task<string[]> Links(IManagedApplicationProcess handle)
        {
            const string prefix = "TG_APPLICATION_LINKS="; string? line = null;
            await Until(() => { line = handle.Read().Output.LastOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal)); return Task.FromResult(line is not null); }, "Owned launch link was not published");
            using var value = JsonDocument.Parse(line![prefix.Length..]); return value.RootElement.GetProperty("links").EnumerateArray().Select(item => item.GetProperty("url").GetString()!).ToArray();
        }
        async Task<JsonElement?> ReadJson(string path)
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var value = await JsonDocument.ParseAsync(stream, cancellationToken: token); return value.RootElement.Clone();
            }
            catch (IOException error) when ((error.HResult & 65535) is 2 or 3 or 32 or 33) { return null; }
        }
        async Task Until(Func<Task<bool>> condition, string message, int timeout = 30000)
        { var watch = Stopwatch.StartNew(); while (!await condition()) { if (watch.ElapsedMilliseconds > timeout) throw new Exception(message); await Task.Delay(100, token); } }
        async Task Git(string directory, params string[] values) => _ = await Command(directory, "git.exe", values);
        async Task<string> Command(string directory, string executable, string[] values)
        {
            var info = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var value in values) info.ArgumentList.Add(value);
            using var process = Process.Start(info)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); var text = await stdout; Check(process.ExitCode == 0, await stderr); return text;
        }
    }
    private static void Copy(string source, string target)
    { foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) { var path = Path.Combine(target, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.Copy(file, path); } }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Context(Guid project, string repository) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid id, CancellationToken token) => Task.FromResult(id == project ? repository : throw new KeyNotFoundException());
        public Task DemandIdleAsync(Guid id, string directory, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Settings : IPluginProjectSettings
    {
        public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task SetEnabledAsync(Guid id, string plugin, bool enabled, CancellationToken token) => throw new NotSupportedException();
    }
}
