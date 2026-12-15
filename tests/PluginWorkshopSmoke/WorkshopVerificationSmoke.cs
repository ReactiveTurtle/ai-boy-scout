using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using TodoGraph.Api.Workshop;
using TodoGraph.Domain.Projects;
using TodoGraph.Application.Projects;
using ModuleContracts.Inbox;

internal static class WorkshopVerificationSmoke
{
    public static async Task RunHostWaitAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "host-wait-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "owned"); var directory = Path.Combine(root, "plugins/long-check"); Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), """{"id":"long-check","name":"Owned delayed check","version":"1.0.0","apiVersion":1,"contributions":[],"dependencies":[],"assembly":"Check.Plugin.dll"}""", token);
        var project = Project.Create("Owned host wait", root);
        var owners = new WorkshopOwners(new Projects(project), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = Path.GetFullPath(".") }).Build());
        var catalog = new WorkshopPluginCatalog(owners); var plugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "long-check");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        var journal = Path.Combine(output, "receipts");
        await using var tools = new WorkshopFileTools(catalog, journal, _ => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            async (id, selected, snapshot, receipts, current, ct) =>
            {
                calls++; started.TrySetResult(); await release.Task.WaitAsync(ct); await current(ct);
                var report = new WorkshopVerificationReport(id, selected.Key, selected.Name, snapshot.Revision, "Passed", "Owned host-wait completion", [], ["Controlled delayed runner, not a real compiler."], "");
                Directory.CreateDirectory(Path.Combine(receipts, "checks"));
                await File.WriteAllTextAsync(Path.Combine(receipts, "checks", id.ToString("N") + "-view.json"), JsonSerializer.Serialize(report, WorkshopVerification.Json), ct);
                return report;
            });
        int offset = 0;
        do { var page = JsonSerializer.SerializeToNode(await tools.RulesAsync(plugin.OwnerId, token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
        await using var mcp = new WorkshopClientMcp("owned-fixture", "ses_host_wait_fixture", tools, token);
        var id = Guid.NewGuid();
        var parameters = new JsonObject { ["name"] = "plugin_verify", ["arguments"] = new JsonObject { ["requestId"] = id.ToString(), ["key"] = plugin.Key }, ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "ses_host_wait_fixture" } };
        try
        {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
            var response = mcp.CallAsync(parameters, caller.Token);
            await Task.WhenAny(response, started.Task).WaitAsync(token);
            if (response.IsCompleted && (await response)["isError"]!.GetValue<bool>()) throw new Exception("Controlled verifier did not start: " + (await response).ToJsonString());
            await started.Task.WaitAsync(token);
            var winner = await Task.WhenAny(response, Task.Delay(500, token));
            Check(winner == response, "MCP verification must acknowledge before a delayed queue/runner finishes; one open tool reply must not own the wait");
            var queued = await response;
            Check(queued["isError"]!.GetValue<bool>() == false, "An admitted host wait is progress, not an MCP tool error");
            var receipt = JsonNode.Parse(queued["content"]![0]!["text"]!.GetValue<string>())!;
            Check(receipt["state"]!.GetValue<string>() == "Pending" && calls == 1 && !release.Task.IsCompleted, "Durable pending acknowledgement precedes real verification completion");
            Check(WorkshopVerification.Reports(journal).Single().Status == "Queued", "Queued view is durable before the pending acknowledgement");
            caller.Cancel();
            Check(calls == 1 && !release.Task.IsCompleted, "Individual MCP caller cancellation does not own or restart admitted host work");
            var replay = await mcp.CallAsync(parameters.DeepClone(), token);
            Check(!replay["isError"]!.GetValue<bool>() && calls == 1, "Exact pending replay never starts another runner");
            var mismatch = parameters.DeepClone(); mismatch["arguments"]!["key"] = "other-package";
            Check((await mcp.CallAsync(mismatch, token))["isError"]!.GetValue<bool>() && calls == 1, "Changed arguments cannot reuse an active verification ID");
            await tools.FilesAsync(plugin.Key, "", token);
            await Denied(() => tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Plugin.cs", "absent", "// cannot change while checking", token));
            var waiting = tools.WaitForVerificationAsync(token);
            Check(!waiting.IsCompleted, "The host, not another paid model prompt, waits for the runner");
            release.TrySetResult();
            Check((await waiting)?.CanContinue == true && calls == 1, "The real saved result resumes the original host workflow");
            Check(await tools.WaitForVerificationAsync(token) is null, "A consumed host result never triggers a continuation loop");
            var terminal = await mcp.CallAsync(parameters.DeepClone(), token);
            Check(JsonNode.Parse(terminal["content"]![0]!["text"]!.GetValue<string>())!["state"]!.GetValue<string>() == "Completed" && calls == 1, "Completed receipt replay does not reexecute");
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await WorkshopMcpHostWaitSmoke.RunAsync(tools, plugin.Key, () => release.TrySetResult(), token);
            Check(calls == 2, "Real owned WebSocket handshake/call/ping keeps the verifier lifecycle separate");
        }
        finally { release.TrySetResult(); }
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopJournal = Path.Combine(output, "stop-receipts");
        await using (var stopping = new WorkshopFileTools(catalog, stopJournal, _ => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            async (checkId, selected, snapshot, receipts, current, ct) =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); throw new Exception("Unreachable"); }
                catch (OperationCanceledException)
                {
                    await Persist(receipts, new(checkId, selected.Key, selected.Name, snapshot.Revision, "Interrupted", "Owned cancelled host job", [], [], ""));
                    cancelled.TrySetResult(); throw;
                }
            }))
        {
            await ReadOwner(stopping);
            var stopId = Guid.NewGuid();
            Check((await stopping.QueueVerificationAsync(stopId, plugin.Key, token)).State == "Pending", "Stop fixture is durably admitted");
            await stopping.DisposeAsync();
            Check(cancelled.Task.IsCompleted && WorkshopVerification.Reports(stopJournal).Single().Status == "Interrupted" && TodoGraph.PluginSupport.MutationJournal.Read(Path.Combine(stopJournal, "checks"), stopId)!.State == "Unknown", "Dispose cancels and DRAINS its runner; interrupted receipt stays fenced");
        }
        foreach (var knownWaiting in new[] { false, true })
        {
            var recoveryJournal = Path.Combine(output, knownWaiting ? "recover-waiting" : "recover-unknown");
            Directory.CreateDirectory(Path.Combine(recoveryJournal, "checks"));
            var recoveryId = Guid.NewGuid(); var snapshot = await WorkshopPackageSnapshot.CaptureAsync(plugin, token); var recoveryCalls = 0;
            await Persist(recoveryJournal, new(recoveryId, plugin.Key, plugin.Name, snapshot.Revision, knownWaiting ? "Waiting" : "Queued", "Owned saved check", [], [], "", knownWaiting ? 123 : null));
            await File.WriteAllTextAsync(Path.Combine(recoveryJournal, "checks", recoveryId.ToString("N") + ".json"), JsonSerializer.Serialize(new { requestId = recoveryId, payload = JsonSerializer.Serialize(new { key = plugin.Key }, WorkshopVerification.Json), state = "Pending", message = (string?)null, result = (object?)null }, WorkshopVerification.Json), token);
            await using var recovered = new WorkshopFileTools(catalog, recoveryJournal, _ => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
                async (checkId, selected, currentSnapshot, receipts, current, ct) =>
                {
                    recoveryCalls++;
                    var report = new WorkshopVerificationReport(checkId, selected.Key, selected.Name, currentSnapshot.Revision, "Passed", "Owned exact Waiting recovery", [], [], "");
                    await Persist(receipts, report); return report;
                });
            var feedback = await recovered.WaitForVerificationAsync(token);
            Check(feedback?.CanContinue == knownWaiting && recoveryCalls == 0, "Recovery only observes durable evidence; it never auto-runs an unknown or waiting check");
            if (knownWaiting)
            {
                Check(feedback!.Instructions.Contains(recoveryId.ToString()) && feedback.Instructions.Contains("owner_rules"), "Known Waiting recovery supplies exact identity and requires rules before the replay");
                await ReadOwner(recovered);
                await recovered.QueueVerificationAsync(recoveryId, plugin.Key, token);
                Check((await recovered.WaitForVerificationAsync(token))?.CanContinue == true && recoveryCalls == 1, "Only the exact known Waiting/snapshot resumes through the existing fenced path");
            }
            else Check(WorkshopVerification.Reports(recoveryJournal).Single().Status == "Queued", "Unknown recovery did not rewrite or rerun the original journal");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, rapidMcpAcknowledgement = true, calls, controlledRunner = true }, WorkshopVerification.Json), token);
        Console.WriteLine("PASS host-owned verification wait: fast MCP acknowledgement while runner remains blocked. " + output);

        async Task ReadOwner(WorkshopFileTools target)
        {
            int next = 0;
            do { var page = JsonSerializer.SerializeToNode(await target.RulesAsync(plugin.OwnerId, token, next))!; if (page["nextOffset"] is null) break; next = page["nextOffset"]!.GetValue<int>(); } while (true);
        }
        static async Task Persist(string receipts, WorkshopVerificationReport report)
        {
            Directory.CreateDirectory(Path.Combine(receipts, "checks"));
            await File.WriteAllTextAsync(Path.Combine(receipts, "checks", report.RequestId.ToString("N") + "-view.json"), JsonSerializer.Serialize(report, WorkshopVerification.Json));
        }
    }

    public static async Task RunPartialAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var platform = Path.GetFullPath(".");
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "partial-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "owned"); var directory = Path.Combine(root, "plugins/dependent"); Directory.CreateDirectory(directory);
        var project = Project.Create("Owned partial verifier", root);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), """
            {"id":"dependent","name":"Dependent fixture","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"Dependent.Plugin.dll","dependencies":["application-launch"],"contributions":[{"slot":"page","entry":"ui/main.js","element":"dependent-fixture"}]}
            """, token);
        Directory.CreateDirectory(Path.Combine(directory, "ui"));
        await File.WriteAllTextAsync(Path.Combine(directory, "ui/main.js"), "import {PluginWidget,html} from 'todograph:ui/sdk.mjs'; customElements.define('dependent-fixture', class extends PluginWidget { render(){return html`Owned fixture`;} });", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "Plugin.cs"), """
            using ModuleContracts.Plugins;
            public sealed class DependentPlugin : ITodoGraphPlugin
            {
                public void ConfigureServices(IServiceCollection services) { }
                public void MapEndpoints(IEndpointRouteBuilder endpoints) { endpoints.MapGet("/health", () => "not executed"); }
            }
            """, token);
        var projectFile = Path.Combine(directory, "Dependent.Plugin.csproj");
        const string supportedProject = """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable></PropertyGroup>
            <ItemGroup><Reference Include="ModuleContracts"><HintPath>$(TodoGraphSdkDirectory)/ModuleContracts.dll</HintPath><Private>false</Private></Reference>
            <None Update="plugin.json;README.md;scripts/**/*.ps1;ui/**/*.js;ui/**/*.scss;workshop.checks.json" CopyToPublishDirectory="PreserveNewest" /></ItemGroup></Project>
            """;
        await File.WriteAllTextAsync(projectFile, supportedProject, token);
        var inbox = new SetupInbox { ReplyText = "Продолжить", Restore = () => { } };
        var owners = new WorkshopOwners(new Projects(project), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = platform }).Build());
        var catalog = new WorkshopPluginCatalog(owners);
        var plugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "dependent");
        var runner = new WorkshopVerification(platform, inbox, "owned-partial-fixture", withinVerificationFixture: true);
        var calls = 0;
        var report = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, "receipts"), _ => { calls++; return Task.CompletedTask; }, token);
        Check(report.Status == "Blocked", "Partial compile is never a runtime PASS");
        Check(report.Checks.Any(check => check.Name == "Сборка интерфейса" && check.Passed) && report.Checks.Any(check => check.Name == "Компиляция серверной части без project hooks" && check.Passed), "Dependent plugin must actually compile UI and backend before reporting its runtime limitation: " + JsonSerializer.Serialize(report));
        Check(!report.Checks.Any(check => check.Name.Contains("HTTP")) && !Directory.GetFiles(output, "engine.json", SearchOption.AllDirectories).Any(), "No dependent runtime/container was executed");
        Check(inbox.Published == 0 && report.InboxRequestId is null && report.SetupMessage is null, "An unsupported runtime fixture is not a missing setup or another request to continue");
        Check(report.Message.Contains("application-launch") && report.Limits.Any(limit => limit.Contains("runtime", StringComparison.OrdinalIgnoreCase)), "Exact dependency and unverified runtime are visible");
        await File.WriteAllTextAsync(projectFile, supportedProject.Replace("<IsPackable>false</IsPackable>", "<IsPackable>$(UntrustedPackOption)</IsPackable>"), token);
        var invalidPack = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, "invalid-pack-receipts"), _ => Task.CompletedTask, token);
        Check(invalidPack.Status == "Failed" && invalidPack.Diagnostics.Contains("IsPackable requires a literal true/false"), "Pack metadata is data-only: no MSBuild expansion/evaluation or arbitrary property execution");
        foreach (var (name, projectText, diagnostic) in new[]
        {
            ("foreign-reference", supportedProject.Replace("Include=\"ModuleContracts\"", "Include=\"ForeignLibrary\""), "Unsupported SDK Reference"),
            ("foreign-hint", supportedProject.Replace("$(TodoGraphSdkDirectory)/ModuleContracts.dll", "../outside/ModuleContracts.dll"), "Unsupported SDK Reference"),
            ("conditional-reference", supportedProject.Replace("<Private>false</Private>", "<Private Condition=\"'x' == 'x'\">false</Private>"), "Unsupported SDK Reference"),
            ("publication-expansion", supportedProject.Replace("plugin.json;README.md;", "$(OutsideFiles);"), "Unsupported publication metadata"),
            ("publication-traversal", supportedProject.Replace("plugin.json;README.md;", "../outside.txt;"), "Unsupported publication metadata")
        })
        {
            await File.WriteAllTextAsync(projectFile, projectText, token);
            var rejected = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, name + "-receipts"), _ => Task.CompletedTask, token);
            Check(rejected.Status != "Passed" && rejected.Diagnostics.Contains(diagnostic) && !rejected.Checks.Any(check => check.Name.Contains("серверной")), "Unsafe project input rejected before backend compilation: " + name);
        }
        await File.WriteAllTextAsync(projectFile, supportedProject, token);
        await using (var authoring = new WorkshopFileTools(catalog, Path.Combine(output, "receipts"), _ => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, runner.RunAsync))
        {
            int offset = 0;
            var deliveredRules = new System.Text.StringBuilder();
            do { var page = JsonSerializer.SerializeToNode(await authoring.RulesAsync(plugin.OwnerId, token, offset))!; deliveredRules.Append(page["text"]!.GetValue<string>()); if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
            Check(deliveredRules.ToString().Contains("HintPath не вычисляется") && deliveredRules.ToString().Contains("ModuleContracts"), "The actual pre-write owner_rules stream explains the fixed SDK declaration and its no-evaluation boundary");
            var source = JsonSerializer.SerializeToNode(await authoring.ReadAsync(plugin.Key, "Plugin.cs", 0, 8192, token))!;
            await authoring.WriteAsync(Guid.NewGuid(), plugin.Key, "Plugin.cs", source["revision"]!.GetValue<string>(), source["text"]!.GetValue<string>(), token);
            var feedback = await authoring.CompletionFeedbackAsync(token);
            Check(feedback is not null && feedback.Contains("Blocked") && feedback.Contains(report.Message) && !feedback.Contains("выполни plugin_verify"), "A concrete runtime blocker must be passed to the same executor as Blocked, not a generic demand to reverify forever: " + feedback);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "Plugin.cs"), "public class Broken { int x = ; }", token);
        var failed = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, "failed-receipts"), _ => Task.CompletedTask, token);
        Check(failed.Status == "Failed" && failed.Diagnostics.Contains("error CS1525"), "Compiler diagnostics precede runtime blocker so the same agent can fix source");
        Check(inbox.Published == 0, "Source failures never request dependency approval");
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var timeoutInbox = new SetupInbox { PublishTimeout = true };
        WorkshopVerificationReport timeoutReport;
        var timeoutId = Guid.NewGuid();
        try
        {
            Environment.SetEnvironmentVariable("PATH", "C:\\Windows\\System32");
            var timeoutRunner = new WorkshopVerification(platform, timeoutInbox, "owned-timeout-fixture", withinVerificationFixture: true);
            timeoutReport = await timeoutRunner.RunAsync(timeoutId, plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, "timeout-receipts"), _ => Task.CompletedTask, token);
        }
        finally { Environment.SetEnvironmentVariable("PATH", originalPath); }
        Check(timeoutReport.Status == "Unknown" && timeoutReport.InboxRequestId is null && timeoutInbox.Published == 1, "AInbox publication timeout returns an explicit unknown delivery, not a thrown executor failure or false wait");
        Check(timeoutReport.Message.Contains("workshop-check-" + timeoutId.ToString("N")) && !timeoutReport.Message.StartsWith("Публикуем") && timeoutReport.SetupMessage is not null, "Timeout preserves exact external ID, request contents and recovery instead of an endless publishing status");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, compileOnly = true, runtimeVerified = false, installed = false, authorityChecks = calls, report, failed, timeoutReport }, WorkshopVerification.Json), token);
        Console.WriteLine("PASS dependent partial verifier: real UI/backend compile, compiler diagnostics, no runtime PASS/execution or false setup request. " + output);
    }

    public static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var platform = Path.GetFullPath(".");
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "verification-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "owned source"); var directory = Path.Combine(root, "plugins/verified"); Directory.CreateDirectory(directory);
        var project = Project.Create("Owned verifier fixture", root); var projects = new Projects(project);
        var owners = new WorkshopOwners(projects, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = platform }).Build());
        var catalog = new WorkshopPluginCatalog(owners); var journal = Path.Combine(output, "receipts");
        var manifest = """{"id":"verified","name":"Проверяемый плагин","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"Verified.Plugin.dll","dependencies":[],"contributions":[{"slot":"page","entry":"ui/main.js","element":"verified-element"}]}""";
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), manifest, token);
        await File.WriteAllTextAsync(Path.Combine(directory, "Verified.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/><ProjectReference Include="../../../Modules/Contracts/ModuleContracts.csproj"/></ItemGroup></Project>""", token);
        Directory.CreateDirectory(Path.Combine(directory, "Web"));
        await File.WriteAllTextAsync(Path.Combine(directory, "Web/main.mjs"), "import { PluginWidget, html } from 'todograph:ui/sdk.mjs'; import { css, unsafeCSS } from 'lit'; import styles from './styles.scss'; customElements.define('verified-element', class extends PluginWidget { static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`]; render() { return html`Проверка`; } });", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "Web/styles.scss"), "@use 'todograph:tokens' as *; :host { font-size: $text-body; color: $ink; }", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "package.json"), """{"scripts":{"pretest":"THIS MUST NEVER EXECUTE","build":"THIS MUST NEVER EXECUTE"}}""", token);
        await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), """{"requests":[{"path":"/api/plugins/verified/health","status":200,"contains":"sandbox-ok"}]}""", token);
        var plugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "verified");
        var runner = new WorkshopVerification(platform, null, null, withinVerificationFixture: true); var calls = 0; var live = true;
        await using var tools = new WorkshopFileTools(catalog, journal, ct => live ? Task.FromResult<IDisposable>(new Nothing()) : throw new UnauthorizedAccessException("Revoked fixture"),
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            async (id, selected, snapshot, receipts, current, ct) => { calls++; return await runner.RunAsync(id, selected, snapshot, receipts, current, ct); });
        await Denied(() => tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token));
        var offset = 0;
        do { var page = JsonSerializer.SerializeToNode(await tools.RulesAsync(plugin.OwnerId, token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
        var manifestRead = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "plugin.json", 0, 8192, token))!;
        var isolatedManifest = JsonNode.Parse(manifest)!.AsObject(); isolatedManifest["runtimeMode"] = "isolated-v1";
        isolatedManifest["exports"] = new JsonArray("assignment-guard");
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Plugin.cs", "absent", "using ModuleContracts.Plugins; public sealed class ProbeStub : ITodoGraphPlugin { public void ConfigureServices(IServiceCollection services) { } public void MapEndpoints(IEndpointRouteBuilder endpoints) { } }", token);
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "plugin.json", manifestRead["revision"]!.GetValue<string>(), isolatedManifest.ToJsonString(), token);
        var isolatedCheck = Result(await tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token));
        Check(isolatedCheck["status"]!.GetValue<string>() == "Blocked" && isolatedCheck["message"]!.GetValue<string>().Contains("assignment-guard") &&
            isolatedCheck["checks"]!.AsArray().Any(check => check!["name"]!.GetValue<string>() == "Компиляция серверной части без project hooks" && check["passed"]!.GetValue<bool>()) &&
            !isolatedCheck["checks"]!.AsArray().Any(check => check!["name"]!.GetValue<string>().Contains("6 выгруженных")), "Bounded verifier must compile but not report runtime PASS for guard exports without a capability fixture: " + isolatedCheck);
        var isolatedRead = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "plugin.json", 0, 8192, token))!;
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "plugin.json", isolatedRead["revision"]!.GetValue<string>(), manifest, token);
        var stubRead = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "Plugin.cs", 0, 8192, token))!;
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Plugin.cs", stubRead["revision"]!.GetValue<string>(), "public sealed class Broken { public void Test() { var value = ; } }", token);
        Check(await tools.CompletionFeedbackAsync(token) is not null, "Host rejects premature readiness");
        var first = Guid.NewGuid(); var failed = await tools.VerifyAsync(first, plugin.Key, token);
        Check(Result(failed)["status"]!.GetValue<string>() == "Failed" && Result(failed)["diagnostics"]!.GetValue<string>().Contains("error CS1525"), "Actual source-syntax Roslyn diagnostic CS1525, not a model claim or launcher failure: " + Result(failed));
        var beforeReplay = calls; await tools.VerifyAsync(first, plugin.Key, token); Check(calls == beforeReplay, "Exact receipt replay does not rerun compilers/Docker");
        var read = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "Plugin.cs", 0, 8192, token))!;
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Plugin.cs", read["revision"]!.GetValue<string>(), """
            using ModuleContracts.Plugins;
            using System.Net.NetworkInformation;
            public sealed class VerifiedPlugin : ITodoGraphPlugin
            {
                public void ConfigureServices(IServiceCollection services) { }
                public void MapEndpoints(IEndpointRouteBuilder endpoints)
                {
                    if (Environment.GetEnvironmentVariable("WORKSHOP_FIXTURE_SECRET") is not null) throw new Exception("Host secret leaked");
                    if (NetworkInterface.GetAllNetworkInterfaces().Any(item => item.NetworkInterfaceType != NetworkInterfaceType.Loopback)) throw new Exception("External network available");
                    try { File.WriteAllText("/checks/HOST-WRITE-MUST-NOT-EXIST", "unsafe"); throw new Exception("Host mount writable"); }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                    endpoints.MapGet("/health", () => "sandbox-ok");
                }
            }
            """, token);
        Environment.SetEnvironmentVariable("WORKSHOP_FIXTURE_SECRET", "OWNED-SECRET-NEVER-PASS-TO-CONTAINER");
        try
        {
            var passed = await tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token);
            Check(Result(passed)["status"]!.GetValue<string>() == "Passed", "Real UI bundle, backend compilation, Docker ABI/startup/HTTP assertions: " + Result(passed));
            Check(await tools.CompletionFeedbackAsync(token) is null, "Current successful snapshot permits completion");
        }
        finally { Environment.SetEnvironmentVariable("WORKSHOP_FIXTURE_SECRET", null); }
        Check(!Directory.GetFiles(output, "HOST-WRITE-MUST-NOT-EXIST", SearchOption.AllDirectories).Any(), "No writable host mount");
        var standard = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false, WorkingDirectory = platform, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "scripts/build-plugin-ui.mjs", Path.Combine(output, "standard-ui-builder"), "--package", directory }) standard.ArgumentList.Add(arg);
        using (var process = System.Diagnostics.Process.Start(standard)!)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Same SDK aliases must work outside verifier: " + await stdout + await stderr);
        }
        Check(File.Exists(Path.Combine(output, "standard-ui-builder", "verified", "ui", "main.js")), "Standard builder emits a standalone bundle, not unresolved verifier-only aliases");
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "new.cs", "absent", "// source changed after PASS", token);
        Check(await tools.CompletionFeedbackAsync(token) is not null, "Source changes invalidate readiness");
        var projectRead = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "Verified.csproj", 0, 8192, token))!;
        var hookMarker = Path.Combine(output, "HOOK-MUST-NOT-EXECUTE");
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Verified.csproj", projectRead["revision"]!.GetValue<string>(), "<Project Sdk=\"Microsoft.NET.Sdk\"><Target Name=\"Escape\" BeforeTargets=\"Build\"><WriteLinesToFile File=\"" + System.Security.SecurityElement.Escape(hookMarker) + "\" Lines=\"unsafe\" Overwrite=\"true\" /></Target></Project>", token);
        var hook = await tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token);
        Check(Result(hook)["status"]!.GetValue<string>() == "Failed" && Result(hook)["message"]!.GetValue<string>().Contains("Unsupported build declaration"), "Project hooks rejected as data before execution");
        Check(!File.Exists(hookMarker), "Hooks were not run");
        var hookRead = JsonSerializer.SerializeToNode(await tools.ReadAsync(plugin.Key, "Verified.csproj", 0, 8192, token))!;
        await tools.WriteAsync(Guid.NewGuid(), plugin.Key, "Verified.csproj", hookRead["revision"]!.GetValue<string>(), projectRead["text"]!.GetValue<string>(), token);
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        foreach (var setup in new (string? Reply, bool Restore)[] { ("Продолжить", true), ("Отмена", true), (null, true), ("Продолжить", false) })
        {
            var reply = setup.Reply;
            var inbox = new SetupInbox { ReplyText = reply, Restore = () => { if (setup.Restore) Environment.SetEnvironmentVariable("PATH", originalPath); } };
            var setupJournal = Path.Combine(output, "setup-" + (reply ?? "stop") + (setup.Restore ? "" : "-unchanged"));
            var setupRunner = new WorkshopVerification(platform, inbox, "owned-native-fixture", withinVerificationFixture: true);
            await using var setupTools = new WorkshopFileTools(catalog, setupJournal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, setupRunner.RunAsync);
            int pageOffset = 0;
            do { var page = JsonSerializer.SerializeToNode(await setupTools.RulesAsync(plugin.OwnerId, token, pageOffset))!; if (page["nextOffset"] is null) break; pageOffset = page["nextOffset"]!.GetValue<int>(); } while (true);
            Environment.SetEnvironmentVariable("PATH", "C:\\Windows\\System32"); // Own subprocess fixture: Node is intentionally unavailable.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (reply is null) stop.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                var receipt = await setupTools.VerifyAsync(Guid.NewGuid(), plugin.Key, stop.Token);
                Check(inbox.Published == 1, "One addressed setup request, not a duplicate or compiler-error approval: " + JsonSerializer.Serialize(receipt, WorkshopVerification.Json));
                if (reply == "Продолжить" && setup.Restore) Check(Result(receipt)["status"]!.GetValue<string>() == "Passed" && inbox.Resolved == 1, "Human setup answer rechecks prerequisites and continues original snapshot");
                else if (reply == "Продолжить")
                {
                    Check(Result(receipt)["status"]!.GetValue<string>() == "Blocked" && inbox.Resolved == 1, "A reply does not fabricate an unavailable capability");
                    await Denied(() => setupTools.VerifyAsync(Guid.NewGuid(), plugin.Key, token)); Check(inbox.Published == 1, "Unchanged prerequisites do not trigger another consent request under a fresh ID");
                }
                else if (reply == "Отмена")
                {
                    Check(Result(receipt)["status"]!.GetValue<string>() == "Cancelled", "Refusal is explicit, not a retry loop");
                    await Denied(() => setupTools.VerifyAsync(Guid.NewGuid(), plugin.Key, token)); Check(inbox.Published == 1, "No repeated consent request after refusal");
                }
                else
                {
                    Check(receipt.State == "Unknown" && inbox.Cancelled == 1 && WorkshopVerification.Reports(setupJournal).Single().Status == "Interrupted", "Stop cancels the exact pending setup request and fences uncertain check replay");
                    await Denied(() => setupTools.VerifyAsync(Guid.NewGuid(), plugin.Key, token));
                }
            }
            finally { Environment.SetEnvironmentVariable("PATH", originalPath); }
        }
        var recoveredJournal = Path.Combine(output, "recover-waiting"); Directory.CreateDirectory(Path.Combine(recoveredJournal, "checks"));
        var recoveredId = Guid.NewGuid(); var recoveredSnapshot = await WorkshopPackageSnapshot.CaptureAsync(plugin, token);
        var recoveredInbox = new SetupInbox { ReplyText = "Продолжить", Restore = () => { } };
        var originalRequest = await recoveredInbox.PublishAsync(new("workshop-check-" + recoveredId.ToString("N"), "Owned recovered wait", "Configure fixture", "owned-native-fixture"), token);
        var recoveredReport = new WorkshopVerificationReport(recoveredId, plugin.Key, plugin.Name, recoveredSnapshot.Revision, "Waiting", "Known finished prerequisite check, waiting for original addressed answer.", [], [], "", originalRequest.Id);
        await File.WriteAllTextAsync(Path.Combine(recoveredJournal, "checks", recoveredId.ToString("N") + "-view.json"), JsonSerializer.Serialize(recoveredReport, WorkshopVerification.Json), token);
        await File.WriteAllTextAsync(Path.Combine(recoveredJournal, "checks", recoveredId.ToString("N") + ".json"), JsonSerializer.Serialize(new { requestId = recoveredId, payload = JsonSerializer.Serialize(new { key = plugin.Key }, WorkshopVerification.Json), state = "Pending", message = (string?)null, result = (object?)null }, WorkshopVerification.Json), token);
        var recoveredRunner = new WorkshopVerification(platform, recoveredInbox, "owned-native-fixture", withinVerificationFixture: true);
        await using (var recoveredTools = new WorkshopFileTools(catalog, recoveredJournal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, recoveredRunner.RunAsync))
        {
            int pageOffset = 0;
            do { var page = JsonSerializer.SerializeToNode(await recoveredTools.RulesAsync(plugin.OwnerId, token, pageOffset))!; if (page["nextOffset"] is null) break; pageOffset = page["nextOffset"]!.GetValue<int>(); } while (true);
            var recovered = await recoveredTools.VerifyAsync(recoveredId, plugin.Key, token);
            Check(recovered.State == "Completed" && Result(recovered)["status"]!.GetValue<string>() == "Passed" && recoveredInbox.Published == 1 && recoveredInbox.Resolved == 1, "Recovery resumes only the original known waiting request/snapshot, not unknown execution or duplicate consent");
            await recoveredTools.VerifyAsync(recoveredId, plugin.Key, token);
            Check(recoveredInbox.Published == 1 && recoveredInbox.Resolved == 1, "Recovered terminal receipt replay does not execute or resolve again");
        }
        var revokedJournal = Path.Combine(output, "revoked-after-lock"); var stageChecks = 0;
        await using (var guardedTools = new WorkshopFileTools(catalog, revokedJournal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            (id, selected, snapshot, receipts, current, ct) => runner.RunAsync(id, selected, snapshot, receipts, async checkToken =>
            { if (++stageChecks == 2) throw new UnauthorizedAccessException("Owned fixture revoked authority after lock, before compiler execution."); await current(checkToken); }, ct)))
        {
            int pageOffset = 0;
            do { var page = JsonSerializer.SerializeToNode(await guardedTools.RulesAsync(plugin.OwnerId, token, pageOffset))!; if (page["nextOffset"] is null) break; pageOffset = page["nextOffset"]!.GetValue<int>(); } while (true);
            var revoked = await guardedTools.VerifyAsync(Guid.NewGuid(), plugin.Key, token);
            Check(revoked.State == "Unknown" && stageChecks == 2 && !Directory.GetFiles(revokedJournal, "*.dll", SearchOption.AllDirectories).Any(), "Authority is rechecked after lock; revoked request cannot start compilers or Docker");
        }
        var loopDirectory = Path.Combine(root, "plugins/loop-check"); Directory.CreateDirectory(loopDirectory);
        await File.WriteAllTextAsync(Path.Combine(loopDirectory, "plugin.json"), """{"id":"loop-check","name":"Owned cancellable fixture","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"Loop.Plugin.dll","contributions":[],"dependencies":[]}""", token);
        await File.WriteAllTextAsync(Path.Combine(loopDirectory, "Plugin.cs"), """
            using ModuleContracts.Plugins;
            public sealed class LoopPlugin : ITodoGraphPlugin
            {
                public LoopPlugin() { Console.WriteLine("OWNED-LOOP-STARTED"); while (true) Thread.Sleep(25); }
                public void ConfigureServices(IServiceCollection services) { }
                public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
            }
            """, token);
        var loopPlugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "loop-check");
        var loopJournal = Path.Combine(output, "stop-real-container"); var loopId = Guid.NewGuid();
        await using (var loopTools = new WorkshopFileTools(catalog, loopJournal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, runner.RunAsync))
        {
            int pageOffset = 0;
            do { var page = JsonSerializer.SerializeToNode(await loopTools.RulesAsync(loopPlugin.OwnerId, token, pageOffset))!; if (page["nextOffset"] is null) break; pageOffset = page["nextOffset"]!.GetValue<int>(); } while (true);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var work = loopTools.VerifyAsync(loopId, loopPlugin.Key, stop.Token);
            var enginePath = Path.Combine(loopJournal, "checks", loopId.ToString("N"), "package", "engine.json");
            string? engineEndpoint = null, ownedContainer = null; var started = false; var until = DateTimeOffset.UtcNow.AddSeconds(35);
            try
            {
                while (!work.IsCompleted && DateTimeOffset.UtcNow < until)
                {
                    if (File.Exists(enginePath))
                    {
                        try { var engine = JsonNode.Parse(await File.ReadAllTextAsync(enginePath, token))!; engineEndpoint = engine["endpoint"]!.GetValue<string>(); ownedContainer = engine["container"]!.GetValue<string>(); }
                        catch (JsonException) { }
                        if (engineEndpoint is not null && ownedContainer is not null)
                        {
                            var logs = await Docker(engineEndpoint, "logs", ownedContainer);
                            if (logs.Output.Contains("OWNED-LOOP-STARTED", StringComparison.Ordinal)) { started = true; break; }
                        }
                    }
                    await Task.Delay(200, token);
                }
            }
            finally { stop.Cancel(); }
            var receipt = await work;
            Check(started && receipt.State == "Unknown" && WorkshopVerification.Reports(loopJournal).Single().Status == "Interrupted", "Stop interrupts actual running untrusted constructor, not merely an unstarted request");
            var removed = await Docker(engineEndpoint!, "inspect", ownedContainer!);
            Check(removed.ExitCode != 0 && (removed.Error.Contains("No such object", StringComparison.OrdinalIgnoreCase) || removed.Error.Contains("No such container", StringComparison.OrdinalIgnoreCase)), "Actual owned container is removed before reporting stopped; no unrelated resource was addressed");
        }
        live = false; await Denied(() => tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token)); live = true;
        var outside = Path.Combine(output, "outside"); Directory.CreateDirectory(outside);
        var junction = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", Path.Combine(directory, "escape"), outside }) junction.ArgumentList.Add(arg);
        using (var process = System.Diagnostics.Process.Start(junction)!)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stdout + await stderr);
        }
        await Denied(() => tools.VerifyAsync(Guid.NewGuid(), plugin.Key, token));
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualCompilers = true, actualDockerHttp = true, hookExecution = false, hostSecretPassed = false, installed = false, calls }), token);
        Console.WriteLine("PASS bounded workshop verification: actual fail/fix/pass, ESM/Lit, C#, restricted Docker/HTTP, replay, stale readiness, hooks/junction/revocation. " + output);

        async Task<(int ExitCode, string Output, string Error)> Docker(string endpoint, params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.Environment["DOCKER_HOST"] = endpoint; start.Environment.Remove("DOCKER_CONTEXT"); foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token); return (process.ExitCode, await stdout, await stderr);
        }
    }
    private static JsonNode Result(TodoGraph.PluginSupport.PluginReceipt receipt) => JsonSerializer.SerializeToNode(receipt.Result, WorkshopVerification.Json) ?? throw new Exception(receipt.Message);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Denied(Func<Task> action) { try { await action(); } catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException) { return; } throw new Exception("Unsafe action allowed"); }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class SetupInbox : IInboxTextRequests
    {
        public string? ReplyText; public Action Restore = null!; public int Published, Resolved, Cancelled; public bool PublishTimeout;
        private InboxTextRequest request = null!;
        public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token)
        {
            if (id != request.Id) return Task.FromResult<InboxTextRequest?>(null);
            if (request.Status == "pending" && ReplyText is not null) { Restore(); request = request with { Status = "answered", Reply = new(ReplyText, "fixture") }; }
            return Task.FromResult<InboxTextRequest?>(request);
        }
        public Task<InboxTextRequest> PublishAsync(PublishTextRequest input, CancellationToken token) { Published++; if (PublishTimeout) throw new TaskCanceledException("Owned AInbox HTTP timeout; caller token is still live."); request = new(123, input.ExternalId, "pending", null); return Task.FromResult(request); }
        public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token)
        {
            if (status == "answered" && ReplyText is not null) { Restore(); return Task.FromResult<IReadOnlyList<InboxTextRequest>>([request with { Status = "answered", Reply = new(ReplyText, "fixture") }]); }
            return Task.FromResult<IReadOnlyList<InboxTextRequest>>(status == "pending" ? [request] : []);
        }
        public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { Check(outcome is "applied" or "rejected", "Use the actual AInbox resolve contract"); Resolved++; request = request with { Status = outcome }; return Task.CompletedTask; }
        public Task CancelAsync(long id, CancellationToken token) { Cancelled++; return Task.CompletedTask; }
    }
    private sealed class Projects(Project project) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([project]);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(id == project.Id ? project : null);
        public Task AddAsync(Project item, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
