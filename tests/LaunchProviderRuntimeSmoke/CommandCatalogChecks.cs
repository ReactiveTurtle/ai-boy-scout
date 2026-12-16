using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using TodoGraph.PluginSupport;

internal static class CommandCatalogChecks
{
    private const string Owner = "command-only-fixture", Caller = "catalog-caller";
    internal static async Task RunAsync(string binary, string callerBinary)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(binary))!, "proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var cases = Path.Combine(root, "cases"); Directory.CreateDirectory(cases);
        var manifest = Manifest();
        Validate(manifest.ToJsonString());
        await File.WriteAllTextAsync(Path.Combine(cases, "valid.json"), manifest.ToJsonString(), token);
        var invalid = new Dictionary<string, Action<JsonObject>>
        {
            ["unknown-mode"] = value => value["launchCommands"]!["contract"] = "unknown",
            ["missing-api"] = value => value.Remove("api"),
            ["unknown-field"] = value => value["launchCommands"]!["shell"] = "never",
            ["null-metadata"] = value => value["launchCommands"] = null,
            ["wrong-case"] = value => { value["LaunchCommands"] = value["launchCommands"]!.DeepClone(); value.Remove("launchCommands"); },
            ["managed-mix"] = value => value["exports"]!.AsArray().Add("application-launch-engine"),
            ["missing-guard"] = value => value["exports"] = new JsonArray(),
            ["wrong-version"] = value => value["launchCommands"]!["apiContractVersion"] = "2.0",
            ["missing-reference"] = value => value["launchCommands"]!["start"] = "absent",
            ["duplicate-reference"] = value => value["launchCommands"]!["stop"] = "cmd.start",
            ["no-admission"] = value => value["api"]!["operations"]![0]!.AsObject().Remove("hostAdmission"),
            ["unsupported-permission"] = value => value["api"]!["operations"]![0]!["permissions"]!.AsArray().Add("permission.unavailable"),
            ["no-components"] = value => value["launchPresentation"] = new JsonArray(),
            ["wrong-component"] = value => value["launchCommands"]!["actions"]![0]!["component"] = "Foreign",
            ["wrong-status-parameter"] = value => value["api"]!["operations"]![2]!["parameters"]![2]!["name"] = "wrong",
            ["missing-body-component"] = value => value["api"]!["operations"]![0]!["requestSchema"]!["required"]!.AsArray().RemoveAt(2)
        };
        foreach (var (name, mutate) in invalid)
        {
            var value = manifest.DeepClone().AsObject(); mutate(value);
            try { Validate(value.ToJsonString()); throw new Exception("Invalid command manifest accepted: " + name); }
            catch (InvalidDataException) { }
            await File.WriteAllTextAsync(Path.Combine(cases, name + ".json"), value.ToJsonString(), token);
        }
        var repository = Path.Combine(root, "repository"); Directory.CreateDirectory(repository);
        await PluginGit.Required(repository, ["init", "--initial-branch=main"], token);
        await PluginGit.Required(repository, ["-c", "user.name=Command catalog fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Own baseline"], token);
        var directory = Path.Combine(root, "linked"); await PluginGit.Required(repository, ["worktree", "add", "--no-track", "-b", "fixture/commands", directory], token);
        var project = Project.Create("Own command-only catalog", repository); var work = project.CreateTask("Own legacy context", []); work.SetWorktree(directory, "fixture/commands");
        var packages = Path.Combine(root, "plugins"); Copy(binary, Path.Combine(packages, Owner)); Copy(callerBinary, Path.Combine(packages, Caller));
        void WriteManifest(JsonObject value) => File.WriteAllText(Path.Combine(packages, Owner, "plugin.json"), value.ToJsonString());
        WriteManifest(manifest);
        File.WriteAllText(Path.Combine(packages, Caller, "plugin.json"), JsonSerializer.Serialize(new { id = Caller, name = "Own SDK caller", version = "1.0.0", apiVersion = 1, assembly = "CommandFixture.dll", runtimeMode = "isolated-v1", contributions = Array.Empty<object>() }));
        foreach (var id in new[] { Owner, Caller }) File.WriteAllText(Path.Combine(packages, id, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project.Id, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var settings = new Settings(); var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        var profile = profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]) { IndependentComponents = true, StartComponents = [new("Web", [])] });
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Configuration["Fixture:Receipts"] = Path.Combine(root, "receipts");
        builder.Services.AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db")); builder.Services.AddGitWorkspaces();
        builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
        builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(),
            provider.GetRequiredService<IApplicationLaunchProviders>(), provider.GetRequiredService<ApplicationLaunchAttempts>()));
        builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        builder.Services.AddScoped<IApplicationCommandAdmission, ApplicationCommandAdmission>();
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); app.MapGroup("/api/projects/{projectId:guid}").MapApplicationLaunchSelection();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token); db.Projects.Add(project); await db.SaveChangesAsync(token);
        }
        await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
        var providers = app.Services.GetRequiredService<IApplicationLaunchProviders>(); var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
        Check(app.Services.GetService<IApplicationLaunchEngine>() is null, "Command-only package registered a root engine");
        var info = (await providers.ReadAsync(project.Id, token)).Single();
        Check(info.PluginId == Owner && info.Enabled && info.Commands?.Contract == ApplicationLaunchCommands.ContractId && info.LaunchPresentation.Single().Component == "Web", "Command-only catalog lost metadata or required an engine");
        Check(!Directory.Exists(Path.Combine(root, "receipts")), "Catalog read dispatched a command");
        using (var selection = await http.PutAsJsonAsync($"/api/projects/{project.Id}/application-launch-provider", new { pluginId = Owner, expectedRevision = 0, confirmed = true }, token))
            Check(selection.IsSuccessStatusCode, "Existing selection endpoint could not bind command owner: " + await selection.Content.ReadAsStringAsync(token));
        var binding = app.Services.GetRequiredService<ApplicationLaunchBindings>().Read(project.Id); Check(binding.PluginId == Owner && binding.Revision == 1, "Existing binding not used");
        await Refused(() => runtime.StartApplicationAsync(project, work, directory, expectedProfileVersion: profile.Version, token: token));
        var managedId = Guid.NewGuid(); await Refused(() => runtime.StartComponentAsync(project, work, directory, "Web", managedId, profile.Version, 1, token));
        Check(runtime.RunningInstances(project.Id).Length == 0 && await app.Services.GetRequiredService<ApplicationLaunchAttempts>().ReadByIdAsync(project.Id, managedId, token) is null &&
            !Directory.Exists(Path.Combine(root, "receipts")), "Managed fallback created an instance/attempt/effect for command mode");
        await settings.SetEnabledAsync(project.Id, Owner, false, token);
        Check(!(await providers.ReadAsync(project.Id, token)).Single().Enabled && app.Services.GetRequiredService<ApplicationLaunchBindings>().Read(project.Id) == binding, "Disable cleared binding or hid command mode");
        await settings.SetEnabledAsync(project.Id, Owner, true, token);
        var foreign = await providers.ReadAsync(Guid.NewGuid(), token); Check(foreign.Count == 0, "Command mode leaked across project ownership");
        async Task Command()
        {
            var requestId = Guid.NewGuid();
            using var response = await http.PostAsJsonAsync($"/api/plugins/{Caller}/projects/{project.Id}/call?target={Owner}&operation=cmd.start&version=1.0", new
            { input = new { requestId, directory, component = "Web", expectedProfileVersion = profile.Version, expectedBindingRevision = 1 } }, token);
            var result = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
            Check(result["statusCode"]?.GetValue<int>() == 200 && result["body"]?["requestId"]?.GetValue<string>() == requestId.ToString() && File.Exists(Path.Combine(root, "receipts", requestId.ToString("N") + ".json")), "Declared command did not use original UUID/host admission: " + result);
        }
        await Command(); var version = "1.0.0"; var isolated = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        for (var round = 1; round <= 6; round++)
        {
            var next = "1." + round + ".0";
            var result = await isolated.ReloadAsync(Owner, version, _ => { var value = Manifest(); value["version"] = next; WriteManifest(value); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
            Check(result.RetiredGenerations == round && (await providers.ReadAsync(project.Id, token)).Single().Commands?.Start == "cmd.start", "Catalog retained private generation or lost current command metadata");
            version = next; await Command();
        }
        await app.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, invalidManifestCases = invalid.Count, realPrivateHttpSdkSqliteGit = true, catalogWithoutEngine = true,
            existingSelectionAndBinding = true, ownershipDisabledPreserved = true, managedFallbackRefusedBeforeReservation = true,
            declaredCommandUsesOriginalUuidAndAdmission = true, collectedGenerations = 6, realNativeApplicationsStarted = false, installed = false
        }), token);
        Console.WriteLine("PASS command-only existing catalog/binding/private SDK/admission/6collections: " + root);
    }
    internal static JsonObject Manifest()
    {
        JsonObject Command(string id, string path) => new() { ["id"] = id, ["description"] = "Own fixture command", ["method"] = "POST", ["path"] = "/projects/{projectId}/" + path, ["context"] = "project", ["readOnly"] = false, ["hostAdmission"] = "application-command-v1", ["parameters"] = new JsonArray(),
            ["requestSchema"] = JsonNode.Parse("""{"type":"object","properties":{"requestId":{"type":"string","format":"uuid"},"directory":{"type":"string"},"component":{"type":"string"},"expectedProfileVersion":{"type":"string"},"expectedBindingRevision":{"type":"integer"}},"required":["requestId","directory","component","expectedProfileVersion","expectedBindingRevision"]}"""), ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = new JsonArray() };
        JsonObject Read(string id, string path, params string[] names) => new() { ["id"] = id, ["description"] = "Own fixture read", ["method"] = "GET", ["path"] = "/projects/{projectId}/" + path, ["context"] = "worktree", ["readOnly"] = true,
            ["parameters"] = new JsonArray(names.Select(name => (JsonNode)new JsonObject { ["name"] = name, ["location"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } }).ToArray()), ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = new JsonArray() };
        return new() { ["id"] = Owner, ["name"] = "Own command-only owner", ["version"] = "1.0.0", ["apiVersion"] = 1, ["assembly"] = "CommandOnlyLaunchFixture.dll", ["runtimeMode"] = "isolated-v1", ["exports"] = new JsonArray(IPluginWorktreeMutationGuard.ContractId), ["contributions"] = new JsonArray(),
            ["launchPresentation"] = new JsonArray(new JsonObject { ["component"] = "Web" }),
            ["launchCommands"] = JsonNode.Parse("""{"contract":"application-launch-commands-v1","apiContractVersion":"1.0","resultContract":"fixture-control-v1","start":"cmd.start","stop":"cmd.stop","status":"cmd.status","observations":"cmd.observations","actions":[{"id":"build","component":"Web","title":"Build","description":"Own explicit build fixture","contract":"fixture-build-v1","command":"cmd.build","status":"cmd.build-status"}]}"""),
            ["api"] = new JsonObject { ["contractVersion"] = "1.0", ["description"] = "Own command-only operations", ["operations"] = new JsonArray(Command("cmd.start", "start"), Command("cmd.stop", "stop"), Read("cmd.status", "status", "directory", "component", "runId"), Read("cmd.observations", "observations", "directory"), Command("cmd.build", "action"), Read("cmd.build-status", "action-status", "directory", "component", "operationId")) } };
    }
    internal static void CheckCompatibility()
    {
        var before = Manifest(); var compatible = before.DeepClone().AsObject(); compatible["version"] = "1.1.0";
        var changed = compatible.DeepClone().AsObject(); changed["launchCommands"]!["resultContract"] = "fixture-control-v2";
        var method = typeof(PluginCatalog).Assembly.GetType("TodoGraph.Plugins.Host.PluginPackageTransaction")!.GetMethod("Compatible", BindingFlags.NonPublic | BindingFlags.Static)!;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var previous = before.Deserialize<PluginManifest>(options)!;
        Check((bool)method.Invoke(null, [previous, compatible.Deserialize<PluginManifest>(options)!])!, "Same command contract was not a compatible update");
        Check(!(bool)method.Invoke(null, [previous, changed.Deserialize<PluginManifest>(options)!])!, "Changed command contract incorrectly accepted scoped publication");
        Console.WriteLine("PASS command-only package contract compatibility (data only, no publication).");
    }
    private static async Task Refused(Func<Task> action) { try { await action(); } catch (InvalidOperationException) { return; } throw new Exception("Managed dispatch was not refused"); }
    private static void Validate(string json)
    {
        // Test-only invocation of the actual host's data-only parser; no new public authority/test hook.
        var method = typeof(PluginCatalog).Assembly.GetType("TodoGraph.Plugins.Host.PluginPublicApiDeclaration")!.GetMethod("ValidateManifest", BindingFlags.NonPublic | BindingFlags.Static)!;
        try { method.Invoke(null, [json]); }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { throw new InvalidDataException(error.InnerException.Message); }
    }
    private static void Copy(string source, string destination) { Directory.CreateDirectory(destination); foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Settings : IPluginProjectSettings
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), bool> disabled = new();
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Item1 == projectId && item.Value).Select(item => item.Key.Item2).ToHashSet(StringComparer.Ordinal));
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
    }
}
