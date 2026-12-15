using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This native Job proof requires Windows.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "application-launch-plugin", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); var package = Path.Combine(packages, "application-launch"); Directory.CreateDirectory(package);
var packageSource = args is ["--package", var source] ? Path.GetFullPath(source) : args.Length == 0
    ? Path.GetFullPath("artifacts/application-launch-package") : throw new ArgumentException("Use --package <prepared-package> or no arguments.");
foreach (var file in Directory.GetFiles(packageSource, "*", SearchOption.AllDirectories))
{
    var target = Path.Combine(package, Path.GetRelativePath(packageSource, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
}
using (var dll = File.OpenRead(Path.Combine(package, "ApplicationLaunch.Plugin.dll")))
using (var pe = new PEReader(dll))
{
    var reader = pe.GetMetadataReader(); var references = reader.AssemblyReferences.Select(item => reader.GetString(reader.GetAssemblyReference(item).Name)).ToArray();
    Check(!references.Any(name => name is "TodoGraph.Module" or "TodoGraph.Domain" or "TodoGraph.Infrastructure" or "SessionManagement" or "GitWorkspaces"), "Package references a peer implementation");
}
var repository = Path.Combine(output, "repository"); var worktree = Path.Combine(output, "worktree"); var foreign = Path.Combine(output, "foreign");
foreach (var root in new[] { repository, foreign })
{
    Directory.CreateDirectory(root); await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Plugin fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
    await File.WriteAllTextAsync(Path.Combine(root, "initial.txt"), "Owned fixture", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "fixture");
}
await Git(repository, "worktree", "add", "--detach", worktree);
var projectId = Guid.NewGuid(); var foreignProjectId = Guid.NewGuid(); var ownerId = Guid.NewGuid();
await PackageScriptChecks.PrepareAsync(packages, projectId, token);
var settings = new Settings(); var context = new Projects(projectId, repository, foreignProjectId, foreign);
var scripts = Path.Combine(repository, ".todograph", "launch"); Directory.CreateDirectory(scripts);
var port = FreePort(); var foreignPort = FreePort();
var script = Path.Combine(scripts, "server.ps1");
await File.WriteAllTextAsync(script, "& node.exe (Join-Path $PSScriptRoot 'server.mjs')\n", token);
await File.WriteAllTextAsync(Path.Combine(scripts, "server.mjs"), """
    import http from 'node:http';
    import { spawn } from 'node:child_process';
    if (process.env.FIXTURE_MODE === 'fail') { console.error('owned-failure-proof'); process.exit(7); }
    if (process.env.FIXTURE_MODE === 'detach') {
      const child = spawn(process.execPath, [process.argv[1]], { detached: true, stdio: 'ignore', env: { ...process.env, FIXTURE_MODE: 'server' } });
      child.unref(); process.exit(0);
    }
    const server = http.createServer((request, response) => {
      if (request.url === '/redirect') { response.writeHead(302, { location: `http://127.0.0.1:${process.env.FIXTURE_FOREIGN_PORT}/foreign` }); return response.end(); }
      if (request.url === '/slow') { setTimeout(() => { response.writeHead(204); response.end(); }, 1800); return; }
      response.writeHead(204); response.end();
    });
    server.listen(Number(process.env.FIXTURE_PORT), '127.0.0.1', () => console.log(`owned:${process.env.TODOGRAPH_PROJECT_ID}:${process.env.TODOGRAPH_TASK_ID}:${process.env.TODOGRAPH_TASK_WORKTREE}`));
    """, token);
var foreignRequests = 0;
var foreignBuilder = WebApplication.CreateBuilder(); foreignBuilder.WebHost.UseUrls($"http://127.0.0.1:{foreignPort}"); foreignBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
await using var foreignHttp = foreignBuilder.Build(); foreignHttp.MapGet("/{**path}", () => { Interlocked.Increment(ref foreignRequests); return Results.NoContent(); });
await foreignHttp.StartAsync(token);
var environment = new Dictionary<string, string> { ["FIXTURE_PORT"] = port.ToString(), ["FIXTURE_FOREIGN_PORT"] = foreignPort.ToString(), ["TODOGRAPH_PROJECT_ID"] = "forged", ["TODOGRAPH_TASK_ID"] = "forged" };
var request = new ApplicationProcessRequest(projectId, ownerId, worktree, ".", ".todograph/launch/server.ps1", [port, foreignPort], environment);
var checks = new List<string>();
int? packageShutdownPort = null;
try
{
    await using (var app = Build())
    {
        await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        var engine = app.Services.GetRequiredService<IApplicationLaunchEngine>(); Check(engine.Supported, "Windows engine unavailable");
        Check((await http.GetAsync($"/api/plugins/application-launch/projects/{projectId}/capability", token)).IsSuccessStatusCode, "Capability not mapped by loaded DLL");
        await Refuses(() => engine.StartAsync(request with { WorktreePath = foreign }, token), "foreign worktree");
        await Refuses(() => engine.StartAsync(request with { Directory = ".." }, token), "outside directory");
        await Refuses(() => engine.StartAsync(request with { ScriptPath = "initial.txt" }, token), "non-launch script");
        await Refuses(() => engine.StartAsync(request with { Ports = [port, port] }, token), "duplicate ports");
        settings.Disabled.Add(projectId);
        await Refuses(() => engine.StartAsync(request, token), "disabled direct SDK");
        Check((await http.GetAsync($"/api/plugins/application-launch/projects/{projectId}/capability", token)).StatusCode == HttpStatusCode.Forbidden, "Disabled package API bypass");
        settings.Disabled.Clear();
        using (var process = await engine.StartAsync(request, token))
        {
            await Until(() => process.Read().Ports.Any(item => item.Port == port && item.State == "Owned"));
            var snapshot = process.Read(); Check(snapshot.ProjectId == projectId && snapshot.OwnerId == ownerId && snapshot.WorktreePath == worktree, "Wrong process ownership");
            Check(snapshot.Ports.Single(item => item.Port == foreignPort).State == "Occupied", "Foreign port claimed");
            await Until(() => process.Read().Output.Any(line => line.Contains($"owned:{projectId}:{ownerId}:{worktree}", StringComparison.Ordinal)));
            Check((await process.CheckHttpAsync(new(port, "/ready", 204, 2), token)).State == "Passed", "Owned HTTP failed");
            Check((await process.CheckHttpAsync(new(foreignPort, "/foreign", 204, 2), token)).State == "Unconfirmed", "Foreign HTTP was treated as owned");
            Check((await process.CheckHttpAsync(new(FreePort(), "/ready", 204, 2), token)).State == "Unavailable", "Undeclared port accepted");
            Check((await process.CheckHttpAsync(new(port, "/redirect", 204, 2), token)).StatusCode == 302, "Redirect followed");
            Check((await process.CheckHttpAsync(new(port, "/slow", 204, 1), token)).State == "TimedOut", "Probe timeout ignored");
            Check(foreignRequests == 0, "Foreign HTTP endpoint was reached");
            settings.Disabled.Add(projectId);
            await Refuses(() => engine.StartAsync(request, token), "disable after live instance");
            process.Stop(); await Until(() => process.Read().ProcessIds.Length == 0); Check(process.Read().State == "Stopped", "Owned stop failed");
            settings.Disabled.Clear();
        }
        checks.Add("published DLL/native process, exact context, owned ports/HTTP, redirect/timeout and disable/cleanup");
        using (var failed = await engine.StartAsync(request with { Environment = new Dictionary<string, string>(environment) { ["FIXTURE_MODE"] = "fail" } }, token))
        {
            // Shell exit can precede the Job removing its last process entry.
            // Compare the terminal state only after the whole owned Job is empty.
            await Until(() => failed.Read().ExitCode is not null && failed.Read().ProcessIds.Length == 0);
            var failedSnapshot = failed.Read(); Check(failedSnapshot.State == "Failed" && failedSnapshot.ExitCode == 7, "Nonzero exit lost: " + JsonSerializer.Serialize(failedSnapshot));
        }
        using (var detached = await engine.StartAsync(request with { Environment = new Dictionary<string, string>(environment) { ["FIXTURE_MODE"] = "detach" } }, token))
        {
            // Shell exit is observed independently of EOF: a live detached descendant can retain inherited pipe handles.
            await Until(() => detached.Read().ExitCode is not null);
            await Until(() => detached.Read().Ports.Any(item => item.Port == port && item.State == "Owned"));
            Check(detached.Read().ProcessIds.Length > 0 && detached.Read().ExitCode == 0, "Detached descendant lost after shell exit");
        }
        await Until(() => PortFree(port));
        checks.Add("nonzero exit, detached descendant Job ownership and dispose cleanup");
        packageShutdownPort = await PackageScriptChecks.RunAsync(engine, request, settings, packages, foreign, foreignProjectId, token);
        checks.Add("installed package script, exact cwd/env/exit, old-engine refusal, path/junction/project/worktree/disable/dependency denial, child Stop/Dispose");
        await app.StopAsync(token);
    }
    await PackageScriptChecks.DemandStoppedAsync(packageShutdownPort!.Value, token);
    checks.Add("package-owned child Job terminates on host disposal");
    await File.WriteAllTextAsync(Path.Combine(package, "disabled"), "Owned fixture", token);
    await using (var app = Build()) Check(app.Services.GetService<IApplicationLaunchEngine>() is null, "Globally disabled DLL still registers engine");
    File.Delete(Path.Combine(package, "disabled"));
    await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId }), token);
    await using (var app = Build())
    {
        await app.StartAsync(token);
        var engine = app.Services.GetRequiredService<IApplicationLaunchEngine>();
        await Refuses(() => engine.StartAsync(request with { ProjectId = foreignProjectId, WorktreePath = foreign }, token), "foreign project binding");
        await app.StopAsync(token);
    }
    checks.Add("restart/global disable and direct SDK project ownership guards");
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, foreignRequests, productionPluginInstalled = false }), token);
    Console.WriteLine("PASS common launch plugin: " + output);
}
finally { await foreignHttp.StopAsync(CancellationToken.None); }

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IPluginProjectContext>(context); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var plugins = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins")); var app = builder.Build(); plugins.Map(app); return app;
}
async Task Until(Func<bool> condition)
{
    while (!condition()) await Task.Delay(40, token); // Bounded native state observation, never readiness by elapsed time.
}
async Task Refuses(Func<Task<IManagedApplicationProcess>> action, string label)
{
    try { using var unexpected = await action(); throw new Exception("Accepted " + label); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
}
static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
static bool PortFree(int port) { try { var listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return true; } catch (SocketException) { return false; } }
async Task Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); await stdout; Check(process.ExitCode == 0, await stderr);
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }

sealed class Settings : IPluginProjectSettings
{
    internal HashSet<Guid> Disabled { get; } = [];
    internal HashSet<string> DisabledPackages { get; } = [];
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(DisabledPackages.Concat(Disabled.Contains(projectId) ? ["application-launch"] : Array.Empty<string>()).ToHashSet());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { if (enabled) Disabled.Remove(projectId); else Disabled.Add(projectId); return Task.CompletedTask; }
}
sealed class Projects(Guid first, string root, Guid second, string foreign) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => Task.FromResult(projectId == first ? root : projectId == second ? foreign : throw new KeyNotFoundException());
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask;
}
