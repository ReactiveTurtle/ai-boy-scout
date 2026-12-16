using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using GitWorkspaces;
using Inbox;
using SessionManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Domain.Projects;
using TodoGraph.Plugins.Host;

internal static class WorktreeLaunchUiChecks
{
    internal static async Task RunAsync(bool progress = false, bool components = false, bool componentBrowser = false, bool recovery = false, bool actions = false, bool actionRecovery = false, bool actionShutdown = false, bool fastIndicators = false,
        bool stoppedConfirmation = false, bool shortOldReply = false, bool identityOnly = false, bool decisionRace = false, bool linksBrowser = false, bool quiescentRecovery = false, bool quiescentBrowser = false, bool summaryBrowser = false, bool summaryActionsBrowser = false, bool observationsBrowser = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-application-launch", "ui-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var packages = Path.Combine(output, "plugins");
        Copy(Path.GetFullPath(Environment.GetEnvironmentVariable("APPLICATION_LAUNCH_UI_PACKAGE") ?? (progress || components || recovery ? "artifacts/application-launch-progress-20261126-c7a46e/application-launch" : "artifacts/application-launch-ui-package-c7a46e/application-launch")), Path.Combine(packages, "application-launch"));
        Copy(Path.GetFullPath(Environment.GetEnvironmentVariable("LAUNCH_RUNTIME_PROVIDER_PACKAGE") ?? "artifacts/launch-runtime-packages-c7a46e/provider"), Path.Combine(packages, "launch-runtime-proof"));
        if (summaryBrowser) Copy(Path.GetFullPath(Environment.GetEnvironmentVariable("WORKTREE_CATALOG_PACKAGE") ?? throw new Exception("Set an existing WORKTREE_CATALOG_PACKAGE for the actual list.")), Path.Combine(packages, "git-worktrees"));
        var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
        await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Launch UI fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "user.txt"), "preserved\n", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "owned baseline");
        var directory = Path.Combine(output, "worktree с пробелами"); await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/launch-ui", directory, "main");
        var head = await Git(directory, "rev-parse", "HEAD");
        if (fastIndicators)
            for (int i = 1; i < 9; i++) await Git(root, "worktree", "add", "--detach", directory + "-" + i, "HEAD");
        var originalUserBytes = await File.ReadAllBytesAsync(Path.Combine(directory, "user.txt"), token);
        var profiles = new ApplicationProfileStore(Path.Combine(output, "legacy")); var project = Project.Create("Запуск worktree без задачи", root);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var profile = profiles.Write(project, new([new("api", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port])])
        {
            StartComponents = [new("Api", []), new("Web", ["Api"])],
            Files = [new("server.mjs", progress ? """
                import http from 'node:http';
                import { readFileSync, existsSync } from 'node:fs';
                import { join } from 'node:path';
                const emit = (phase, state, message) => console.log('TG_APPLICATION_PROGRESS=' + JSON.stringify({version:1, phase, state, message, at:new Date().toISOString()}));
                const request = join(process.cwd(), 'progress.request');
                let stage = 'ports', server;
                emit('ports', 'working', 'Ожидаем порт ExtranetApi');
                setInterval(() => {
                  const next = existsSync(request) ? readFileSync(request, 'utf8') : 'ports';
                  if (next === stage) return;
                  stage = next;
                  if (next === 'http') emit('http', 'working', 'Проверяем HTTP своего экземпляра');
                  if (next === 'ready') {
                    server = http.createServer((req,res) => {res.writeHead(204); res.end();});
                    server.listen(Number(process.env.FIXTURE_PORT), '127.0.0.1', () => emit('ready', 'ready', 'Проверки скрипта завершены'));
                  }
                  if (next === 'failed') { emit('runtime', 'failed', 'Собственный процесс завершился с ошибкой'); process.exit(1); }
                }, 100);
                """ : "import http from 'node:http'; console.log('owned UI coordinator'); http.createServer((req,res)=>{res.writeHead(204);res.end();}).listen(Number(process.env.FIXTURE_PORT),'127.0.0.1');")],
        });
        if (components)
        {
            int FreePort() { var tcp = new TcpListener(IPAddress.Loopback, 0); tcp.Start(); var value = ((IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop(); return value; }
            var services = new List<ApplicationServiceProfile> { new("Api", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port]),
                new("Web", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [FreePort()]), new("Tools", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [FreePort()])
            };
            if (observationsBrowser) services = new[] { "nginx", "ExtranetWeb", "ExtranetApi", "InternalApi", "PublicApi" }.Select(name => new ApplicationServiceProfile(name, ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [FreePort()])).ToList();
            if (actions) foreach (var name in new[] { "InternalApi", "PublicApi" }) services.Add(new(name, ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [FreePort()]));
            profile = profiles.Write(project, new(services.ToArray())
            {
                IndependentComponents = true, StartComponents = services.Select(service => new ApplicationLaunchComponent(service.Name, !actions && service.Name == "Web" ? ["Api"] : [])).ToArray(),
                Files = [new("server.mjs", """
                    import http from 'node:http';
                    import { readFileSync, writeFileSync, existsSync } from 'node:fs';
                    if (process.env.FIXTURE_ACTION) {
                      const emit = (phase,state,message) => console.log('TG_APPLICATION_PROGRESS='+JSON.stringify({version:1,phase,state,message,at:new Date().toISOString()}));
                      const mode = existsSync('build.mode') ? readFileSync('build.mode','utf8') : 'normal';
                      writeFileSync('build.count',String(Number(existsSync('build.count') ? readFileSync('build.count','utf8') : '0')+1));
                      emit('ui-build','working','Пересобираем только ресурсы UI; процессы не перезапускаются');
                      while (mode === 'wait' && !existsSync('build.release')) await new Promise(resolve => setTimeout(resolve,100));
                      if (mode === 'fail') { emit('ui-build-failed','failed','Ошибка тестовой сборки UI'); process.exit(2); }
                      emit('ui-build-complete','ready','UI пересобран, процессы не перезапускались'); process.exit(0);
                    }
                    const component = JSON.parse(process.env.TODOGRAPH_APPLICATION_COMPONENTS)[0];
                    setInterval(() => { if (existsSync(component+'.exit')) process.exit(2); }, 100);
                    console.log('TG_APPLICATION_PROGRESS='+JSON.stringify({version:1,phase:'ports',state:'working',message:component+': ожидаем порт',at:new Date().toISOString()}));
                    http.createServer((req,res)=>{const body=req.url.endsWith('/swagger/index.html') ? 'owned-fixture-swagger' : req.url === '/secure/servicemanagement/' ? 'owned-fixture-ServiceManagement' : null;res.writeHead(body ? 200 : 204);res.end(body ?? undefined);}).listen(Number(process.env.FIXTURE_PORT),'127.0.0.1',()=>{
                      console.log('TG_APPLICATION_PROGRESS='+JSON.stringify({version:1,phase:'ready',state:'ready',message:component+': HTTP доступен',at:new Date().toISOString()}));
                      const root = 'http://localhost:' + process.env.FIXTURE_PORT;
                      const links = component === 'Tools' ? [{label:'Открыть ServiceManagement',url:'http://travelline:'+process.env.FIXTURE_PORT+'/secure/servicemanagement/'}]
                        : [{label:'localhost',url:root}, ...(component === 'Api' ? [{label:'Swagger',url:root+'/extranet/swagger/index.html'}] : [])];
                      console.log('TG_APPLICATION_LINKS='+JSON.stringify({version:1,at:new Date().toISOString(),links}));
                    });
                    """)],
            });
        }
        var database = Path.Combine(output, "test.db"); var inbox = new DecisionInbox();
        await using var observationSource = observationsBrowser ? new ObservationUiSource(packages, root, directory, project.Id) : null;
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        if (summaryBrowser) builder.Configuration["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "read-snapshots");
        builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
        if (identityOnly) builder.Services.AddSingleton<ModuleContracts.GitWorkspaces.IGitWorktreeReader, ForbiddenFullStatusReader>();
        builder.Services.RemoveAll<ApplicationProfileStore>(); builder.Services.AddSingleton(profiles);
        builder.Services.RemoveAll<IInboxTextRequests>(); builder.Services.AddSingleton<IInboxTextRequests>(inbox);
        builder.Services.RemoveAll<IInboxTextRequestReplies>(); builder.Services.AddSingleton<IInboxTextRequestReplies>(inbox);
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical)); var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins"));
        // Keep the actual plugin lifecycle; only application automation/model workers are disabled.
        var pluginLifetimes = builder.Services.Where(service => service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType?.Assembly == typeof(PluginCatalog).Assembly).ToArray();
        builder.Services.RemoveAll<IHostedService>();
        foreach (var lifetime in pluginLifetimes) builder.Services.Add(lifetime);
        builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
        await using var app = builder.Build();
        app.MapProjectEndpoints(); app.MapApplicationEndpoints(); app.MapStageAutomationEndpoints(); app.MapRepositoryGitEndpoints(); app.MapRepositoryWorkspaceEndpoints(); app.MapRepositoryReviewEndpoints(); catalog.Map(app);
        app.MapGet("/api/processes", () => Array.Empty<object>());
        app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
        app.MapGet("/api/opencode/status", () => new { state = "Connected" }); app.MapGet("/api/opencode/models", () => Array.Empty<object>());
        app.MapPost("/fixture/provider/{enabled:bool}", async (bool enabled, IPluginProjectSettings settings) => { await settings.SetEnabledAsync(project.Id, "launch-runtime-proof", enabled, token); return Results.Ok(); });
        app.MapPost("/fixture/mode/{mode}", async (string mode) => { if (mode is not ("normal" or "throw")) return Results.BadRequest(); await File.WriteAllTextAsync(Path.Combine(directory, "api.mode"), mode, token); return Results.Ok(); });
        app.MapPost("/fixture/inbox/{available:bool}", (bool available) => { inbox.Fail = !available; return Results.Ok(); });
        if (observationSource is not null)
        {
            app.MapPost("/fixture/observation/{mode}", (string mode) => observationSource.Change(mode) ? Results.Ok() : Results.BadRequest());
            app.MapPost("/fixture/observation-enabled/{enabled:bool}", async (bool enabled, IPluginProjectSettings settings) => { await settings.SetEnabledAsync(project.Id, observationSource.PluginId, enabled, token); return Results.Ok(); });
        }
        if (componentBrowser) app.MapPost("/fixture/component/{component}/{action}", async (string component, string action) =>
        {
            if (!(observationsBrowser ? new[] { "nginx", "ExtranetWeb", "ExtranetApi", "InternalApi", "PublicApi" } : new[] { "Api", "Web", "Tools" }).Contains(component) || action is not ("wait" or "throw" or "normal" or "release")) return Results.BadRequest();
            await File.WriteAllTextAsync(Path.Combine(directory, component + (action == "release" ? ".release" : ".mode")), action, token);
            return Results.Ok();
        });
        if (actions) app.MapPost("/fixture/build/{mode}", async (string mode) =>
        {
            if (mode is not ("normal" or "wait" or "fail" or "throw" or "release")) return Results.BadRequest();
            if (mode == "release") await File.WriteAllTextAsync(Path.Combine(directory, "build.release"), "release", token);
            else { File.Delete(Path.Combine(directory, "build.release")); await File.WriteAllTextAsync(Path.Combine(directory, "build.mode"), mode, token); }
            return Results.Ok();
        });
        if (actions) app.MapPost("/fixture/action-storage/{available:bool}", async (bool available, TodoGraphDbContext db) =>
        {
            await db.Database.ExecuteSqlRawAsync(available ? "DROP TRIGGER IF EXISTS fixture_refuse_action;" :
                "CREATE TRIGGER fixture_refuse_action BEFORE INSERT ON application_launch_attempts WHEN NEW.ComponentKey LIKE '@%' BEGIN SELECT RAISE(ABORT, 'owned action storage failure'); END;", token);
            return Results.Ok();
        });
        if (progress) app.MapPost("/fixture/progress/{stage}", async (string stage) =>
        {
            if (stage is not ("ports" or "http" or "ready" or "failed")) return Results.BadRequest();
            await File.WriteAllTextAsync(Path.Combine(directory, "progress.request"), stage, token); return Results.Ok();
        });
        app.MapGet("/fixture/state", async (TodoGraphDbContext db) => new { tasks = await db.Projects.SelectMany(item => item.Tasks).CountAsync(token), workspaces = await db.RepositoryWorkspaces.CountAsync(token), runs = await db.ProcessRuns.CountAsync(token), callbacks = Directory.EnumerateFiles(directory, "*.callbacks").Sum(file => File.ReadAllLines(file).Length), requests = inbox.Count, replies = inbox.Replies });
        var ui = Path.GetFullPath("artifacts/todo-graph/wwwroot");
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
        app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html"));
        await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token); db.Projects.Add(project); await db.SaveChangesAsync(token);
        }
        app.Services.GetRequiredService<TaskApplicationRuntime>().BindLaunchProvider(project, "launch-runtime-proof", 0);
        if (recovery || actionRecovery)
        {
            var workspace = RepositoryWorkspace.Create(project.Id, root, directory, TodoGraph.Api.Worktrees.RepositoryWorkspaceService.Scope(root, directory), "feature/launch-ui");
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.RepositoryWorkspaces.Add(workspace); await db.SaveChangesAsync(token);
            var abandonedJournal = new ApplicationLaunchAttempts(app.Services.GetRequiredService<IServiceScopeFactory>());
            var intent = actionRecovery ? new ApplicationLaunchIntent([ApplicationLaunchProviderRequests.CaptureComponent(project, workspace, directory, profile, "Web", profile.Version)], null)
                { Action = new("build-assets", "Web", "Пересобрать UI", "Только сборка ресурсов. UI, API и nginx не запускаются и не перезапускаются.", "fixture-assets-v1") }
                : new ApplicationLaunchIntent(ApplicationLaunchProviderRequests.Capture(project, workspace, directory, profile, ["Api"], profile.Version), null);
            var attempt = actionRecovery ? await abandonedJournal.ReserveActionAsync("launch-runtime-proof", 1, intent, Guid.NewGuid(), token)
                : await abandonedJournal.ReserveAsync("launch-runtime-proof", 1, intent, token);
            await abandonedJournal.BeginDispatchAsync(attempt.Key, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "recovery.fixture"), "clear-browser", token);
        }
        await app.StartAsync(token);
        if (fastIndicators)
        {
            var startInfo = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var arg in new[] { "tests/LaunchProviderRuntimeSmoke/fast-indicators.mjs", app.Urls.Single(), project.Id.ToString(), directory, output }) startInfo.ArgumentList.Add(arg);
            using var child = Process.Start(startInfo)!;
            await child.WaitForExitAsync(token);
            await app.StopAsync(token);
            if (child.ExitCode != 0) throw new Exception("Indicator check failed: " + output);
            return;
        }
        if (decisionRace)
        {
            await ActionDecisionRaceChecks.RunAsync(app.Urls.Single(), project.Id, directory, output, inbox, token);
        }
        else if (actions && !componentBrowser)
        {
            await ActionRuntimeChecks.RunAsync(app.Urls.Single(), project.Id, directory, output, actionRecovery, token,
                actionShutdown ? () => app.Services.GetRequiredService<TaskApplicationRuntime>().StopAsync(token) : null);
        }
        else if (components && !componentBrowser)
        {
            await ComponentRuntimeChecks.RunAsync(app.Urls.Single(), project.Id, directory, profile, output, token);
        }
        else
        {
        var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { observationsBrowser ? "tests/LaunchProviderRuntimeSmoke/observations-browser.mjs" : summaryActionsBrowser ? "tests/LaunchProviderRuntimeSmoke/summary-actions-browser.mjs" : summaryBrowser ? "tests/LaunchProviderRuntimeSmoke/summary-browser.mjs" : linksBrowser ? "tests/LaunchProviderRuntimeSmoke/links-browser.mjs" : actions ? "tests/LaunchProviderRuntimeSmoke/actions-browser.mjs" : recovery ? "tests/LaunchProviderRuntimeSmoke/recovery-browser.mjs" : componentBrowser ? "tests/LaunchProviderRuntimeSmoke/components-browser.mjs" : progress ? "tests/LaunchProviderRuntimeSmoke/progress-browser.mjs" : "tests/LaunchProviderRuntimeSmoke/worktree-browser.mjs", app.Urls.Single(), project.Id.ToString(), directory, output, port.ToString() }) start.ArgumentList.Add(arg);
        using (var browser = Process.Start(start)!)
        {
            var stdout = browser.StandardOutput.ReadToEndAsync(token); var stderr = browser.StandardError.ReadToEndAsync(token);
            await browser.WaitForExitAsync(token);
            await File.WriteAllTextAsync(Path.Combine(output, "browser.stdout.log"), await stdout, token);
            await File.WriteAllTextAsync(Path.Combine(output, "browser.stderr.log"), await stderr, token);
            Check(browser.ExitCode == 0, "Worktree launch Chrome failed; evidence: " + output);
        }
        }
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(await db.Projects.SelectMany(item => item.Tasks).CountAsync(token) == 0 && await db.ProcessRuns.CountAsync(token) == 0, "UI fabricated a task/process");
            Check(profiles.Read(project).Version == profile.Version, "UI rewrote launch profile");
        }
        var currentHead = await Git(directory, "rev-parse", "HEAD");
        var currentUserBytes = await File.ReadAllBytesAsync(Path.Combine(directory, "user.txt"), token);
        Check(currentHead == head && originalUserBytes.SequenceEqual(currentUserBytes), "UI rewrote Git/user work");
        await app.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPluginSlot = !stoppedConfirmation && (!components || componentBrowser), visibleChrome = !stoppedConfirmation && (!components || componentBrowser), publishedHostUiAssets = true, installed = false, realServiceManagementStarted = false, liveAInbox = false, taskOrProcessCreated = false }), token);
        Console.WriteLine("PASS worktree launch actual plugin/HTTP/Git/SQLite/native" + (stoppedConfirmation || components && !componentBrowser ? ": " : "/visible Chrome: ") + output);
        async Task<string> Git(string path, params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token);
            var value = await stdout; Check(process.ExitCode == 0, await stderr); return value.Trim();
        }
    }
    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(source)) Copy(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
