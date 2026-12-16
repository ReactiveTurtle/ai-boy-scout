using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using System.Reflection;
using TodoGraph.Plugins.Host;
#if LOCAL_LAUNCH_FIXTURE
using ServiceManagement.LocalLaunch.Verification;
#endif

internal static class IndependentCommandChecks
{
#if LOCAL_LAUNCH_FIXTURE
    private const string Caller = "control-command-caller";
    internal static async Task RunAsync(string provider, string caller, string executable, string evidence, string launcherDirectory)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = budget.Token;
        var fixture = await NativeFixture.CreateAsync([Path.GetFullPath(evidence), "--managed"], Path.Combine(Path.GetFullPath(launcherDirectory), "checks", "verify-independent-owner.cs"));
        var entity = Project.Create("Own command adapter fixture", fixture.Repository); var project = entity.Id;
        var profiles = new ApplicationProfileStore(Path.Combine(fixture.Evidence, "profiles"));
        var profile = profiles.Write(entity, new([new("ExtranetWeb", ".", "throw 'Never executed'", [])])
            { IndependentComponents = true, StartComponents = [new("ExtranetWeb", [])] });
        var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(fixture.Evidence, "host.db")).Options;
        await using (var db = new TodoGraphDbContext(options))
        {
            await db.Database.MigrateAsync(token); db.Projects.Add(entity);
            db.ProjectApplicationLaunchBindings.Add(new() { ProjectId = project, PluginId = "service-management-launch", Revision = 1 }); await db.SaveChangesAsync(token);
        }
        var id = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(provider, "plugin.json"), token))!["id"]!.GetValue<string>();
        var packages = Path.Combine(fixture.Evidence, "plugins"); Copy(provider, Path.Combine(packages, id)); Copy(caller, Path.Combine(packages, Caller));
        foreach (var packageId in new[] { id, Caller })
            await File.WriteAllTextAsync(Path.Combine(packages, packageId, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project }), token);
        await File.WriteAllTextAsync(Path.Combine(packages, Caller, "plugin.json"), JsonSerializer.Serialize(new
        {
            id = Caller, name = "Own control caller", version = "1.0.0", apiVersion = 1,
            assembly = "CommandFixture.dll", runtimeMode = "isolated-v1", contributions = Array.Empty<object>(),
        }), token);
        var config = Path.Combine(fixture.Evidence, "host.json");
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new { project, repository = fixture.Repository, directory = fixture.Worktree, packages, executable, providerId = id, evidence = fixture.Evidence }), token);
        var measurements = new JsonArray();
        foreach (var crash in new[] { false, true })
        {
            Guid run = Guid.NewGuid(); var stopSent = false; var startSent = false;
            var mode = crash ? "crash" : "shutdown"; var marker = "own-ui-" + mode;
            await File.WriteAllTextAsync(Path.Combine(fixture.Ui, "ClientApp/input.txt"), marker, token);
            var release = Path.Combine(fixture.Ui, "release-build.txt"); if (File.Exists(release)) File.Delete(release);
            var urlFile = config + ".url"; if (File.Exists(urlFile)) File.Delete(urlFile);
            if (File.Exists(config + ".stop")) File.Delete(config + ".stop");
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("--independent-command-host"); info.ArgumentList.Add(config); info.Environment["SM_FIXTURE_HOLD"] = "1";
            using var host = Process.Start(info)!;
            var hostOutput = host.StandardOutput.ReadToEndAsync();
            var hostError = host.StandardError.ReadToEndAsync();
            JsonObject? accepted = null;
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) };
            string address = "";
            string StatusPath(Guid uuid) => $"{address}/api/plugins/{id}/projects/{project}/launch-control/status?directory={Uri.EscapeDataString(fixture.Worktree)}&component=ExtranetWeb&runId={uuid}";
            JsonObject Body(Guid requestId, string component = "ExtranetWeb") => new() { ["requestId"] = requestId.ToString(), ["directory"] = fixture.Worktree, ["component"] = component,
                ["expectedProfileVersion"] = profile.Version, ["expectedBindingRevision"] = 1 };
            async Task<JsonObject> Command(string operation, JsonObject body)
            {
                // Тот же owner-local broker, который вызывают прежние кнопки UI;
                // внутри он использует настоящий private caller-bound SDK и production admission.
                using var response = await http.PostAsJsonAsync($"{address}/api/plugins/{id}/projects/{project}/launch-ui/{operation}", body, token);
                var raw = await response.Content.ReadAsStringAsync(token);
                var parsed = JsonNode.Parse(raw);
                if (parsed is not JsonObject reply)
                {
                    Check(!response.IsSuccessStatusCode, "Successful command returned non-object: " + raw);
                    return new() { ["error"] = raw };
                }
                if (!response.IsSuccessStatusCode) { Check(reply["error"] is not null || reply["outcome"]?.GetValue<string>() == "unknown", raw); return reply; }
                if (reply["statusCode"]?.GetValue<int>() is >= 400) return new() { ["error"] = reply["body"]?.ToJsonString() };
                return reply["body"] as JsonObject ?? reply;
            }
            async Task<JsonObject> Status() => JsonNode.Parse(await http.GetStringAsync(StatusPath(run), token))!.AsObject();
            try
            {
                await Until(() => Task.FromResult(File.Exists(urlFile)), token);
                address = (await File.ReadAllTextAsync(urlFile, token)).TrimEnd('/');
                var installed = await http.GetStringAsync(address + "/api/plugins", token);
                await File.WriteAllTextAsync(Path.Combine(fixture.Evidence, "catalog-" + mode + ".json"), installed, token);
                var forbiddenId = Guid.NewGuid();
                using (var raw = await http.PostAsJsonAsync($"{address}/api/plugins/{id}/projects/{project}/launch-control/start", Body(forbiddenId), token))
                    Check(raw.StatusCode == HttpStatusCode.Forbidden, "Expected raw HTTP refusal, got " + raw.StatusCode + ": " + await raw.Content.ReadAsStringAsync(token) + "; catalog=" + installed);
                Check(!Directory.Exists(Path.Combine(fixture.Runtime, "runs", forbiddenId.ToString("N"))), "Refused command created a launcher receipt");
                var unknown = Guid.NewGuid();
                var staleBody = Body(Guid.NewGuid()); staleBody["expectedProfileVersion"] = "stale";
                var staleReply = await Command("start", staleBody);
                Check(staleReply["error"] is not null && !Directory.Exists(Path.Combine(fixture.Runtime, "runs", Guid.Parse(staleBody["requestId"]!.GetValue<string>()).ToString("N"))), "UI broker bypassed production profile admission");
                using (var missing = await http.GetAsync(StatusPath(unknown), token))
                {
                    var state = JsonNode.Parse(await missing.Content.ReadAsStringAsync(token))!;
                    Check(missing.IsSuccessStatusCode && state["state"]!.GetValue<string>() == "not-found", "Missing UUID became stopped or triggered Start");
                }
                await PublishAsync(config + ".settings", "off", token);
                await Until(async () => File.Exists(config + ".settings-applied") && await ReadMarkerAsync(config + ".settings-applied", token) == "off", token);
                var disabledId = Guid.NewGuid(); var disabled = await Command("start", Body(disabledId));
                Check(disabled["error"] is not null && !Directory.Exists(Path.Combine(fixture.Runtime, "runs", disabledId.ToString("N"))), "Disabled command reached the canonical launcher");
                await PublishAsync(config + ".settings", "on", token);
                await Until(async () => File.Exists(config + ".settings-applied") && await ReadMarkerAsync(config + ".settings-applied", token) == "on", token);
                var watch = Stopwatch.StartNew(); startSent = true; accepted = await Command("start", Body(run)); watch.Stop();
                Check(accepted["runId"]?.GetValue<string>() == run.ToString() && accepted["component"]?.GetValue<string>() == "ExtranetWeb" &&
                    accepted["outcome"]?.GetValue<string>() == "observed" && accepted["state"]?.GetValue<string>() == "building", "Start was not an accepted independent building run: " + accepted);
                var ownerPid = accepted["ownerPid"]!.GetValue<int>(); Check(ownerPid != host.Id, "Backend still owns the application lifetime");
                using (var foreign = await http.GetAsync($"{address}/api/plugins/{id}/projects/{Guid.NewGuid()}/launch-control/status?directory={Uri.EscapeDataString(fixture.Worktree)}&component=ExtranetWeb&runId={run}", token))
                    Check(foreign.StatusCode == HttpStatusCode.Forbidden, "Foreign project reached control");
                var injected = Body(Guid.NewGuid()); injected["executable"] = executable;
                var refused = await Command("start", injected); Check(refused["error"] is not null, "Caller selected an executable through command input");
                for (var round = 1; round <= 6; round++)
                {
                    var ticket = mode + "-" + round;
                    await PublishAsync(config + ".reload", ticket, token);
                    await Until(async () =>
                    {
                        if (host.HasExited) throw new Exception("Owned reload host exited before " + ticket + ": " + await hostError);
                        return File.Exists(config + ".reloaded") && await ReadMarkerAsync(config + ".reloaded", token) == ticket;
                    }, token);
                    using var surviving = Process.GetProcessById(ownerPid);
                    Check(!surviving.HasExited, "Plugin update stopped the independent supervisor");
                }

                if (crash)
                {
                    host.Kill(entireProcessTree: false); await host.WaitForExitAsync(token);
                }
                else
                {
                    await File.WriteAllTextAsync(config + ".stop", "stop own host", token);
                    await host.WaitForExitAsync(token); Check(host.ExitCode == 0, "Graceful host shutdown failed");
                }
                using var owner = Process.GetProcessById(ownerPid);
                Check(!owner.HasExited, "Closing/crashing the backend killed the supervisor");
                await File.WriteAllTextAsync(release, "release own build", token);
                JsonObject live = accepted;
                await Until(async () =>
                {
                    live = JsonNode.Parse(await File.ReadAllTextAsync(accepted["manifestPath"]!.GetValue<string>(), token))!.AsObject();
                    Check(live["state"]?.GetValue<string>() != "failed", "Own fixture failed: " + live);
                    return live["state"]?.GetValue<string>() == "ready";
                }, token);
                using (var ready = await http.GetAsync(live["url"]!.GetValue<string>(), token))
                    Check(await ready.Content.ReadAsStringAsync(token) == marker, "Fixture did not reach actual HTTP readiness after backend exit");

                // A new backend has no host instance/Job registry to restore. It reads the same
                // canonical run, and its short clients neither replay Start nor own Stop cleanup.
                if (File.Exists(config + ".stop")) File.Delete(config + ".stop");
                File.Delete(urlFile);
                info.RedirectStandardOutput = false; info.RedirectStandardError = false;
                using var resumedHost = Process.Start(info)!;
                try
                {
                    await Until(() => Task.FromResult(File.Exists(urlFile)), token); address = (await File.ReadAllTextAsync(urlFile, token)).TrimEnd('/');
                    var current = await Status(); Check(current["runId"]!.GetValue<string>() == run.ToString() && current["ownerPid"]!.GetValue<int>() == ownerPid &&
                        current["state"]!.GetValue<string>() == "ready", "New backend lost the original UUID/owner");
                    using (var guardResponse = await http.PostAsync(address + "/fixture/check-mutation", null, token))
                    {
                        var guard = JsonNode.Parse(await guardResponse.Content.ReadAsStringAsync(token))!;
                        Check(guard["entered"]?.GetValue<bool>() == false, "Actual project guard admitted mutation while its canonical run was alive");
                    }
                    var calls = await File.ReadAllTextAsync(Path.Combine(fixture.Ui, "build.calls"), token);
                    var same = await Command("start", Body(run)); Check(same["ownerPid"]!.GetValue<int>() == ownerPid && calls == await File.ReadAllTextAsync(Path.Combine(fixture.Ui, "build.calls"), token), "Same UUID replayed a build/start");
                    var buildId = Guid.NewGuid(); var buildMarker = marker + "-rebuilt";
                    await File.WriteAllTextAsync(Path.Combine(fixture.Ui, "ClientApp/input.txt"), buildMarker, token);
                    var buildReply = await Command("rebuild-ui", Body(buildId));
                    Check(buildReply["operationId"]?.GetValue<string>() == buildId.ToString() && buildReply["runId"] is null, "Build operation was confused with lifetime UUID: " + buildReply);
                    await Until(async () =>
                    {
                        var buildStatus = JsonNode.Parse(await http.GetStringAsync($"{address}/api/plugins/{id}/projects/{project}/launch-control/build-status?directory={Uri.EscapeDataString(fixture.Worktree)}&component=ExtranetWeb&operationId={buildId}", token))!;
                        Check(buildStatus["operationId"]?.GetValue<string>() == buildId.ToString() && buildStatus["runId"] is null && buildStatus["state"]?.GetValue<string>() != "failed", "Build status failed/mismatched: " + buildStatus);
                        return buildStatus["state"]?.GetValue<string>() == "succeeded";
                    }, token);
                    Check(!owner.HasExited && await http.GetStringAsync(live["url"]!.GetValue<string>(), token) == buildMarker, "Independent rebuild restarted/lost the original HTTP owner");
                    var wrong = await Command("stop", Body(run, "ExtranetApi"));
                    Check((wrong["error"] is not null || wrong["outcome"]?.GetValue<string>() == "unknown") && !owner.HasExited, "Wrong component was not refused or original owner exited: " + wrong);
                    stopSent = true; var stopped = await Command("stop", Body(run));
                    Check(stopped["state"]?.GetValue<string>() == "stopped" && stopped["runId"]!.GetValue<string>() == run.ToString(), "Exact Stop not confirmed: " + stopped);
                    await owner.WaitForExitAsync(token);
                    using (var guardResponse = await http.PostAsync(address + "/fixture/check-mutation", null, token))
                    {
                        var guard = JsonNode.Parse(await guardResponse.Content.ReadAsStringAsync(token))!;
                        Check(guard["entered"]?.GetValue<bool>() == true, "Actual project guard did not release after exact Stop and canonical completion: " + guard);
                    }
                    await File.WriteAllTextAsync(config + ".stop", "stop own resumed host", token); await resumedHost.WaitForExitAsync(token);
                }
                finally { if (!resumedHost.HasExited) { resumedHost.Kill(entireProcessTree: false); await resumedHost.WaitForExitAsync(CancellationToken.None); } }
                measurements.Add(new JsonObject { ["mode"] = mode, ["acceptedMilliseconds"] = watch.Elapsed.TotalMilliseconds, ["runId"] = run.ToString(), ["ownerPid"] = ownerPid });
            }
            finally
            {
                await File.WriteAllTextAsync(release, "release own fixture for cleanup");
                if (!host.HasExited) { host.Kill(entireProcessTree: false); await host.WaitForExitAsync(CancellationToken.None); }
                await File.WriteAllTextAsync(Path.Combine(fixture.Evidence, "host-" + mode + ".stdout.log"), await hostOutput);
                await File.WriteAllTextAsync(Path.Combine(fixture.Evidence, "host-" + mode + ".stderr.log"), await hostError);
                if (!stopSent && startSent)
                {
                    var stop = fixture.Info(executable, ["stop", "--worktree", fixture.Worktree, "--component", "ExtranetWeb", "--run-id", run.ToString(), "--json"]);
                    using var cleanup = Process.Start(stop)!; await cleanup.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        await File.WriteAllTextAsync(Path.Combine(fixture.Evidence, "result.json"), new JsonObject
        {
            ["passed"] = true, ["actualPrivateHostAndCanonicalControl"] = true, ["survivedGracefulShutdown"] = true, ["survivedBackendCrash"] = true,
            ["sameUuidReconnectNoReplay"] = true, ["exactStopOnly"] = true, ["collectedGenerationsWhileBuilding"] = 12,
            ["ownerLocalUiBrokerProductionAdmission"] = true, ["independentBuildUuidAndHttpNoRestart"] = true, ["actualCanonicalMutationGuard"] = true,
            ["realServiceManagementStarted"] = false, ["installed"] = false, ["measurements"] = measurements,
        }.ToJsonString(), token);
        Console.WriteLine("PASS independent command point, canonical supervisor, backend exit/crash/reconnect/exact Stop: " + fixture.Evidence);
    }

    internal static async Task ServeAsync(string config)
    {
        var input = JsonNode.Parse(await File.ReadAllTextAsync(config))!;
        var project = Guid.Parse(input["project"]!.GetValue<string>()); var settings = new ObservationSettings();
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Configuration["ServiceManagementLaunch:ControlExecutable"] = input["executable"]!.GetValue<string>();
        var evidence = input["evidence"]!.GetValue<string>();
        var profiles = new ApplicationProfileStore(Path.Combine(evidence, "profiles"));
        builder.Services.AddTodoGraphInfrastructure(Path.Combine(evidence, "host.db")); builder.Services.AddGitWorkspaces();
        builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
        builder.Services.AddSingleton(services => new TaskApplicationRuntime(profiles, services.GetRequiredService<ApplicationLaunchBindings>(),
            services.GetRequiredService<IApplicationLaunchProviders>(), services.GetRequiredService<ApplicationLaunchAttempts>()));
        builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>();
        builder.Services.AddScoped<IApplicationCommandAdmission, ApplicationCommandAdmission>();
        builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, input["packages"]!.GetValue<string>(), logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app);
        app.MapPost("/fixture/check-mutation", async () =>
        {
            var entered = false;
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
            var method = typeof(IsolatedPluginRuntime).GetMethod("ExecuteWorktreeMutationAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            try
            {
                var context = new WorktreeMutationContext(project, Guid.NewGuid(), input["repository"]!.GetValue<string>(), input["directory"]!.GetValue<string>());
                await (Task)method.Invoke(runtime, [input["providerId"]!.GetValue<string>(), context, (Func<CancellationToken, Task>)(_ => { entered = true; return Task.CompletedTask; }), CancellationToken.None])!;
                return Microsoft.AspNetCore.Http.Results.Text(new JsonObject { ["entered"] = entered }.ToJsonString(), "application/json");
            }
            catch (Exception error) when (error is InvalidOperationException or TargetInvocationException or IOException or UnauthorizedAccessException)
            {
                return Microsoft.AspNetCore.Http.Results.Text(new JsonObject { ["entered"] = entered, ["error"] = error.Message }.ToJsonString(), "application/json");
            }
        });
        await app.StartAsync();
        await PublishAsync(config + ".url", app.Urls.Single(), CancellationToken.None);
        while (!File.Exists(config + ".stop"))
        {
            if (File.Exists(config + ".settings"))
            {
                var value = await File.ReadAllTextAsync(config + ".settings"); File.Delete(config + ".settings");
                await settings.SetEnabledAsync(project, input["providerId"]!.GetValue<string>(), value == "on", CancellationToken.None);
                await PublishAsync(config + ".settings-applied", value, CancellationToken.None);
            }
            if (File.Exists(config + ".reload"))
            {
                var ticket = await File.ReadAllTextAsync(config + ".reload"); File.Delete(config + ".reload");
                var providerId = input["providerId"]!.GetValue<string>(); var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
                var expected = runtime.Read(providerId)!.Version; var version = Version.Parse(expected); var next = new Version(version.Major, version.Minor + 1, 0).ToString();
                var result = await runtime.ReloadAsync(providerId, expected, _ =>
                {
                    var path = Path.Combine(input["packages"]!.GetValue<string>(), providerId, "plugin.json");
                    var manifest = JsonNode.Parse(File.ReadAllText(path))!; manifest["version"] = next; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask;
                }, TimeSpan.FromSeconds(15), CancellationToken.None);
                Check(result.RetiredGenerations > 0, "Private command generation was not collected");
                await PublishAsync(config + ".reloaded", ticket, CancellationToken.None);
            }
            await Task.Delay(50);
        }
        await app.StopAsync();
    }

    private static async Task Until(Func<Task<bool>> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (!await condition()) await Task.Delay(50, timeout.Token);
    }
    private static void Copy(string source, string destination)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        { var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task<string> ReadMarkerAsync(string path, CancellationToken token)
    {
        // Маркеры публикуются atomic rename; чтение не должно запрещать замену файла в Windows.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(token);
    }
    private static async Task PublishAsync(string path, string value, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, value, token); File.Move(temporary, path, true);
    }
#else
    internal static Task RunAsync(string provider, string caller, string executable, string evidence, string launcherDirectory) => throw new InvalidOperationException("Publish with LocalLaunchFixtureSource and run the ready executable directly; dotnet run inserts an incompatible Job.");
    internal static Task ServeAsync(string config) => throw new InvalidOperationException("Use the prepared canonical fixture build.");
#endif
}
