using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;
using TodoGraph.Plugins.Host;

internal static class RetirementRecoveryRestartScenario
{
    private const string First = "isolated-proof", Second = "replacement-proof";
    internal static async Task RunAsync(string binaryRoot)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var root = Path.Combine(Path.GetFullPath(binaryRoot), "retirement-recovery-" + Guid.NewGuid().ToString("N"));
        foreach (var mode in new[] { "fenced", "live-generation", "missing-evidence", "malformed-claim", "missing-policy" })
        {
            var folder = Path.Combine(root, mode); var plugins = Path.Combine(folder, "plugins"); var artifacts = Path.Combine(folder, "workspace", "artifacts");
            Directory.CreateDirectory(artifacts); var scripts = Path.Combine(folder, "workspace", "scripts"); Directory.CreateDirectory(scripts);
            foreach (var name in new[] { "invoke-verify.ps1", "workspace-lock.ps1" }) File.WriteAllText(Path.Combine(scripts, name), "# Own inert fixture only");
            foreach (var (id, source) in new[] { (First, "v1"), (Second, "replacement-proof") })
            {
                var target = Path.Combine(plugins, id); Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(Path.Combine(binaryRoot, source))) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
                File.WriteAllText(Path.Combine(target, "plugin.json"), JsonSerializer.Serialize(new
                { id, name = "Own recovery fixture", version = "1.0.0", apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", exports = Array.Empty<string>(), contributions = Array.Empty<object>() }));
                File.WriteAllText(Path.Combine(target, ".todograph-installation.json"), "{\"projectId\":null,\"projectName\":null}");
            }
            var operation = Guid.NewGuid(); var session = "own-retirement-recovery-proof";
            var request = new PluginMaintenanceRequest("RestartPrepare", plugins, First, operation, ExpectedVersion: "1.0.0", SessionId: session, SecondPluginId: Second, SecondExpectedVersion: "1.0.0");
            // Produce a real native prepared receipt in the preceding host, not a forged JSON receipt.
            await using (var first = Build())
            {
                await first.StartAsync(token);
                using var deployment = Lease("todograph-update.lock"); using var verify = Lease("build-test.lock");
                Check((await Send(request)).State == "RestartPreparing", "Original native prepare refused");
                Check((await Terminal()).State == "RestartPrepared", "Original host did not prepare pair");
                await first.StopAsync(token);
            }
            var marker = Path.Combine(PluginUpdateStartupFence.StoreFor(plugins) + ".retirements", "pairs", First, Second, operation.ToString("N"));
            if (mode is "fenced" or "malformed-claim" or "missing-policy") Directory.CreateDirectory(marker);
            if (mode == "malformed-claim")
            {
                var claim = Directory.CreateDirectory(Path.Combine(PluginUpdateStartupFence.StoreFor(plugins) + ".retirements", "claims", First)).FullName;
                File.WriteAllText(Path.Combine(claim, operation.ToString("N") + ".json"), "not JSON");
            }
            await using (var second = Build(registerPolicy: mode != "missing-policy"))
            {
                await second.StartAsync(token); var runtime = second.Services.GetRequiredService<IsolatedPluginRuntime>();
                if (mode == "live-generation") Directory.CreateDirectory(marker); // Existing slots must not become recoverable by a late marker.
                var recovery = request with { Action = "RestartRecoverPrepare" };
                Check((await Send(new("RestartStatus", plugins, OperationId: operation))).State == "RestartInterrupted", "Previous host receipt pretended to remain live admission");
                Check((await Send(recovery)).State == "Rejected", "Missing actual updater leases admitted retirement recovery");
                using var deployment = Lease("todograph-update.lock"); using var verify = Lease("build-test.lock");
                Check((await Send(recovery with { OperationId = Guid.NewGuid() })).State == "Rejected", "A new UUID pretended to recover the original receipt");
                Check((await Send(recovery with { SecondExpectedVersion = "8.0.0" })).State == "Rejected", "Changed original pair/version entered recovery");
                Check((await Send(recovery)).State == "RestartPreparing", "Original addressed recovery was not accepted for validation");
                var result = await Terminal();
                if (mode == "fenced")
                {
                    Check(result.State == "RestartPrepared", "Fenced pair recovery admission failed: " + result.Message);
                    Check(runtime.Read(First) is null && runtime.Read(Second) is null && Directory.Exists(marker), "Recovery started a generation or removed startup evidence");
                    Check((await Send(recovery)).State == "RestartPrepared", "Recovery replay did not read the original result");
                    Check((await Send(new("RestartCancel", plugins, OperationId: operation, SessionId: session))).State == "RestartCancelling", "Addressed recovery cancellation refused");
                    Check((await Terminal()).State == "RestartCancelled" && runtime.Read(First) is null && runtime.Read(Second) is null && Directory.Exists(marker), "Cancel reactivated a fenced generation");
                }
                else
                {
                    Check(result.State == "RestartFailed", mode + ": unsafe recovery was admitted");
                    if (mode is "live-generation" or "missing-evidence")
                        Check(runtime.Read(First)?.State == "Running" && runtime.Read(Second)?.State == "Running", "Refused recovery disturbed an existing generation");
                }
                await second.StopAsync(token);
            }
            Console.WriteLine("PASS native retirement recovery restart " + mode + ": original actual receipt / two own leases / no application commands");

            WebApplication Build(bool registerPolicy = true)
            {
                var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
                builder.Services.AddSingleton<IPluginProjectContext>(new Context(folder)); builder.Services.AddSingleton<IPluginProjectSettings>(new Settings());
                if (registerPolicy) builder.Services.AddSingleton<IPluginRestartApplicationAdmission, NoApplicationsRestartAdmission>();
                var catalog = PluginCatalog.Discover(builder.Services, plugins, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
                catalog.AddPluginMaintenance(builder.Services, Path.Combine(scripts, "invoke-verify.ps1"));
                var app = builder.Build(); catalog.Map(app); return app;
            }
            FileStream Lease(string name)
            {
                var stream = new FileStream(Path.Combine(artifacts, name), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                JsonSerializer.Serialize(stream, new { sessionId = session, mode = "Exclusive" }); stream.Flush(true); return stream;
            }
            async Task<PluginMaintenanceReply> Send(PluginMaintenanceRequest input) => await PluginMaintenanceClient.SendAsync(input, token);
            async Task<PluginMaintenanceReply> Terminal()
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
                PluginMaintenanceReply reply;
                do { await Task.Delay(20, timeout.Token); reply = await PluginMaintenanceClient.SendAsync(new("RestartStatus", plugins, OperationId: operation), timeout.Token); }
                while (reply.State is "RestartPreparing" or "RestartCancelling");
                return reply;
            }
        }
        File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        { passed = true, actualNativePipeAndPriorHostReceipt = true, absentGenerationsRequired = true, pendingPairAndVersionsRequired = true, missingLocksRefused = true, cancellationKeepsFence = true, productionTouched = false }));
        Console.WriteLine("PASS own two-host/native retirement recovery admission: " + root);
    }
    private static void Check(bool value, string error) { if (!value) throw new Exception(error); }
    private sealed class Context(string directory) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(directory);
        public Task DemandIdleAsync(Guid project, string path, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Settings : IPluginProjectSettings
    {
        public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task SetEnabledAsync(Guid project, string id, bool enabled, CancellationToken token) => Task.CompletedTask;
    }
}
