using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Projects;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

internal static class WorktreeRuntimeChecks
{
    internal static async Task RunAsync(bool identityOnly = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-application-launch", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(output); var packages = Path.Combine(output, "plugins");
        foreach (var (source, id) in new[] {
            (Environment.GetEnvironmentVariable("APPLICATION_LAUNCH_UI_PACKAGE") ?? "artifacts/application-launch-progress-20261126-c7a46e/application-launch", "application-launch"),
            (Environment.GetEnvironmentVariable("LAUNCH_RUNTIME_PROVIDER_PACKAGE") ?? "artifacts/launch-runtime-packages-c7a46e/provider", "launch-runtime-proof") })
        {
            var destination = Path.Combine(packages, id); Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            { var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        }
        var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Worktree launch fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "fixture.txt"), "owned\n", token);
        await Git(root, "add", "."); await Git(root, "commit", "-m", "fixture");
        var directory = Path.Combine(output, "linked worktree"); await Git(root, "worktree", "add", "--detach", directory);
        var unregistered = Path.Combine(output, "unregistered"); Directory.CreateDirectory(unregistered);
        var project = Project.Create("Worktree without tasks", root);
        var profiles = new ApplicationProfileStore(Path.Combine(output, "legacy")); var port = FreePort();
        var profile = profiles.Write(project, new([new("api", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port])])
        {
            StartComponents = [new("Api", []), new("Web", ["Api"])],
            Files = [new("server.mjs", "import http from 'node:http'; console.log('owned worktree'); http.createServer((req,res)=>{res.writeHead(204);res.end();}).listen(Number(process.env.FIXTURE_PORT),'127.0.0.1');")],
        });
        var profileBefore = ProfileHash(); var settings = new Settings(); var inbox = new DecisionInbox();
        Guid workspaceId = default; var checks = new List<string>();
        await using (var app = Build())
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
                db.Projects.Add(project); await db.SaveChangesAsync(token);
            }
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>(); var journal = app.Services.GetRequiredService<ApplicationLaunchAttempts>();
            var unbound = await Read(http); Check(!unbound.CanStart && unbound.ProviderId is null && unbound.OwnerId is null, "Unbound worktree invented an owner/provider or admitted legacy Start");
            runtime.BindLaunchProvider(project, "launch-runtime-proof", 0);
            var ready = await Read(http); Check(ready.CanStart && ready.OwnerId is null && ready.InstanceId is null, "Read-only preview created/required a task/workspace");
            await Counts(app, 0, 0);
            await Denied(http, "/start", new StartWorktreeApplication(root, profile.Version, 1, ["Api"]), HttpStatusCode.BadRequest);
            await Denied(http, "/start", new StartWorktreeApplication(unregistered, profile.Version, 1, ["Api"]), HttpStatusCode.Conflict);
            await Denied(http, "/start", new StartWorktreeApplication(directory, "stale", 1, ["Api"]), HttpStatusCode.Conflict);
            await Denied(http, "/start", new StartWorktreeApplication(directory, profile.Version, 0, ["Api"]), HttpStatusCode.Conflict);
            await Denied(http, "/start", new StartWorktreeApplication(directory, profile.Version, 1, ["Web"]), HttpStatusCode.BadRequest);
            using (var cross = new HttpRequestMessage(HttpMethod.Post, Endpoint() + "/start") { Content = JsonContent.Create(Start()) })
            { cross.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(cross, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin worktree Start admitted"); }
            await Counts(app, 0, 0); Check(Callbacks() == 0, "Rejected preflight invoked provider/enrolled context");
            checks.Add("no Task/process/workspace on GET; no legacy fallback; origin/main/unregistered/composition/profile/binding guards before enrollment/callback");

            await File.WriteAllTextAsync(Path.Combine(directory, "api.mode"), "wait", token);
            var pending = http.PostAsJsonAsync(Endpoint() + "/start", Start(), token);
            await Until(() => Callbacks() == 1 || pending.IsCompleted);
            if (Callbacks() != 1) { using var refused = await pending; throw new Exception("Provider callback was not entered: HTTP " + (int)refused.StatusCode + " " + await refused.Content.ReadAsStringAsync(token) + "; evidence: " + output); }
            var waiting = await Read(http); workspaceId = waiting.OwnerId ?? throw new Exception("No workspace owner");
            Check(waiting.CanStop && !waiting.CanStart && waiting.InstanceId is not null, "Pending workspace instance invisible");
            await Post(http, "/start", Start()); Check(Callbacks() == 1, "Pending repeated Start invoked provider twice");
            await Counts(app, 1, 0);
            await File.WriteAllTextAsync(Path.Combine(directory, "api.release"), "release", token);
            using (var response = await pending) Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            var dispatched = await Read(http);
            Check(dispatched.Services.All(service => service.Error is null), "Provider returned without a healthy handle: " + JsonSerializer.Serialize(dispatched));
            await Until(() => !Free(port));
            var running = await Read(http); Check(running.Services[0].ProcessIds.Length > 0 && running.Services[0].Ports[0].State == "Owned", "No real owned Windows process/TCP");
            using (var ownedHttp = new HttpClient()) Check((await ownedHttp.GetAsync($"http://127.0.0.1:{port}/", token)).StatusCode == HttpStatusCode.NoContent, "Owned HTTP fixture not ready");
            await Denied(http, "/stop", new StopWorktreeApplication(directory, Guid.NewGuid()), HttpStatusCode.Conflict);
            Check(!Free(port), "Stale Stop killed current instance");
            checks.Add("explicit Start enrolls only workspace; pending/repeated Start shares same owner/registry; real Job/TCP/HTTP; exact instance Stop CAS");

            Guid taskId;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var loaded = await db.Projects.Include(item => item.Tasks).SingleAsync(item => item.Id == project.Id, token);
                var alias = loaded.CreateTask("Legacy alias", []); alias.SetWorktree(directory, "fixture/alias"); taskId = alias.Id; await db.SaveChangesAsync(token);
            }
            var taskUrl = $"/api/projects/{project.Id}/tasks/{taskId}/application";
            using (var alias = await http.PostAsJsonAsync(taskUrl + "/start", new StartTaskApplicationRequest(["Api"]), token)) Check(alias.StatusCode == HttpStatusCode.Conflict, "Task alias duplicated workspace instance");
            Check(Callbacks() == 1, "Task alias invoked provider");
            await Post(http, "/stop", new StopWorktreeApplication(directory, running.InstanceId!.Value)); await Until(() => Free(port));
            Check(await journal.ReadActiveAsync(project.Id, workspaceId, token) is null, "Known worktree Stop left active journal");
            await File.WriteAllTextAsync(Path.Combine(directory, "api.mode"), "normal", token);
            using (var alias = await http.PostAsJsonAsync(taskUrl + "/start", new StartTaskApplicationRequest(["Api"]), token)) Check(alias.IsSuccessStatusCode, "Legacy task did not remain supported after workspace cleanup");
            var taskRunning = await Read(http); Check(taskRunning.OwnerId == taskId && taskRunning.CanStop && Callbacks() == 2, "Worktree status did not observe the existing task owner");
            await Denied(http, "/start", Start(), HttpStatusCode.Conflict);
            await Post(http, "/stop", new StopWorktreeApplication(directory, taskRunning.InstanceId!.Value)); await Until(() => Free(port));
            checks.Add("both directions task/workspace alias share directory admission and same runtime; worktree status/Stop observes old task owner without fake task/archive restore");

            // Archive only the owned alias: the workspace route must not require restoring it.
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var loaded = await db.Projects.Include(item => item.Tasks).SingleAsync(item => item.Id == project.Id, token);
                loaded.Tasks.Single().Archive(); await db.SaveChangesAsync(token);
            }
            settings.Disabled.Add("application-launch");
            inbox.Fail = true;
            await Post(http, "/start", Start());
            var unavailable = await Read(http);
            Check(!unavailable.CanStart && Callbacks() == 2 && inbox.Count == 0, "Disabled dependency invoked a callback or created a request");
            foreach (var route in new[] { "/decision/request", "/decision/answer", "/recovery/request", "/recovery/answer", "/recovery/complete" })
                await Denied(http, route, new { directory, attemptId = Guid.NewGuid() }, HttpStatusCode.NotFound);
            using (var help = await http.PostAsJsonAsync($"/api/projects/{project.Id}/application-launch-provider/request", new { pluginId = "launch-runtime-proof", expectedRevision = 1 }, token))
                Check(help.StatusCode == HttpStatusCode.NotFound, "Retired provider setup request remains available");
            using (var raw = JsonDocument.Parse(await http.GetStringAsync(Endpoint() + "?directory=" + Uri.EscapeDataString(directory), token)))
                Check(!raw.RootElement.TryGetProperty("decision", out _), "Status still exposes request/decision projection");
            await Post(http, "/stop", new StopWorktreeApplication(directory, unavailable.InstanceId!.Value));
            checks.Add("disabled dependency and failed Inbox do not create requests or delay launch status; request/answer/recovery/setup endpoints404; no decision field");
            settings.Disabled.Clear();
            await File.WriteAllTextAsync(Path.Combine(directory, "api.mode"), "throw", token);
            await Post(http, "/start", Start()); var unknown = await Read(http);
            Check(!unknown.CanStart && unknown.OwnerId == workspaceId && (await journal.ReadActiveAsync(project.Id, workspaceId, token)) is { State: "Unknown" }, "Unknown lost workspace owner/admission");
            Check(inbox.Count == 0 && inbox.Replies == 0, "Unknown callback produced a request or reply");
            await Post(http, "/start", Start());
            await Post(http, "/stop", new StopWorktreeApplication(directory, unknown.InstanceId!.Value));
            Check(Callbacks() == 3 && await journal.ReadActiveAsync(project.Id, workspaceId, token) is not null, "Unknown repeated or ordinary Stop cleared its fence");
            await app.StopAsync(token);
            checks.Add("archived legacy alias irrelevant; Unknown preserves error/fence with no requests/replies; no repeated callback or release by Stop");
        }
        await using (var app = Build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var recovered = await Read(http); Check(recovered.OwnerId == workspaceId && !recovered.CanStart && inbox.Count == 0, "Restart lost original attempt/fence or created a request");
            await Post(http, "/start", Start()); Check(Callbacks() == 3, "Restart replayed callback");
            Check(ProfileHash() == profileBefore, "Worktree path rewrote saved profile/scripts");
            await app.StopAsync(token);
        }
        checks.Add("reconstructed host keeps workspace owner/Unknown without request or callback replay; saved profile bytes unchanged");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, workspaceId, realServiceManagementStarted = false, installedPackagesChanged = false,
            limits = new[] { "Actual fixture HTTP/SQLite/Git/Windows Job and owned Node coordinator", "AInbox contract fixture, no live delivery or browser/UI", "Not production worktree launch or package installation" } }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS worktree application without task: actual HTTP/SQLite/Git/native/alias/restart: " + output);

        string Endpoint() => $"/api/projects/{project.Id}/worktree/application";
        StartWorktreeApplication Start() => new(directory, profile.Version, 1, ["Api"]);
        async Task<WorktreeApplicationView> Read(HttpClient http) => await http.GetFromJsonAsync<WorktreeApplicationView>(Endpoint() + "?directory=" + Uri.EscapeDataString(directory), token) ?? throw new Exception("No status JSON");
        async Task Post(HttpClient http, string action, object body)
        { using var response = await http.PostAsJsonAsync(Endpoint() + action, body, token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token)); }
        async Task Denied(HttpClient http, string action, object body, HttpStatusCode expected)
        { using var response = await http.PostAsJsonAsync(Endpoint() + action, body, token); Check(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}"); }
        int Callbacks() => File.Exists(Path.Combine(directory, "api.callbacks")) ? File.ReadAllLines(Path.Combine(directory, "api.callbacks")).Length : 0;
        string ProfileHash() => string.Join("\n", Directory.GetFiles(Path.Combine(root, ".todograph"), "*", SearchOption.AllDirectories).Order().Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        async Task Counts(WebApplication app, int workspaces, int tasks)
        {
            await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.RepositoryWorkspaces.CountAsync(token) == workspaces && await db.Projects.SelectMany(item => item.Tasks).CountAsync(token) == tasks && await db.ProcessRuns.CountAsync(token) == 0, "GET/Start created a fake task/process or wrong workspace count");
        }
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
            builder.Services.AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db")); builder.Services.AddGitWorkspaces();
            if (identityOnly) builder.Services.AddSingleton<ModuleContracts.GitWorkspaces.IGitWorktreeReader, ForbiddenFullStatusReader>();
            builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddSingleton<IInboxTextRequests>(inbox);
            builder.Services.AddSingleton<IInboxTextRequestReplies>(inbox);
            builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
            builder.Services.AddSingleton<DevelopmentWorktreeGate>(); builder.Services.AddScoped<WorktreeApplicationLaunch>();
            builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(), provider.GetRequiredService<IApplicationLaunchProviders>(),
                provider.GetRequiredService<ApplicationLaunchAttempts>()));
            builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
            builder.Services.AddSingleton<ProjectApplicationHandles>(); builder.Services.AddScoped<ApplicationPanelStore>(); builder.Services.AddSingleton<ApplicationReadinessService>();
            using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical)); var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
            var app = builder.Build(); app.MapApplicationEndpoints(); catalog.Map(app); return app;
        }
        async Task Git(string path, params string[] arguments)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in arguments) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); _ = await stdout; Check(process.ExitCode == 0, await stderr);
        }
        async Task Until(Func<bool> condition) { while (!condition()) await Task.Delay(30, token); }
    }
    private static int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var value = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return value; }
    private static bool Free(int port) { try { var listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return true; } catch (SocketException) { return false; } }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
