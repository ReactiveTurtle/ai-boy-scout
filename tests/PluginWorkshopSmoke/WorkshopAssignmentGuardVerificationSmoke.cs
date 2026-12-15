using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class WorkshopAssignmentGuardVerificationSmoke
{
    internal static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var token = deadline.Token;
        var platform = Path.GetFullPath(".");
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "assignment-guard-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "owned"); var directory = Path.Combine(root, "plugins/guard-proof"); Directory.CreateDirectory(directory);
        var manifest = new JsonObject { ["id"] = "guard-proof", ["name"] = "Owned assignment guard", ["version"] = "1.0.0", ["apiVersion"] = 1,
            ["runtimeMode"] = "isolated-v1", ["assembly"] = "GuardProof.Plugin.dll", ["contributions"] = new JsonArray(), ["dependencies"] = new JsonArray(), ["exports"] = new JsonArray("assignment-guard") };
        await File.WriteAllTextAsync(Path.Combine(directory, "GuardProof.Plugin.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>GuardProof.Plugin</AssemblyName></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup></Project>
            """, token);
        const string checks = """
            {"requests":[{"path":"/api/plugins/guard-proof/projects/11111111-1111-1111-1111-111111111111/ping","status":200,"contains":"ok"}],
            "assignmentGuard":{"profile":"assignment-guard-v1","contract":"Owned fixture guard v1","cases":[
            {"beforeSubmission":false,"context":{"allow":true,"phase":false},"outcome":"Allowed"},
            {"beforeSubmission":false,"context":{"allow":false,"phase":false},"outcome":"Rejected","error":"Unauthorized"},
            {"beforeSubmission":true,"context":{"allow":true,"phase":true},"outcome":"Allowed"},
            {"beforeSubmission":true,"context":{"allow":false,"phase":true},"outcome":"Rejected","error":"Unauthorized"}]}}
            """;
        const string source = """
            using ModuleContracts.Plugins;
            using System.Text.Json.Nodes;
            public sealed class GuardProof : ITodoGraphPlugin
            {
                public void ConfigureServices(IServiceCollection services) => services.AddScoped<IPluginAssignmentGuard, Guard>();
                public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/ping", (Guid projectId) => Results.Text("ok"));
            }
            internal sealed class Guard : IPluginAssignmentGuard, IAsyncDisposable
            {
                public string PluginId => "guard-proof";
                public string Contract => "Owned fixture guard v1";
                public Task ValidateAsync(Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    if (projectId != Guid.Parse("11111111-1111-1111-1111-111111111111") || request.Directory != "/tmp/workshop-project") throw new InvalidOperationException("Wrong fixture address");
                    if (request.Context["phase"]!.GetValue<bool>() != beforeSubmission) throw new InvalidOperationException("Wrong phase");
                    request.Context["privateMutation"] = new JsonObject { ["scoped"] = true };
                    if (!request.Context["allow"]!.GetValue<bool>()) throw new UnauthorizedAccessException("Owned fixture rejection");
                    return Task.CompletedTask;
                }
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
            """;
        var sourceFile = Path.Combine(directory, "Plugin.cs"); var checksFile = Path.Combine(directory, "workshop.checks.json");
        await File.WriteAllTextAsync(sourceFile, source, token); await File.WriteAllTextAsync(checksFile, checks, token);
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), manifest.ToJsonString(), token);
        var owner = Project.Create("Owned guard verifier", root);
        var owners = new WorkshopOwners(new Projects(owner), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = platform }).Build());
        var catalog = new WorkshopPluginCatalog(owners); var plugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "guard-proof");
        var runner = new WorkshopVerification(platform, new RefuseInbox(), "owned-guard-fixture", withinVerificationFixture: true);
        var reports = new List<WorkshopVerificationReport>();
        async Task<WorkshopVerificationReport> Check(string label)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), manifest.ToJsonString(), token);
            var report = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, label), _ => Task.CompletedTask, token);
            reports.Add(report); await File.WriteAllTextAsync(Path.Combine(output, "progress.json"), JsonSerializer.Serialize(reports, WorkshopVerification.Json), token);
            Console.WriteLine("Guard verifier " + label + ": " + report.Status); return report;
        }
        void Demand(bool value, string message, WorkshopVerificationReport report)
        { if (!value) throw new Exception(message + ": " + JsonSerializer.Serialize(report, WorkshopVerification.Json)); }
        var passed = await Check("valid-guard");
        Demand(passed.Status == "Passed" && passed.Checks.Any(item => item.Passed && item.Name.Contains("assignment-guard-v1")) &&
            passed.Diagnostics.Contains("collected generations=6") && passed.Diagnostics.Contains("guard assertions=4"), "Guard export is still compile-only or lacks actual proxy/lifecycle evidence", passed);
        await File.WriteAllTextAsync(sourceFile, source.Replace("if (!request.Context[\"allow\"]!.GetValue<bool>())", "if (false)"), token);
        var permissive = await Check("always-allow"); Demand(permissive.Status == "Failed", "Always-allow guard manufactured PASS", permissive);
        await File.WriteAllTextAsync(sourceFile, source.Replace("if (!request.Context[\"allow\"]!.GetValue<bool>())", "if (true)"), token);
        var denying = await Check("always-reject"); Demand(denying.Status == "Failed", "Always-reject guard manufactured PASS", denying);
        await File.WriteAllTextAsync(sourceFile, source.Replace("!= beforeSubmission", "== beforeSubmission"), token);
        var phase = await Check("wrong-phase"); Demand(phase.Status == "Failed", "Incorrect phase dispatch passed", phase);
        await File.WriteAllTextAsync(sourceFile, source.Replace("services.AddScoped<IPluginAssignmentGuard, Guard>()", "services.AddSingleton<IPluginAssignmentGuard, Guard>()"), token);
        var lifetime = await Check("wrong-lifetime"); Demand(lifetime.Status == "Failed", "Singleton guard passed private registration checks", lifetime);
        await File.WriteAllTextAsync(sourceFile, source.Replace("PluginId => \"guard-proof\"", "PluginId => \"foreign-proof\""), token);
        var identity = await Check("wrong-id"); Demand(identity.Status == "Failed", "Wrong guard identity passed", identity);
        await File.WriteAllTextAsync(sourceFile, source.Replace("Contract => \"Owned fixture guard v1\"", "Contract => \"Different contract\""), token);
        var contract = await Check("wrong-contract"); Demand(contract.Status == "Failed", "Mismatched guard contract passed", contract);
        foreach (var exception in new[] { "IOException", "OperationCanceledException" })
        {
            await File.WriteAllTextAsync(sourceFile, source.Replace("throw new UnauthorizedAccessException(\"Owned fixture rejection\")", "throw new " + exception + "(\"Not a guard rejection\")"), token);
            var failure = await Check("unexpected-" + exception); Demand(failure.Status == "Failed", "Cancellation/IO error manufactured guard rejection PASS", failure);
        }
        await File.WriteAllTextAsync(sourceFile, source, token);
        await File.WriteAllTextAsync(checksFile, checks.Replace("assignment-guard-v1", "native-process-v1"), token);
        var unknown = await Check("unknown-profile"); Demand(unknown.Status == "Blocked" && unknown.InboxRequestId is null && unknown.Diagnostics.Contains("Unsupported assignment guard fixture"), "Unknown executable profile became a setup request or runtime PASS", unknown);
        await File.WriteAllTextAsync(checksFile, checks.Replace("\"contract\":", "\"command\":\"arbitrary\",\"contract\":"), token);
        var injection = await Check("command-injection"); Demand(injection.Status == "Failed" && injection.Diagnostics.Contains("Unknown assignment guard fixture field"), "Executable fixture options accepted", injection);
        var incomplete = JsonNode.Parse(checks)!; incomplete["assignmentGuard"]!["cases"]!.AsArray().RemoveAt(3);
        await File.WriteAllTextAsync(checksFile, incomplete.ToJsonString(), token);
        var coverage = await Check("missing-negative-phase"); Demand(coverage.Status == "Failed" && coverage.Diagnostics.Contains("both phases"), "Incomplete positive/negative coverage passed", coverage);
        await File.WriteAllTextAsync(checksFile, checks.Replace("\"allow\":true", "\"allow\":true,\"large\":\"" + new string('x', 9000) + "\""), token);
        var budget = await Check("context-budget"); Demand(budget.Status == "Failed" && budget.Diagnostics.Contains("8 KiB"), "Oversized fixture context passed", budget);
        await File.WriteAllTextAsync(checksFile, checks.Replace("\"allow\":true", "\"allow\":true,\"allow\":false"), token);
        var duplicate = await Check("duplicate-json-field"); Demand(duplicate.Status == "Failed" && duplicate.Diagnostics.Contains("Duplicate JSON property"), "Duplicate context fields accepted", duplicate);
        var guardOnly = JsonNode.Parse(checks)!; guardOnly.AsObject().Remove("requests");
        await File.WriteAllTextAsync(checksFile, guardOnly.ToJsonString(), token);
        var withoutHttp = await Check("guard-without-http-assertions"); Demand(withoutHttp.Status == "Passed" && withoutHttp.Diagnostics.Contains("declared HTTP assertions=0"), "Guard-only profile requires unrelated HTTP routes or skips lifecycle", withoutHttp);
        await File.WriteAllTextAsync(checksFile, checks, token);
        manifest["dependencies"] = new JsonArray("application-launch");
        var dependency = await Check("uncovered-dependency"); Demand(dependency.Status == "Blocked" && dependency.Checks.Any(item => item.Passed && item.Name.Contains("Компиляция")) && !dependency.Checks.Any(item => item.Name.Contains("6 выгруженных")) && dependency.InboxRequestId is null, "Guard profile bypassed an uncovered dependency", dependency);
        manifest["dependencies"] = new JsonArray(); manifest["exports"] = new JsonArray("assignment-guard", "development-chat-feature");
        var extra = await Check("uncovered-export"); Demand(extra.Status == "Blocked" && !extra.Checks.Any(item => item.Name.Contains("6 выгруженных")) && extra.InboxRequestId is null, "Guard profile bypassed another export", extra);
        manifest["exports"] = new JsonArray("assignment-guard");
        await File.WriteAllTextAsync(checksFile, """{"requests":[{"path":"/api/plugins/guard-proof/projects/11111111-1111-1111-1111-111111111111/ping","status":200,"contains":"ok"}]}""", token);
        var missing = await Check("missing-profile"); Demand(missing.Status == "Blocked" && !missing.Checks.Any(item => item.Name.Contains("6 выгруженных")), "Export without its dedicated fixture got runtime PASS", missing);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, report = passed, actualCompiler = true, actualOfflineDocker = true,
            actualHostProxy = true, collectedGenerations = 6, noInstallation = true, notBusinessE2E = true, reports }, WorkshopVerification.Json), token);
        Console.WriteLine("PASS bounded assignment-guard-v1 host proxy/HTTP/6collections, positive/negative phases and host guards; invalid code/profiles/coverage refused; dependency/other export/no-profile remain Blocked. " + output);
    }
    private sealed class RefuseInbox : IInboxTextRequests
    {
        public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token) => throw new InvalidOperationException("A missing capability must not create an AInbox setup request.");
        public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => throw new NotSupportedException();
        public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) => throw new NotSupportedException();
        public Task CancelAsync(long requestId, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Projects(Project project) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([project]);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult<Project?>(id == project.Id ? project : null);
        public Task AddAsync(Project value, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([project.FullPath]);
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlyList<ProjectTask>?>(projectId == project.Id ? project.Tasks.ToArray() : null);
        public Task SaveChangesAsync(CancellationToken token) => Task.CompletedTask;
    }
}
