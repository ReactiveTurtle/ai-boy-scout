using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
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

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This native provider contract proof requires Windows Jobs.");
if (args is ["--observations", var observationEngine, var observationProvider]) { await ObservationChecks.RunAsync(observationEngine, observationProvider); return; }
if (args is ["--standalone-observations", var standaloneProvider]) { await ObservationChecks.RunAsync(null, standaloneProvider); return; }
if (args is ["--observation-admission", var admissionProvider]) { await ObservationAdmissionChecks.RunAsync(admissionProvider); return; }
if (args is ["--independent-commands", var commandProvider, var commandCaller, var controlExecutable, var commandEvidence, var launcherDirectory])
{ await IndependentCommandChecks.RunAsync(commandProvider, commandCaller, controlExecutable, commandEvidence, launcherDirectory); return; }
if (args is ["--independent-command-host", var commandHost]) { await IndependentCommandChecks.ServeAsync(commandHost); return; }
if (args is ["--nginx-owner-discovery"]) { NginxOwnerImageChecks.Discover(); return; }
if (args is ["--nginx-owner-image", var imageProvider]) { NginxOwnerImageChecks.Discover(imageProvider); return; }
if (args is ["--component-runner", var enginePackage, var providerPackage]) { await IndependentRunnerChecks.RunAsync(enginePackage, providerPackage); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
var engineSource = "artifacts/application-launch-package";
var packageArgs = args;
if (args.Length >= 2 && args[^2] == "--engine-package") { engineSource = args[^1]; packageArgs = args[..^2]; }
var externalPackage = packageArgs.Length == 2;
Check(packageArgs.Length is 0 or 2, "Pass provider package + scenario (or neither), optionally followed by --engine-package <prepared-engine>.");
var scenario = externalPackage
    ? JsonSerializer.Deserialize<LaunchProviderScenario>(await File.ReadAllTextAsync(packageArgs[1], token), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new Exception("Empty provider scenario")
    : new LaunchProviderScenario("launch-contract-proof", [new("Api", []), new("Web", ["Api"])], ["web", "api"], ["Api", "Web"], [], [], []);
var providerSource = externalPackage ? packageArgs[0] : "artifacts/launch-provider-contract-package";
using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(providerSource, "plugin.json"), token));
Check(manifest.RootElement.GetProperty("id").GetString() == scenario.PluginId, "Package/scenario ID mismatch");
var providerAssembly = manifest.RootElement.GetProperty("assembly").GetString()!;
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-provider-contract", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
foreach (var (source, id) in new[] { (engineSource, "application-launch"), (providerSource, scenario.PluginId) })
{
    var destination = Path.Combine(packages, id); Directory.CreateDirectory(destination);
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
    { var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
}
using (var stream = File.OpenRead(Path.Combine(packages, scenario.PluginId, providerAssembly)))
using (var pe = new PEReader(stream))
{
    var reader = pe.GetMetadataReader(); var references = reader.AssemblyReferences.Select(item => reader.GetString(reader.GetAssemblyReference(item).Name));
    Check(!references.Any(name => name.StartsWith("TodoGraph", StringComparison.Ordinal) || name is "GitWorkspaces" or "SessionManagement" or "ApplicationLaunch.Plugin"), "Provider DLL references peer implementations");
}
var repository = Path.Combine(output, "repository"); var worktree = Path.Combine(output, "linked worktree");
Directory.CreateDirectory(repository); await Git(repository, "init", "--initial-branch=main");
await Git(repository, "config", "user.name", "Provider contract fixture"); await Git(repository, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "initial.txt"), "Owned fixture", token); await Git(repository, "add", "."); await Git(repository, "commit", "-m", "fixture");
await Git(repository, "worktree", "add", "--detach", worktree);
foreach (var directory in scenario.RejectedDirectories) Directory.CreateDirectory(Path.Combine(worktree, directory));
var project = Project.Create("Контрактный проект", repository); var task = project.CreateTask("TRAVELLINE-1 Проверка проектного контракта", []); task.SetWorktree(worktree, "fixture/task");
var foreign = Project.Create("Чужой проект", worktree); var foreignTask = foreign.CreateTask("Чужая задача", []);
await File.WriteAllTextAsync(Path.Combine(packages, scenario.PluginId, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project.Id }), token);
var port = FreePort();
var profiles = new ApplicationProfileStore(Path.Combine(output, "legacy-profiles"));
profiles.Write(project, new ApplicationProfile([
    new("coordinator-proof", ".", "$owner = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $PID); $env:FIXTURE_OWNER = (@{pid=[int]$owner.ProcessId;createdAt=$owner.CreationDate.ToUniversalTime().ToString('o');executable=$owner.ExecutablePath} | ConvertTo-Json -Compress); & node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port])])
{
    StartComponents = scenario.Components,
    Files = [new("server.mjs", """
        import http from 'node:http';
        import fs from 'node:fs';
        import path from 'node:path';
        import { randomBytes } from 'node:crypto';
        console.log('context:' + JSON.stringify({ cwd: process.cwd(), project: process.env.TODOGRAPH_PROJECT_ID,
          owner: process.env.TODOGRAPH_TASK_ID, worktree: process.env.TODOGRAPH_TASK_WORKTREE,
          title: process.env.TODOGRAPH_TASK_TITLE, components: JSON.parse(process.env.TODOGRAPH_APPLICATION_COMPONENTS),
          component: process.env.TODOGRAPH_APPLICATION_COMPONENT, mode: process.env.TODOGRAPH_APPLICATION_COMPONENT_MODE,
          profileVersion: process.env.TODOGRAPH_APPLICATION_PROFILE_VERSION }));
        // SDK/protocol fixture only: no Docker/container exists in this test.
        // A real nginx lifecycle is checked by --component-runner, not this Node substitute.
        if (process.env.TODOGRAPH_APPLICATION_COMPONENT === 'nginx') {
          const runId = randomBytes(6).toString('hex'), owner = process.env.TODOGRAPH_TASK_ID;
          const directory = path.join(process.env.LOCALAPPDATA, 'Temp/opencode', `sm-component-${owner.replaceAll('-', '')}-nginx-${runId}`);
          const root = path.join(process.env.TODOGRAPH_APPLICATION_REPOSITORY, '.todograph/runtime/stands', owner.replaceAll('-', ''), 'components');
          fs.mkdirSync(directory, {recursive:true}); fs.mkdirSync(root, {recursive:true});
          const state = {schemaVersion:2, component:'nginx', projectId:process.env.TODOGRAPH_PROJECT_ID, ownerId:owner,
            worktree:process.env.TODOGRAPH_TASK_WORKTREE, profileVersion:process.env.TODOGRAPH_APPLICATION_PROFILE_VERSION,
            runId, runDirectory:directory, owner:JSON.parse(process.env.FIXTURE_OWNER), state:'ready', cleanup:'pending'};
          const file = path.join(directory, 'nginx.json');
          fs.writeFileSync(file, JSON.stringify(state)); fs.writeFileSync(path.join(root,'nginx.json'), JSON.stringify(state));
          setInterval(() => {
            if (fs.existsSync(path.join(directory, `nginx.${runId}.stop`))) {
              fs.writeFileSync(file+'.next', JSON.stringify({...state,state:'stopped',cleanup:'not-created'})); fs.renameSync(file+'.next',file); process.exit(0);
            }
          }, 50);
        }
        http.createServer((req, res) => { res.writeHead(204); res.end(); }).listen(__FIXTURE_PORT__, '127.0.0.1');
        """.Replace("__FIXTURE_PORT__", port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))],
});
var profile = profiles.Read(project); var before = Fingerprint();
var selection = scenario.InitialComponents.ToArray();
var requests = ApplicationLaunchProviderRequests.Capture(project, task, worktree, profile, selection, profile.Version);
Check(requests.Count == 1, "Coordinator profile produced extra services");
// A supported multi-service legacy profile is separate from the single-coordinator manual-composition profile.
var multiRoot = Path.Combine(output, "multi-service-project"); var multiWorktree = Path.Combine(multiRoot, "worktree");
Directory.CreateDirectory(Path.Combine(multiWorktree, "secondary"));
var multiProject = Project.Create("Многосервисный legacy-профиль", multiRoot); var multiTask = multiProject.CreateTask("Multi-service fixture", []);
multiTask.SetWorktree(multiWorktree, "fixture/multi");
profiles.Write(multiProject, new ApplicationProfile([new("first", ".", "Write-Output 'first'", []), new("second", "secondary", "Write-Output 'second'", [])]));
var multiRequests = ApplicationLaunchProviderRequests.Capture(multiProject, multiTask, multiWorktree, profiles.Read(multiProject));
Check(multiRequests.Count == 2 && multiRequests[1].Directory == "secondary" && multiRequests[1].Ports.Count == 0 && multiRequests.All(item => item.SelectedComponents is null), "Legacy multi-service snapshot lost service/context semantics");
var request = requests[0];
var capturedComponents = request.SelectedComponents ?? throw new Exception("Composition snapshot missing");
Check(request.ProfileVersion == profile.Version && request.ScriptPath == profile.Services[0].ScriptPath && request.ServiceName == "coordinator-proof", "Saved profile origin lost");
Check(capturedComponents.SequenceEqual(scenario.ExpectedComponents), "Composition is not canonical");
selection[0] = "forged"; profile.Services[0].Ports[0] = FreePort();
Check(request.Ports.Single() == port && capturedComponents.SequenceEqual(scenario.ExpectedComponents), "Mutable caller arrays changed the captured request");
try { ((IList<int>)request.Ports)[0] = 1; throw new Exception("Ports snapshot is mutable"); } catch (NotSupportedException) { }
try { ((IList<string>)capturedComponents)[0] = "forged"; throw new Exception("Composition snapshot is mutable"); } catch (NotSupportedException) { }
profile = profiles.Read(project);
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, foreignTask, worktree, profile, scenario.ExpectedComponents), "foreign task");
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, repository, profile, scenario.ExpectedComponents), "main checkout");
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, ".", profile, scenario.ExpectedComponents), "relative worktree");
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, worktree, profile, [scenario.ExpectedComponents.Last()]), "missing dependency");
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, worktree, profile, scenario.ExpectedComponents, "stale"), "stale profile");
task.Archive(); Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, worktree, profile, scenario.ExpectedComponents), "archived task"); task.RestoreFromArchive();
Refuses(() => ApplicationLaunchProviderRequests.Capture(project, task, worktree, profile with { Services = [profile.Services[0] with { ScriptPath = null }] }, scenario.ExpectedComponents), "unsaved script");
var settings = new Settings();
await using (var app = Build())
{
    await app.StartAsync(token);
    var provider = app.Services.GetServices<IApplicationLaunchProvider>().Single(); Check(provider.PluginId == scenario.PluginId, "DLL capability not registered under the shared SDK identity");
    var invalid = request with { ProjectId = foreign.Id, OwnerId = foreignTask.Id };
    await RefusesAsync(() => provider.StartAsync(invalid, token), "foreign provider scope");
    settings.Disabled.Add(provider.PluginId); await RefusesAsync(() => provider.StartAsync(request, token), "project-disabled provider"); settings.Disabled.Clear();
    settings.Disabled.Add("application-launch"); await RefusesAsync(() => provider.StartAsync(request, token), "disabled engine dependency"); settings.Disabled.Clear();
    foreach (var components in scenario.RejectedSelections)
        await RefusesAsync(() => provider.StartAsync(request with { SelectedComponents = components }, token), "project selection: " + JsonSerializer.Serialize(components));
    foreach (var directory in scenario.RejectedDirectories)
        await RefusesAsync(() => provider.StartAsync(request with { Directory = directory }, token), "project directory: " + directory);
    if (scenario.RejectMainCheckout)
        await RefusesAsync(() => provider.StartAsync(request with { WorktreePath = repository }, token), "project main checkout policy");
    await Native(provider, request, scenario.ExpectedComponents);
    foreach (var accepted in scenario.AcceptedSelections)
        await Native(provider, request with { SelectedComponents = accepted.Requested }, accepted.Expected);
    var dispatch = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check((await dispatch.ReadAsync(project.Id, token)) is [{ Enabled: true }] capabilities && capabilities[0].PluginId == scenario.PluginId,
        "Host did not expose exactly the actual project provider");
    Check((await dispatch.ReadAsync(foreign.Id, token)).Count == 0, "Host exposed another project's provider");
    await RefusesAsync(() => dispatch.StartAsync(scenario.PluginId, invalid, token), "host foreign ownership guard");
    foreach (var disabled in new[] { scenario.PluginId, "application-launch" })
    {
        settings.Disabled.Add(disabled);
        Check(!(await dispatch.ReadAsync(project.Id, token)).Single().Enabled, "Host ignored effective disable");
        await RefusesAsync(() => dispatch.StartAsync(scenario.PluginId, request, token), "host disabled: " + disabled);
        settings.Disabled.Clear();
    }
    var guarded = new GuardedProvider(dispatch, scenario.PluginId);
    foreach (var components in scenario.RejectedSelections)
        await RefusesAsync(() => guarded.StartAsync(request with { SelectedComponents = components }, token), "guarded project selection");
    await Native(guarded, request, scenario.ExpectedComponents, disableBeforeStop: true);
    foreach (var accepted in scenario.AcceptedSelections)
        await Native(guarded, request with { SelectedComponents = accepted.Requested }, accepted.Expected);
    if (scenario.IndependentComponents is { Length: > 0 } independent)
    {
        Check((await dispatch.ReadAsync(project.Id, token)).Single().SupportsIndependentComponents, "Project provider did not opt in to components");
        foreach (var component in independent)
        {
            var exact = request with { ServiceName = component, ComponentName = component, SelectedComponents = [component] };
            await RefusesAsync(() => guarded.StartAsync(exact with { ServiceName = "mismatch" }, token), "independent service identity");
            await RefusesAsync(() => guarded.StartAsync(exact with { SelectedComponents = [component, component] }, token), "independent duplicate selection");
            await Native(guarded, exact, [component]);
        }
        await RefusesAsync(() => guarded.StartAsync(request with { ServiceName = "Unknown", ComponentName = "Unknown", SelectedComponents = ["Unknown"] }, token), "unknown independent project component");
    }
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    if (runtime.Read(scenario.PluginId) is not null && runtime.Read("application-launch") is not null)
    {
        var engineVersion = runtime.Read("application-launch")!.Version;
        var providerVersion = runtime.Read(scenario.PluginId)!.Version;
        for (var round = 1; round <= 6; round++)
        {
            foreach (var id in new[] { scenario.PluginId, "application-launch" })
            {
                var path = Path.Combine(packages, id, "plugin.json"); var value = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!.AsObject();
                var current = id == scenario.PluginId ? providerVersion : engineVersion; var version = Version.Parse(current);
                var next = new Version(version.Major, version.Minor + 1, 0).ToString();
                var status = await runtime.ReloadAsync(id, current, _ => { value["version"] = next; File.WriteAllText(path, value.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                Check(status.RetiredGenerations == round, "Actual provider/engine did not collect six generations: " + id);
                if (id == scenario.PluginId) providerVersion = next; else engineVersion = next;
            }
            await Native(guarded, request, scenario.ExpectedComponents);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "isolated-reload.json"), JsonSerializer.Serialize(new { passed = true, engineCollections = 6, providerCollections = 6, realOwnedHttpEachReload = true }), token);
    }
    await app.StopAsync(token);
}
await Until(() => PortFree(port));
await File.WriteAllTextAsync(Path.Combine(packages, "application-launch", "disabled"), "Owned fixture", token);
await using (var app = Build())
{
    Check(!app.Services.GetServices<IApplicationLaunchProvider>().Any(), "Missing engine dependency left provider registered after restart");
    var dispatch = app.Services.GetRequiredService<IApplicationLaunchProviders>();
    Check((await dispatch.ReadAsync(project.Id, token)).Count == 0, "Offline provider exposed by host");
    await RefusesAsync(() => dispatch.StartAsync(scenario.PluginId, request, token), "host dependency missing after restart");
}
Check(before == Fingerprint() && profiles.Read(project).Version == request.ProfileVersion, "Capture/provider modified the saved profile or scripts");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, sharedSdkIdentity = true,
    savedProfileUnchanged = true, immutableSnapshot = true, realGitWorktree = true, twoPublishedDlls = true, nativeProcessAndOwnedHttp = true,
    runtimeSwitched = false, guardedHostDispatch = true, providerId = scenario.PluginId, externalProjectPackage = externalPackage,
    acceptedSelections = scenario.AcceptedSelections.Length + 1, rejectedSelections = scenario.RejectedSelections.Length,
    realProjectApplicationStarted = false, productionPackagesInstalled = false }), token);
Console.WriteLine("PASS project launch provider SDK/native contract: " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IPluginProjectContext>(new Projects(project.Id, repository)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins")); var app = builder.Build(); catalog.Map(app); return app;
}
async Task Native(IApplicationLaunchProvider provider, ApplicationServiceLaunchRequest candidate, string[] expectedComponents, bool disableBeforeStop = false)
{
    using (var process = await provider.StartAsync(candidate, token))
    {
        await Until(() => process.Read().Output.Any(line => line.StartsWith("context:", StringComparison.Ordinal)) && process.Read().Ports.Any(item => item.State == "Owned"));
        var state = process.Read(); Check(state.ProjectId == project.Id && state.OwnerId == task.Id && state.WorktreePath == worktree, "Wrong process identity");
        var line = state.Output.Single(item => item.StartsWith("context:", StringComparison.Ordinal)); using var context = JsonDocument.Parse(line[8..]); var value = context.RootElement;
        Check(value.GetProperty("cwd").GetString() == worktree && value.GetProperty("worktree").GetString() == worktree, "Process ran outside exact worktree");
        Check(value.GetProperty("project").GetString() == project.Id.ToString() && value.GetProperty("owner").GetString() == task.Id.ToString(), "Host IDs did not reach the process");
        Check(value.GetProperty("title").GetString() == candidate.OwnerLabel && value.GetProperty("components").EnumerateArray().Select(item => item.GetString()).SequenceEqual(expectedComponents), "Title/composition did not reach the process");
        if (candidate.ComponentName is { } component)
            Check(value.GetProperty("component").GetString() == component && value.GetProperty("mode").GetString() == "independent-v1" &&
                value.GetProperty("profileVersion").GetString() == candidate.ProfileVersion, "Independent component/profile context did not reach the owned script");
        Check((await process.CheckHttpAsync(new(port, "/ready", 204, 2), token)).State == "Passed", "Returned common handle has no owned readiness capability");
        if (disableBeforeStop) settings.Disabled.Add(scenario.PluginId);
        process.Stop(); await Until(() => process.Read().ProcessIds.Length == 0);
    }
    await Until(() => PortFree(port));
    if (disableBeforeStop) settings.Disabled.Clear();
}
string Fingerprint() => Convert.ToHexString(SHA256.HashData(Directory.GetFiles(Path.Combine(repository, ".todograph", "launch"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).SelectMany(File.ReadAllBytes).ToArray()));
async Task Git(string directory, params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); await stdout; Check(process.ExitCode == 0, await stderr);
}
async Task Until(Func<bool> condition) { while (!condition()) await Task.Delay(30, token); }
static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
static bool PortFree(int port) { try { var listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return true; } catch (SocketException) { return false; } }
static void Refuses(Action action, string label) { try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException) { return; } throw new Exception("Accepted " + label); }
static async Task RefusesAsync(Func<Task<IManagedApplicationProcess>> action, string label) { try { using var process = await action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { return; } throw new Exception("Accepted " + label); }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed class Settings : IPluginProjectSettings
{
    internal HashSet<string> Disabled { get; } = [];
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled.ToHashSet());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { if (enabled) Disabled.Remove(pluginId); else Disabled.Add(pluginId); return Task.CompletedTask; }
}
sealed class Projects(Guid projectId, string repository) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => Task.FromResult(id == projectId ? repository : throw new KeyNotFoundException());
    public Task DemandIdleAsync(Guid id, string directory, CancellationToken token) => Task.CompletedTask;
}
sealed class GuardedProvider(IApplicationLaunchProviders dispatch, string pluginId) : IApplicationLaunchProvider
{
    public string PluginId => pluginId;
    public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => dispatch.StartAsync(PluginId, request, token);
}
