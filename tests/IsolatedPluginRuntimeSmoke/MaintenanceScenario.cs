using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class MaintenanceScenario
{
    private const string Id = "isolated-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static string Session => Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")!;
    private static readonly List<OwnedChild> Children = [];

    internal static async Task RunAsync(string binaryRoot)
    {
        var root = Path.Combine(Path.GetFullPath(binaryRoot), "maintenance-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var cases = new List<string>();
        try
        {
            Check(PluginMaintenanceServer.IsConfirmedLocalPipe(false, 229) && !PluginMaintenanceServer.IsConfirmedLocalPipe(true, 229) &&
                !PluginMaintenanceServer.IsConfirmedLocalPipe(false, 0) && !PluginMaintenanceServer.IsConfirmedLocalPipe(false, 5) && !PluginMaintenanceServer.IsConfirmedLocalPipe(false, 109),
                "Native locality classifier accepts unknown errors/remote-name results");
            var fixture = await Fixture(root, "live", binaryRoot, token);
            await using (var host = await StartHost(fixture, token))
            {
                using var http = new HttpClient { BaseAddress = host.Url, Timeout = TimeSpan.FromSeconds(30) };
                var old = await Version(http, Id, token); var neighbor = await Version(http, "legacy-proof", token); var core = await http.GetStringAsync("/api/health", token);
                Check((await Send(fixture, "Info", token)).State == "Available", "Pipe is not available to the matching Windows user/elevation");
                var infoClient = Start("dotnet", [AppHost(), "plugin-maintenance", "--action", "Info", "--session-id", Session],
                    new() { ["TODOGRAPH_PLUGINS"] = Catalog(fixture), ["TODO_GRAPH_DB"] = Path.Combine(fixture, "client-must-not-create.db") });
                await Success(infoClient, token);
                Check(infoClient.Output.Contains("Available") && !File.Exists(Path.Combine(fixture, "client-must-not-create.db")), "AppHost CLI initialized the server/DB or failed its pipe handshake");
                var held = http.GetFromJsonAsync<VersionView>($"/api/plugins/{Id}/projects/{Project}/hold", token);
                await Wait(() => File.Exists(Path.Combine(fixture, "data", old.SingletonId + ".request.entered")), token);
                var operation = Guid.NewGuid(); var update = Update(fixture, operation);
                var cli = StartClient(fixture, update);
                await WaitState(fixture, operation, reply => reply.State == "Running" && reply.RuntimeState == "Draining", token);
                Check((await http.GetAsync($"/api/plugins/{Id}/projects/{Project}/version", token)).StatusCode == HttpStatusCode.ServiceUnavailable &&
                    (await Version(http, "legacy-proof", token)).SingletonId == neighbor.SingletonId && await http.GetStringAsync("/api/health", token) == core,
                    "During drain only the updating plugin must be unavailable; core and independent neighbor must remain running");
                Check((await Send(fixture, "Recover", token, operation)).State == "Rejected", "Concurrent recovery was accepted during a live update");
                cli.Kill(); await cli.Process.WaitForExitAsync(token);
                using (var metadata = new FileStream(Path.Combine(fixture, "workspace/artifacts/todograph-update.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var document = await JsonDocument.ParseAsync(metadata, cancellationToken: token))
                    Check(document.RootElement.GetProperty("processId").GetInt32() == host.Child.Process.Id, "Deployment lock is not owned by the host process");

                var parallel = Update(fixture, Guid.NewGuid(), "worker-proof", "previous-worker", "next-worker");
                Check((await PluginMaintenanceClient.SendAsync(parallel, token)).State == "Queued", "Independent plugin request not accepted");
                await WaitState(fixture, parallel.OperationId, reply => reply.State == "Succeeded", token, "worker-proof");
                Check((await Version(http, "worker-proof", token)).DllVersion == "1.1.0.0", "Independent plugin did not update while first ID was draining");

                var sameId = Update(fixture, Guid.NewGuid()); await PluginMaintenanceClient.SendAsync(sameId, token);
                await WaitState(fixture, sameId.OperationId, reply => reply.State == "WaitingPlugin", token);
                var full = StartFull(fixture, "full"); await Wait(() => full.Output.Contains("Queue position: 1 of "), token, full);
                Check(!File.Exists(Path.Combine(fixture, "full.entered")), "Lost CLI released the host-owned Shared gate");
                await File.WriteAllTextAsync(Path.Combine(fixture, "plugins", Id, "user-state.txt"), "final write before drain completes", token);
                await File.WriteAllTextAsync(Path.Combine(fixture, "data", old.SingletonId + ".request.release"), "release", token);
                Check((await held)!.SingletonId == old.SingletonId, "Held old request crossed generations");
                await WaitState(fixture, operation, reply => reply.State == "Succeeded", token);
                await Wait(() => File.Exists(Path.Combine(fixture, "full.entered")), token, full);
                await WaitState(fixture, sameId.OperationId, reply => reply.State == "WaitingDeployment", token);
                await File.WriteAllTextAsync(Path.Combine(fixture, "full.release"), "release", token); await Success(full, token);
                await WaitState(fixture, sameId.OperationId, reply => reply.State == "Failed", token); // Expected version went stale, never silently rebased.
                var fresh = await Version(http, Id, token);
                Check(fresh.DllVersion == "1.1.0.0" && fresh.SingletonId != old.SingletonId &&
                    File.ReadAllText(Path.Combine(fixture, "plugins", Id, "user-state.txt")) == "final write before drain completes", "Real CLI did not update actual code/latest data");
                Check((await Version(http, "legacy-proof", token)).SingletonId == neighbor.SingletonId && await http.GetStringAsync("/api/health", token) == core,
                    "External update restarted core/neighbor");
                Check((await PluginMaintenanceClient.SendAsync(update, token)).State == "Succeeded" && (await Version(http, Id, token)).SingletonId == fresh.SingletonId,
                    "Exact request replay ran a second generation");
                Check((await PluginMaintenanceClient.SendAsync(update with { PackageHash = new string('A', 64) }, token)).State == "Rejected", "Different payload reused an accepted operation ID");
                var rejected = await Raw(fixture, JsonSerializer.SerializeToUtf8Bytes(new PluginMaintenanceRequest("Info", Path.Combine(fixture, "wrong-catalog")), PluginMaintenanceProtocol.Json), token);
                Check(rejected?.State == "Rejected", "Foreign catalog was accepted on this pipe");
                var injected = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new PluginMaintenanceRequest("Info", Catalog(fixture)), PluginMaintenanceProtocol.Json).TrimEnd('}') + ",\"command\":\"cmd.exe /c whoami\"}");
                Check(await Raw(fixture, injected, token) is null, "Unknown executable field accepted by strict frame parser");
                Check(await Raw(fixture, new byte[65537], token) is null, "Oversized maintenance frame accepted");
                Check((await Send(fixture, "Info", token)).State == "Available", "Malformed client stopped the maintenance server");
                cases.Add("real CLI killed during drain: host owns Shared lock, independent IDs parallel, same ID FIFO, full-update fairness, actual DLL/data/core/neighbor, exact replay");
                cases.Add("pipe strict protocol: foreign catalog, payload replay mismatch, unknown command and oversized frame refused; server survives");
            }

            var changed = await Fixture(root, "changed-source", binaryRoot, token);
            await using (var host = await StartHost(changed, token))
            {
                using var http = new HttpClient { BaseAddress = host.Url }; var before = await Version(http, Id, token);
                var full = StartFull(changed, "full"); await Wait(() => File.Exists(Path.Combine(changed, "full.entered")), token, full);
                var request = Update(changed, Guid.NewGuid()); await PluginMaintenanceClient.SendAsync(request, token);
                await WaitState(changed, request.OperationId, reply => reply.State == "WaitingDeployment", token);
                Check((await Version(http, Id, token)).SingletonId == before.SingletonId &&
                    (await Version(http, "legacy-proof", token)).DllVersion == "1.0.0.0" && (await http.GetAsync("/api/health", token)).IsSuccessStatusCode,
                    "Waiting for deployment admission must leave the old plugin, neighbor and core available");
                File.AppendAllText(Path.Combine(changed, "next/RuntimeFixture.dll"), "Owned source changed while queued");
                await File.WriteAllTextAsync(Path.Combine(changed, "full.release"), "release", token); await Success(full, token);
                var failed = await WaitState(changed, request.OperationId, reply => reply.State == "Failed", token);
                Check(failed.Phase == "Prepared" && (await Version(http, Id, token)).SingletonId == before.SingletonId, "Changed source was executed or stopped the old DLL");
                var newId = Update(changed, Guid.NewGuid()); await PluginMaintenanceClient.SendAsync(newId, token);
                await WaitState(changed, newId.OperationId, reply => reply.State == "Failed", token);
                await PluginMaintenanceClient.SendAsync(new("Recover", Catalog(changed), Id, request.OperationId, SessionId: Session), token);
                var recovered = await WaitState(changed, request.OperationId, reply => reply.State == "Recovered", token);
                Check(!recovered.RestartRequired && (await Version(http, Id, token)).SingletonId == before.SingletonId, "Pre-publication recovery restarted/mutated old execution");
                Check((await Send(changed, "Recover", token, request.OperationId)).State == "Recovered" &&
                    (await Version(http, Id, token)).SingletonId == before.SingletonId, "Exact recovery replay changed the original result/execution");
                cases.Add("selected source SHA changes while queued: rejected before stop, new UUID cannot bypass fence, addressed Recover abandons exact pending operation");
            }

            var interrupted = await Fixture(root, "host-killed", binaryRoot, token); var killedUpdate = Update(interrupted, Guid.NewGuid());
            var journal = Path.Combine(PluginUpdateStartupFence.StoreFor(Catalog(interrupted)), Id, killedUpdate.OperationId.ToString("N"), "update-state.json");
            var gate = Path.Combine(interrupted, "constructor");
            await using (var host = await StartHost(interrupted, token, new() { ["TODOGRAPH_FIXTURE_UPDATE_JOURNAL"] = journal, ["TODOGRAPH_FIXTURE_CONSTRUCTOR_GATE"] = gate }))
            {
                await PluginMaintenanceClient.SendAsync(killedUpdate, token);
                await Wait(() => File.Exists(gate + ".entered"), token, host.Child);
                Check(PluginPackageTransaction.Open(Catalog(interrupted), PluginUpdateStartupFence.StoreFor(Catalog(interrupted)), Id, killedUpdate.OperationId).Journal.Phase == PluginUpdatePhase.ExecutionPossible, "New constructor had no execution intent");
                host.Child.Kill(); await host.Child.Process.WaitForExitAsync(token);
            }
            var log = Path.Combine(interrupted, "restart-constructor.log");
            await using (var host = await StartHost(interrupted, token, new() { ["TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG"] = log }))
            {
                var status = await Send(interrupted, "Status", token, killedUpdate.OperationId);
                Check(status.State == "Interrupted" && status.Phase == "ExecutionPossible", "Lost host status guessed a retry-safe failure");
                Check((await PluginMaintenanceClient.SendAsync(killedUpdate, token)).State == "Interrupted", "Host restart replay ran executable code again");
                Check((await PluginMaintenanceClient.SendAsync(new("Recover", Catalog(interrupted), Id, killedUpdate.OperationId, SessionId: Session), token)).State == "Rejected", "Post-execution rollback was offered without data compatibility");
                using var http = new HttpClient { BaseAddress = host.Url };
                Check((await http.GetAsync($"/api/plugins/{Id}/projects/{Project}/version", token)).StatusCode == HttpStatusCode.NotFound &&
                    !File.ReadAllText(log).Contains(Id + "|"), "Startup fence executed the affected constructor/API");
                Check((await Version(http, "legacy-proof", token)).DllVersion == "1.0.0.0", "Interrupted operation blocked neighbor");
                cases.Add("host killed inside new constructor: durable receipt/status across restart, no replay/post-execution rollback, affected API fenced and neighbor available");
            }

            var restored = await Fixture(root, "restore-published", binaryRoot, token); var restoreRequest = Update(restored, Guid.NewGuid());
            var transaction = PluginPackageTransaction.Prepare(Catalog(restored), PluginUpdateStartupFence.StoreFor(Catalog(restored)), restoreRequest.OperationId, Id, "1.0.0", Path.Combine(restored, "previous"), Path.Combine(restored, "next"));
            transaction.CaptureQuiescedData(); transaction.MovePrevious(); transaction.Publish();
            PluginMaintenanceProtocol.Save(Path.Combine(PluginUpdateStartupFence.StoreFor(Catalog(restored)) + ".requests", Id, restoreRequest.OperationId.ToString("N") + ".json"),
                new PluginMaintenanceReceipt(1, restoreRequest, "Running", "Owned simulated pre-execution crash", DateTimeOffset.UtcNow));
            await using (var host = await StartHost(restored, token))
            {
                await Send(restored, "Recover", token, restoreRequest.OperationId);
                var recovered = await WaitState(restored, restoreRequest.OperationId, reply => reply.State == "Recovered", token);
                Check(recovered.RestartRequired && recovered.Phase == "Restored", "Published-file recovery did not explain the required explicit remap/restart");
            }
            await using (var host = await StartHost(restored, token))
            { using var http = new HttpClient { BaseAddress = host.Url }; Check((await Version(http, Id, token)).DllVersion == "1.0.0.0", "Explicit recovered startup failed"); }
            cases.Add("simulated Published interruption: external Recover restores exact original files, requires explicit restart and old HTTP returns afterwards");

            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, cases,
                authentication = "Actual same-user/elevation pipe connection; CurrentUserOnly on both BCL endpoints. Cross-account/elevation negative not impersonated by this fixture.",
                scope = "Owned host/CLI/PowerShell processes and real DLL/HTTP only. No installed package was changed." }, new JsonSerializerOptions { WriteIndented = true }), token);
            Console.WriteLine("PASS external scoped maintenance: " + cases.Count + " scenario groups. " + root);
        }
        catch (Exception error)
        {
            var diagnostics = error + "\n" + string.Join("\n", Children.Select(child => child.Output.Length > 5000 ? child.Output[^5000..] : child.Output));
            await File.WriteAllTextAsync(Path.Combine(root, "failure.txt"), diagnostics, CancellationToken.None);
            Console.Error.WriteLine(diagnostics); throw;
        }
        finally
        {
            foreach (var child in Children) child.Kill();
            foreach (var child in Children) { await child.Process.WaitForExitAsync(CancellationToken.None); child.Process.Dispose(); }
        }
    }

    internal static async Task ServeAsync(string fixture)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddConsole().AddFilter((category, level) => category == "TodoGraph.Plugins.Host.PluginMaintenanceServer" && level >= LogLevel.Debug);
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, Path.Combine(fixture, "data"))); builder.Services.AddSingleton<IPluginProjectSettings>(new Settings());
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, Catalog(fixture), logs.CreateLogger("Plugins"));
        catalog.AddPluginMaintenance(builder.Services, Path.Combine(fixture, "workspace/scripts/invoke-verify.ps1"));
        await using var app = builder.Build(); catalog.Map(app); var instance = Guid.NewGuid(); app.MapGet("/api/health", () => Results.Json(new { instance, process = Environment.ProcessId }));
        await app.StartAsync(token); PluginMaintenanceProtocol.Save(Path.Combine(fixture, "ready.json"), new { url = app.Urls.Single(), pid = Environment.ProcessId });
        while (!File.Exists(Path.Combine(fixture, "stop"))) await Task.Delay(50, token);
        await app.StopAsync(token);
    }

    private static async Task<string> Fixture(string root, string name, string binaries, CancellationToken token)
    {
        var fixture = DurableRuntimeScenario.Fixture(root, name, binaries);
        DurableRuntimeScenario.Package(Path.Combine(binaries, "worker"), Path.Combine(fixture, "previous-worker"), "worker-proof", "1.0.0");
        DurableRuntimeScenario.Package(Path.Combine(binaries, "worker-v2"), Path.Combine(fixture, "next-worker"), "worker-proof", "1.1.0");
        var target = Path.Combine(fixture, "plugins/worker-proof"); Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(fixture, "previous-worker"))) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        await File.WriteAllTextAsync(Path.Combine(target, PluginInstallation.FileName), "{\"projectId\":null,\"projectName\":null}", token);
        Directory.CreateDirectory(Path.Combine(fixture, "workspace/scripts")); Directory.CreateDirectory(Path.Combine(fixture, "workspace/artifacts"));
        foreach (var file in new[] { "workspace-lock.ps1", "wish-lock-lifecycle.ps1", "invoke-verify.ps1", "invoke-update.ps1" })
            File.Copy(Path.GetFullPath(Path.Combine("scripts", file)), Path.Combine(fixture, "workspace/scripts", file));
        return fixture;
    }
    private static string Catalog(string fixture) => Path.Combine(fixture, "plugins");
    private static PluginMaintenanceRequest Update(string fixture, Guid operation, string id = Id, string previous = "previous", string next = "next") =>
        new("Update", Catalog(fixture), id, operation, "1.0.0", Path.Combine(fixture, previous), Path.Combine(fixture, next), PluginPackageTree.Read(Path.Combine(fixture, previous)).Fingerprint,
            PluginPackageTree.Read(Path.Combine(fixture, next)).Fingerprint, Session);
    private static Task<PluginMaintenanceReply> Send(string fixture, string action, CancellationToken token, Guid operation = default, string id = Id) =>
        PluginMaintenanceClient.SendAsync(new(action, Catalog(fixture), action == "Info" ? null : id, operation, SessionId: Session), token);
    private static async Task<PluginMaintenanceReply> WaitState(string fixture, Guid operation, Func<PluginMaintenanceReply, bool> predicate, CancellationToken token, string id = Id)
    {
        PluginMaintenanceReply? last = null;
        await Wait(async () => { last = await Send(fixture, "Status", token, operation, id); return predicate(last); }, token);
        return last!;
    }
    private static Task Wait(Func<bool> condition, CancellationToken token, OwnedChild? child = null) => Wait(() => Task.FromResult(condition()), token, child);
    private static async Task Wait(Func<Task<bool>> condition, CancellationToken token, OwnedChild? child = null)
    {
        var until = DateTime.UtcNow.AddSeconds(35);
        while (!await condition())
        {
            if (child?.Process.HasExited == true || DateTime.UtcNow > until) throw new Exception("Owned fixture condition not reached. " + child?.Output);
            await Task.Delay(40, token);
        }
    }
    private static async Task<VersionView> Version(HttpClient http, string id, CancellationToken token) =>
        await http.GetFromJsonAsync<VersionView>($"/api/plugins/{id}/projects/{Project}/version", token) ?? throw new Exception("Empty response");
    private static OwnedChild StartClient(string fixture, PluginMaintenanceRequest request)
    {
        return Start("dotnet", [AppHost(), "plugin-maintenance", "--action", "Update", "--plugin-id", request.PluginId!,
            "--operation-id", request.OperationId.ToString("D"), "--expected-version", "1.0.0", "--previous-package", request.PreviousPackagePath!, "--package", request.PackagePath!, "--session-id", Session],
            new() { ["TODOGRAPH_PLUGINS"] = Catalog(fixture), ["TODO_GRAPH_DB"] = Path.Combine(fixture, "client-must-not-create.db") });
    }
    private static string AppHost() => Path.GetFullPath("src/AppHost/bin/Release/net10.0/TodoGraph.Api.dll");
    private static async Task<RunningHost> StartHost(string fixture, CancellationToken token, Dictionary<string, string>? environment = null)
    {
        foreach (var file in new[] { "ready.json", "stop" }) if (File.Exists(Path.Combine(fixture, file))) File.Delete(Path.Combine(fixture, file)); // Owned prior run's markers only.
        var child = Start("dotnet", [typeof(MaintenanceScenario).Assembly.Location, "--maintenance-host", fixture], environment);
        await Wait(() => File.Exists(Path.Combine(fixture, "ready.json")), token, child);
        using var ready = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture, "ready.json")));
        return new(fixture, child, new Uri(ready.RootElement.GetProperty("url").GetString()!));
    }
    private static OwnedChild StartFull(string fixture, string gate)
    {
        static string Q(string value) => "'" + value.Replace("'", "''") + "'";
        var command = $"[IO.File]::WriteAllText({Q(Path.Combine(fixture, gate + ".entered"))}, 'owned'); while (-not (Test-Path -LiteralPath {Q(Path.Combine(fixture, gate + ".release"))})) {{ Start-Sleep -Milliseconds 25 }}";
        var invocation = $"$ErrorActionPreference='Stop'; & {Q(Path.Combine(fixture, "workspace/scripts/invoke-update.ps1"))} -SessionId {Q(Session)} -Command {Q(command)}; exit $LASTEXITCODE";
        return Start("powershell.exe", ["-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(invocation))], clearWrappers: true);
    }
    private static OwnedChild Start(string file, string[] args, Dictionary<string, string>? environment = null, bool clearWrappers = false)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        if (clearWrappers) foreach (var key in new[] { "BOY_SCOUT_VERIFY_SESSION", "BOY_SCOUT_UPDATE_SESSION", "BOY_SCOUT_PLUGIN_UPDATE_SESSION", "BOY_SCOUT_PLUGIN_UPDATE_ID" }) start.Environment.Remove(key);
        if (environment is not null) foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
        var child = new OwnedChild(Process.Start(start)!); Children.Add(child); return child;
    }
    private static async Task Success(OwnedChild child, CancellationToken token)
    { await child.Process.WaitForExitAsync(token); Check(child.Process.ExitCode == 0, child.Output); }
    private static async Task<PluginMaintenanceReply?> Raw(string fixture, byte[] payload, CancellationToken token)
    {
        await using var pipe = new NamedPipeClientStream(".", PluginMaintenanceProtocol.PipeName(Catalog(fixture)), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(token); var size = BitConverter.GetBytes(payload.Length); await pipe.WriteAsync(size, token);
        try { await pipe.WriteAsync(payload, token); await pipe.FlushAsync(token); return await PluginMaintenanceProtocol.ReadAsync<PluginMaintenanceReply>(pipe, token); }
        catch (IOException) { return null; }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class OwnedChild
    {
        internal Process Process { get; }
        private readonly StringBuilder output = new();
        internal string Output { get { lock (output) return output.ToString(); } }
        internal OwnedChild(Process process)
        {
            Process = process;
            process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
        }
        internal void Kill() { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
    }
    private sealed record RunningHost(string Root, OwnedChild Child, Uri Url) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (Child.Process.HasExited) return;
            await File.WriteAllTextAsync(Path.Combine(Root, "stop"), "owned fixture stop");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await Child.Process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { Child.Kill(); await Child.Process.WaitForExitAsync(); }
        }
    }
}
