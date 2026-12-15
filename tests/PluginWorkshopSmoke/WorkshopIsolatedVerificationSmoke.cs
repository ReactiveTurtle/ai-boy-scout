using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Inbox;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class WorkshopIsolatedVerificationSmoke
{
    internal static async Task RunAsync(bool publicRead = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(publicRead ? 10 : 6)); var token = deadline.Token;
        var platform = Path.GetFullPath(".");
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "isolated-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "owned"); var directory = Path.Combine(root, "plugins/json-proof"); Directory.CreateDirectory(directory);
        var manifest = new JsonObject { ["id"] = "json-proof", ["name"] = "Owned generated JSON proof", ["version"] = "1.0.0", ["apiVersion"] = 1,
            ["runtimeMode"] = "isolated-v1", ["assembly"] = "JsonProof.Plugin.dll", ["contributions"] = new JsonArray(), ["dependencies"] = new JsonArray(), ["exports"] = new JsonArray() };
        const string projectText = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>JsonProof.Plugin</AssemblyName></PropertyGroup><ItemGroup><FrameworkReference Include=\"Microsoft.AspNetCore.App\" /></ItemGroup></Project>";
        var projectFile = Path.Combine(directory, "JsonProof.Plugin.csproj");
        await File.WriteAllTextAsync(projectFile, projectText, token);
        await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), """{"requests":[{"path":"/api/plugins/json-proof/ping","status":200,"contains":"ok"}]}""", token);
        var source = """
            using Microsoft.AspNetCore.Mvc;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using ModuleContracts.Plugins;
            public sealed class JsonProof : ITodoGraphPlugin
            {
                public void ConfigureServices(IServiceCollection services) { services.AddSingleton<WorkerState>(); services.AddHostedService<Worker>(); }
                public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/ping", async ([FromServices] WorkerState state, CancellationToken token) =>
                { await state.Started.Task.WaitAsync(token); return Results.Json(new Response("ok"), JsonProofContext.Default.Response); });
            }
            internal sealed record Response(string Status);
            internal sealed class WorkerState { public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously); }
            internal sealed class Worker(WorkerState state) : BackgroundService
            {
                protected override async Task ExecuteAsync(CancellationToken stoppingToken)
                { state.Started.TrySetResult(); try { await Task.Delay(Timeout.Infinite, stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { } }
            }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            [JsonSerializable(typeof(Response))]
            internal partial class JsonProofContext : JsonSerializerContext;
            """;
        var sourceFile = Path.Combine(directory, "Plugin.cs"); await File.WriteAllTextAsync(sourceFile, source, token);
        const string publicReadChecks = """
            {"requests":[{"path":"/api/plugins/json-proof/projects/11111111-1111-1111-1111-111111111111/ping","status":200,"contains":"items"}],
            "publicApis":[{"profile":"public-read-json-v1","fixture":"fixtures/public-read.json"}]}
            """;
        const string publicReadFixture = """
            {"profile":"public-read-json-v1","provider":{"id":"git-changes","name":"Synthetic review data contract","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1",
            "api":{"contractVersion":"1.0","description":"Synthetic contract only; not real provider implementation/data.","operations":[
            {"id":"comments.list","description":"Read synthetic review data.","method":"GET","path":"/projects/{projectId}/review/comments","context":"worktree","readOnly":true,
            "parameters":[{"name":"projectId","location":"path","required":true,"schema":{"type":"string"}},{"name":"directory","location":"query","required":true,"schema":{"type":"string"}},
            {"name":"before","location":"query","required":false,"schema":{"type":"integer"}}],"responseSchema":{"type":"object"},"permissions":[]}]}},
            "calls":[{"operationId":"comments.list","contractVersion":"1.0","projectId":"11111111-1111-1111-1111-111111111111","arguments":{"directory":"/tmp/workshop-project","before":100},"count":1,"statusCode":200,
            "response":{"items":[{"id":"22222222-2222-2222-2222-222222222222","text":"$fixtureSentinel","createdAt":"2026-01-01T00:00:00Z","resolved":false,"revision":1,"latestReply":null,
            "target":{"path":"fixture.cs","line":{"side":"new","number":1,"text":"synthetic line"}}}],"nextBefore":null,"openCount":1,"totalCount":1,"activeJob":null,"latestJob":null}}]}
            """;
        if (publicRead)
        {
            source = """
                using Microsoft.AspNetCore.Mvc;
                using System.Text.Json.Nodes;
                using ModuleContracts.Plugins;
                public sealed class JsonProof : ITodoGraphPlugin
                {
                    public void ConfigureServices(IServiceCollection services) { }
                    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/ping", async (Guid projectId, [FromServices] IPluginPublicApi api, CancellationToken token) =>
                    {
                        var catalog = await api.CatalogAsync(projectId, token);
                        if (!catalog["plugins"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == "git-changes")) throw new InvalidOperationException("Missing optional source");
                        var detail = await api.DescribeAsync("git-changes", projectId, token);
                        if (!detail["available"]!.GetValue<bool>()) return Results.Json(new JsonObject { ["unavailable"] = detail["reason"]!.DeepClone() });
                        var result = await api.ReadAsync("git-changes", "comments.list", "1.0", projectId, new JsonObject { ["directory"] = "/tmp/workshop-project", ["before"] = 100 }, token);
                        if (result["statusCode"]!.GetValue<int>() != 200) throw new InvalidOperationException("Read failed, not empty data");
                        return Results.Json(result["body"]!.DeepClone().AsObject());
                    });
                }
                """;
            await File.WriteAllTextAsync(sourceFile, source, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), publicReadChecks, token);
            Directory.CreateDirectory(Path.Combine(directory, "fixtures"));
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture, token);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), manifest.ToJsonString(), token);
        var ownerProject = Project.Create("Owned isolated verifier", root);
        var owners = new WorkshopOwners(new Projects(ownerProject), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = platform }).Build());
        var catalog = new WorkshopPluginCatalog(owners); var plugin = (await catalog.PluginsAsync(token)).Single(item => item.Id == "json-proof");
        var inbox = new RefuseInbox(); var runner = new WorkshopVerification(platform, inbox, "owned-isolated-fixture", withinVerificationFixture: true);
        var reports = new List<WorkshopVerificationReport>();
        async Task<WorkshopVerificationReport> Check(string label)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), manifest.ToJsonString(), token);
            var report = await runner.RunAsync(Guid.NewGuid(), plugin, await WorkshopPackageSnapshot.CaptureAsync(plugin, token), Path.Combine(output, label), _ => Task.CompletedTask, token);
            reports.Add(report);
            await File.WriteAllTextAsync(Path.Combine(output, "progress.json"), JsonSerializer.Serialize(reports, WorkshopVerification.Json), token);
            Console.WriteLine("Isolated verifier " + label + ": " + report.Status);
            return report;
        }
        if (publicRead)
        {
            var integration = await Check("public-read-contract");
            Demand(integration.Status == "Passed" && integration.Checks.Any(item => item.Passed && item.Name.Contains("Публичный read SDK")) && integration.Diagnostics.Contains("collected generations=6") &&
                integration.Diagnostics.Contains("Public-read contract fixture assertions=1"), "Actual public-read contract integration or lifecycle did not pass", integration);
            // Only JSON/source data changes. The generic runner must not contain ID/operation/version/path branches.
            string Rename(string text) => text.Replace("git-changes", "arbitrary-json-provider").Replace("comments.list", "inventory.entries").Replace("\"1.0\"", "\"2.7\"").Replace("/review/comments", "/inventory/entries");
            await File.WriteAllTextAsync(sourceFile, Rename(source), token);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), Rename(publicReadFixture), token);
            var dynamic = await Check("renamed-provider-operation-contract-route");
            Demand(dynamic.Status == "Passed" && dynamic.Diagnostics.Contains("arbitrary-json-provider") && dynamic.Diagnostics.Contains("inventory.entries"), "Generic profile has a hidden provider/operation/version/path integration branch", dynamic);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture, token);
            await File.WriteAllTextAsync(sourceFile, source.Replace("[\"directory\"] = \"/tmp/workshop-project\"", "[\"directory\"] = \"/tmp/foreign-project\""), token);
            var args = await Check("wrong-arguments"); Demand(args.Status == "Failed", "Broken integration arguments manufactured PASS", args);
            await File.WriteAllTextAsync(sourceFile, source.Replace("\"comments.list\", \"1.0\"", "\"comments.list\", \"wrong\""), token);
            var version = await Check("wrong-version"); Demand(version.Status == "Failed", "Broken contract version manufactured PASS", version);
            await File.WriteAllTextAsync(sourceFile, source.Replace("return Results.Json(result[\"body\"]!.DeepClone().AsObject());", "return Results.Json(new JsonObject { [\"items\"] = new JsonArray() });"), token);
            var fake = await Check("static-consumer-result"); Demand(fake.Status == "Failed" && fake.Diagnostics.Contains("static/fake"), "Static response manufactured an integration PASS", fake);
            await File.WriteAllTextAsync(sourceFile, source, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), publicReadChecks.Replace("public-read-json-v1", "native-process-uncovered"), token);
            var unknown = await Check("unknown-public-fixture"); Demand(unknown.Status == "Blocked" && unknown.Diagnostics.Contains("Unsupported fixture profile") && unknown.InboxRequestId is null, "Unknown/native fixture was executed, passed or disguised as setup consent", unknown);
            await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), publicReadChecks, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture.Replace("\"count\":1", "\"count\":2"), token);
            var count = await Check("wrong-call-count"); Demand(count.Status == "Failed" && count.Diagnostics.Contains("static/fake"), "Missing actual SDK call count passed", count);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture.Replace("\"runtimeMode\":\"isolated-v1\"", "\"runtimeMode\":\"isolated-v1\",\"assembly\":\"untrusted.dll\""), token);
            var executable = await Check("fixture-executable-injection"); Demand(executable.Status == "Failed" && executable.Diagnostics.Contains("Unknown fixture field"), "Author executable entered a JSON provider profile", executable);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture, token);
            await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), publicReadChecks.Replace("fixtures/public-read.json", "../outside.json"), token);
            var traversal = await Check("fixture-path-traversal"); Demand(traversal.Status == "Failed" && traversal.Diagnostics.Contains("package-relative JSON"), "Fixture path escaped snapshot data", traversal);
            await File.WriteAllTextAsync(Path.Combine(directory, "workshop.checks.json"), publicReadChecks, token);
            var oversized = JsonNode.Parse(publicReadFixture)!;
            oversized["calls"]![0]!["response"]!["items"] = new JsonArray(Enumerable.Range(0, 257).Select(_ => (JsonNode?)JsonValue.Create("$fixtureSentinel")).ToArray());
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), oversized.ToJsonString(), token);
            var arrays = await Check("fixture-array-budget"); Demand(arrays.Status == "Failed" && arrays.Diagnostics.Contains("bounded to 256"), "Unbounded fixture response array passed preflight", arrays);
            await File.WriteAllTextAsync(Path.Combine(directory, "fixtures/public-read.json"), publicReadFixture, token);
            manifest["dependencies"] = new JsonArray("application-launch");
            var uncovered = await Check("uncovered-required-dependency");
            Demand(uncovered.Status == "Blocked" && uncovered.Message.Contains("application-launch") && !uncovered.Checks.Any(item => item.Name.Contains("6 выгруженных")), "Public-read fixture bypassed a mandatory uncovered dependency", uncovered);
            manifest["dependencies"] = new JsonArray();
            manifest["api"] = new JsonObject { ["contractVersion"] = "1.0", ["description"] = "Invalid schema must fail before runtime", ["operations"] = new JsonArray(new JsonObject { ["id"] = "bad", ["url"] = "http://outside.invalid" }) };
            var declaration = await Check("invalid-api-declaration"); Demand(declaration.Status == "Failed" && declaration.Diagnostics.Contains("Invalid plugin public API declaration"), "Noncanonical source API declaration passed", declaration);
            manifest.Remove("api");
            foreach (var slot in new[] { "project.tab", "worktree.panel" })
            {
                manifest["contributions"] = new JsonArray(new JsonObject { ["slot"] = slot, ["entry"] = "ui/main.js", ["element"] = "json-proof-panel" });
                var title = await Check("missing-title-" + slot); Demand(title.Status == "Failed" && title.Diagnostics.Contains("readable titles"), "New titled slot accepted a missing title", title);
            }
            manifest["contributions"] = new JsonArray(new JsonObject { ["slot"] = "worktree.tab", ["title"] = "Valid title", ["entry"] = "ui/main.js", ["element"] = "json-proof-tab", ["aliases"] = new JsonArray("work") });
            var aliases = await Check("canonical-reserved-alias"); Demand(aliases.Status == "Failed" && aliases.Diagnostics.Contains("reserved or duplicate"), "Source preflight diverged from canonical contribution alias validation", aliases);
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualCompiler = true, actualOfflineDocker = true,
                contractFixtureOnly = true, notRealProviderBusinessE2E = true, collectibleConsumerGenerations = 6, optionalSource = true, uncoveredDependenciesBlocked = true, reports }, WorkshopVerification.Json), token);
            Console.WriteLine("PASS dynamic bounded JSON public-read contract profile: renamed provider/operation/version/path supplied as DATA; real consumer SDK/catalogue/guarded HTTP, fresh synthetic result, six generations; broken args/version/count/static result/executable injection refused, unknown native profile and required dependency Blocked. NOT real provider/business E2E. " + output);
            return;
        }
        var passed = await Check("generated-json");
        Demand(passed.Status == "Passed" && passed.Checks.Any(item => item.Passed && item.Name.Contains("6 выгруженных")), "Actual generated/private host lifecycle did not pass", passed);
        Demand(passed.Diagnostics.Contains("collected generations=6"), "No six-generation runtime evidence", passed);
        await File.WriteAllTextAsync(sourceFile, source.Replace("return Results.Json(new Response(\"ok\"), JsonProofContext.Default.Response);", "return new Response(\"ok\");"), token);
        var leak = await Check("private-reflection-leak");
        Demand(leak.Status == "Failed", "Private reflection cache leak manufactured a PASS", leak);
        await File.WriteAllTextAsync(sourceFile, source.Replace("await Task.Delay(Timeout.Infinite, stoppingToken)", "await Task.Delay(TimeSpan.FromSeconds(9))"), token);
        var worker = await Check("non-draining-worker"); Demand(worker.Status == "Failed", "Non-draining worker manufactured a PASS", worker);
        await File.WriteAllTextAsync(sourceFile, source, token);
        manifest["dependencies"] = new JsonArray("application-launch");
        var dependent = await Check("dependent");
        Demand(dependent.Status == "Blocked" && dependent.Checks.Any(item => item.Passed && item.Name.Contains("Компиляция")) && dependent.Message.Contains("application-launch"), "Dependent capability must compile but remain blocked", dependent);
        manifest["dependencies"] = new JsonArray(); manifest["exports"] = new JsonArray("assignment-guard");
        var export = await Check("export");
        Demand(export.Status == "Blocked" && export.Message.Contains("assignment-guard") && !export.Checks.Any(item => item.Name.Contains("6 выгруженных")), "Export without capability fixture got runtime PASS", export);
        manifest["exports"] = new JsonArray();
        await File.WriteAllTextAsync(projectFile, projectText.Replace("</ItemGroup>", "<Analyzer Include=\"untrusted-generator.dll\" /></ItemGroup>"), token);
        var analyzer = await Check("author-analyzer"); Demand(analyzer.Status == "Failed" && analyzer.Diagnostics.Contains("Forbidden project input: Analyzer"), "Author analyzer was allowed", analyzer);
        await File.WriteAllTextAsync(projectFile, projectText, token);
        foreach (var mode in new[] { "startup", "default" })
        {
            if (mode == "default") manifest.Remove("runtimeMode"); else manifest["runtimeMode"] = mode;
            var retired = await Check("retired-backend-" + mode);
            Demand(retired.Status == "Failed" && retired.Diagnostics.Contains("Backend lifecycle required") &&
                !retired.Checks.Any(item => item.Name.Contains("6 выгруженных")), "Retired backend path compiled or ran", retired);
        }
        manifest.Remove("assembly"); manifest.Remove("runtimeMode");
        manifest["contributions"] = new JsonArray(new JsonObject { ["slot"] = "page", ["entry"] = "ui/main.js", ["element"] = "json-proof-ui" });
        Directory.CreateDirectory(Path.Combine(directory, "ui"));
        await File.WriteAllTextAsync(Path.Combine(directory, "ui/main.js"), "customElements.define('json-proof-ui', class extends HTMLElement {});", token);
        var uiOnly = await Check("ui-only-default");
        Demand(uiOnly.Status == "Passed" && uiOnly.Checks.Any(item => item.Passed && item.Name.Contains("интерфейса")), "Removing backend startup also removed UI-only package verification", uiOnly);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualCompiler = true, actualOfflineDocker = true,
            generatedJsonAndPrivateLifecycle = true, collectibleGenerations = 6, falsePassesRefused = true, noProductionPackageChanged = true, reports }, WorkshopVerification.Json), token);
        Console.WriteLine("PASS bounded trusted framework JSON generator + actual isolated host/HTTP/workers/6collections; leaking cache/worker/analyzer refused, dependency/export partial. " + output);
    }
    private static void Demand(bool value, string message, WorkshopVerificationReport report)
    { if (!value) throw new Exception(message + ": " + JsonSerializer.Serialize(report, WorkshopVerification.Json)); }
    private sealed class RefuseInbox : IInboxTextRequests
    {
        public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token) => throw new InvalidOperationException("Owned verifier environment must be configured; no permission requests are sent by this fixture.");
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
