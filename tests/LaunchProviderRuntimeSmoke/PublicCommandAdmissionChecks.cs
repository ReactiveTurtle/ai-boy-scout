using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using TodoGraph.PluginSupport;

internal static class PublicCommandAdmissionChecks
{
    internal static async Task RunAsync(string fixture)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/public-command-admission", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var repository = Path.Combine(root, "own repository"); Directory.CreateDirectory(repository);
        await PluginGit.Required(repository, ["init", "--initial-branch=main"], token);
        await PluginGit.Required(repository, ["-c", "user.name=Admission fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Own admission fixture"], token);
        var directory = Path.Combine(root, "linked worktree");
        await PluginGit.Required(repository, ["worktree", "add", "--no-track", "-b", "fixture/admission", directory], token);
        var common = await PluginGit.Required(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        var project = Project.Create("Own public command admission", repository); var owner = project.CreateTask("Own legacy history", []); owner.SetWorktree(directory, "fixture/admission");
        var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        var profile = profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]));
        var settings = new AdmissionSettings(); var packages = Path.Combine(root, "plugins");
        const string target = "admission-target", caller = "admission-caller";
        foreach (var id in new[] { target, caller })
        {
            var destination = Path.Combine(packages, id); Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(fixture)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            await File.WriteAllTextAsync(Path.Combine(destination, "plugin.json"), Manifest(id, id == target).ToJsonString(), token);
            await File.WriteAllTextAsync(Path.Combine(destination, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project.Id, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        }
        string Receipt(Guid id) => Path.Combine(root, "receipts", target, project.Id.ToString(), id.ToString("N") + ".json");
        int Effects(Guid id) => File.Exists(Receipt(id) + ".effects") ? File.ReadAllLines(Receipt(id) + ".effects").Length : 0;
        JsonObject Input(Guid id, string mode = "normal") => new() { ["requestId"] = id.ToString(), ["directory"] = directory,
            ["expectedProfileVersion"] = profile.Version, ["expectedBindingRevision"] = 1, ["mode"] = mode };
        WebApplication Build(bool guard)
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Configuration["Fixture:Receipts"] = Path.Combine(root, "receipts");
            builder.Services.AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db")); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
            builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(), attempts: provider.GetRequiredService<ApplicationLaunchAttempts>()));
            builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (guard) builder.Services.AddScoped<IApplicationCommandAdmission, ApplicationCommandAdmission>();
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
        async Task<JsonObject> Call(HttpClient http, JsonObject input, string query = "")
        {
            using var response = await http.PostAsJsonAsync($"/api/plugins/{caller}/projects/{project.Id}/call?target={target}&operation=command.admitted&version=1.0" + query, new { input }, token);
            var raw = await response.Content.ReadAsStringAsync(token);
            Check(raw.Length > 0, "Empty caller response HTTP " + (int)response.StatusCode + "; target callback count=" + Effects(Guid.Parse(input["requestId"]!.GetValue<string>())));
            return new() { ["http"] = (int)response.StatusCode, ["reply"] = JsonNode.Parse(raw) };
        }
        await using (var missing = Build(false))
        {
            await using (var scope = missing.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
                db.Projects.Add(project); db.ProjectApplicationLaunchBindings.Add(new() { ProjectId = project.Id, PluginId = target, Revision = 1 }); await db.SaveChangesAsync(token);
            }
            await missing.StartAsync(token); using var http = new HttpClient { BaseAddress = new(missing.Urls.Single()) };
            var id = Guid.NewGuid(); var reply = await Call(http, Input(id));
            Check(reply["reply"]?["statusCode"]?.GetValue<int>() == 409 && Effects(id) == 0, "Missing host capability invoked a permissive handler");
            await missing.StopAsync(token);
        }
        await using var app = Build(true);
        await app.StartAsync(token); using var client = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(35) };
        var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
        bool Released()
        {
            try { runtime.CheckGeneration(project, profile.Version); using var lease = PluginGit.Lease(common); return true; }
            catch (InvalidOperationException) { return false; }
        }
        async Task Refused(JsonObject input, int status)
        {
            var reply = await Call(client, input);
            Check(reply["reply"]?["statusCode"]?.GetValue<int>() == status && Effects(Guid.Parse(input["requestId"]!.GetValue<string>())) == 0, "Expected pre-callback refusal: " + reply);
        }
        try
        {
            var direct = Guid.NewGuid(); using (var raw = await client.PostAsJsonAsync($"/api/plugins/{target}/projects/{project.Id}/admitted", Input(direct), token))
                Check(raw.StatusCode == HttpStatusCode.Forbidden && Effects(direct) == 0, "Raw HTTP bypassed host admission");
            var stale = Input(Guid.NewGuid()); stale["expectedProfileVersion"] = "stale"; await Refused(stale, 409);
            var revision = Input(Guid.NewGuid()); revision["expectedBindingRevision"] = 2; await Refused(revision, 409);
            var main = Input(Guid.NewGuid()); main["directory"] = repository; await Refused(main, 400);
            var unregistered = Input(Guid.NewGuid()); unregistered["directory"] = root; await Refused(unregistered, 409);
            var malformed = Input(Guid.NewGuid()); malformed["expectedBindingRevision"] = "wrong-type"; await Refused(malformed, 400);
            using (PluginGit.Lease(common)) await Refused(Input(Guid.NewGuid()), 409);
            var workspace = RepositoryWorkspace.Create(project.Id, repository, directory, RepositoryWorkspaceService.Scope(repository, directory), "fixture/admission");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.RepositoryWorkspaces.Add(workspace); await db.SaveChangesAsync(token);
                await db.RepositoryWorkspaces.Where(row => row.Id == workspace.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsArchived, true), token);
            }
            await Refused(Input(Guid.NewGuid()), 409);
            await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RepositoryWorkspaces
                .Where(row => row.Id == workspace.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsArchived, false), token);
            var held = Guid.NewGuid(); var pending = Call(client, Input(held, "hold"));
            await Until(() => File.Exists(Receipt(held) + ".entered"), token);
            Check(!Released() && !pending.IsCompleted && Effects(held) == 1, "Host released dispatch before handler completion");
            await File.WriteAllTextAsync(Receipt(held) + ".release", "release own handler", token);
            var observed = await pending; Check(observed["reply"]?["body"]?["hostAdmission"]?.GetValue<string>() == "application-command-v1", "Host admission feature/body was lost");
            await Until(Released, token);
            var completing = Guid.NewGuid(); await Call(client, Input(completing, "on-completed"));
            await Until(() => File.Exists(Receipt(completing) + ".completion-entered"), token);
            Check(!Released(), "Host scope released before plugin OnCompleted");
            await File.WriteAllTextAsync(Receipt(completing) + ".release", "release own completion", token); await Until(Released, token);
            var cancelled = Guid.NewGuid(); var cancellation = Call(client, Input(cancelled, "hold"), "&cancelAfter=5000");
            await Until(() => File.Exists(Receipt(cancelled) + ".entered"), token);
            var unknown = await cancellation;
            Check(unknown["reply"]?["unknown"]?.GetValue<bool>() == true && Effects(cancelled) == 1, "Post-dispatch cancellation retried or lost original uncertainty");
            await Until(Released, token);
            var throwing = Guid.NewGuid(); var thrown = await Call(client, Input(throwing, "throw"));
            Check(thrown["reply"]?["statusCode"]?.GetValue<int>() == 409 && thrown["reply"]?["requestId"]?.GetValue<string>() == throwing.ToString() && Effects(throwing) == 1,
                "Post-effect HTTP status lost its original RequestId or repeated the callback: " + thrown);
            await Until(Released, token);
            var pluginRuntime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var version = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                var next = "1." + round + ".0";
                var result = await pluginRuntime.ReloadAsync(target, version, _ =>
                {
                    var manifest = Manifest(target, true); manifest["version"] = next;
                    File.WriteAllText(Path.Combine(packages, target, "plugin.json"), manifest.ToJsonString()); return Task.CompletedTask;
                }, TimeSpan.FromSeconds(15), token);
                Check(result.RetiredGenerations == round, "Admission retained private plugin generation"); version = next;
                var id = Guid.NewGuid(); Check((await Call(client, Input(id)))["reply"]?["statusCode"]?.GetValue<int>() == 200 && Effects(id) == 1, "Admission failed after reload"); await Until(Released, token);
            }
            var store = app.Services.GetRequiredService<ApplicationLaunchAttempts>();
            var intent = new ApplicationLaunchIntent([new(project.Id, owner.Id, "Own fixture", directory, profile.Version, "Web", ".", ".todograph/launch/web.ps1", [], null)], null);
            var legacy = await store.ReserveAsync(target, 1, intent, token); legacy = await store.BeginDispatchAsync(legacy.Key, token); legacy = await store.MarkUnknownAsync(legacy.Key, "Own fixture lost acknowledgement; no process created", token);
            var before = JsonSerializer.Serialize(await store.ReadByIdAsync(project.Id, legacy.Key.Id, token));
            await Refused(Input(Guid.NewGuid()), 409);
            Check(before == JsonSerializer.Serialize(await store.ReadByIdAsync(project.Id, legacy.Key.Id, token)), "New admission rewrote legacy UUID/history");
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), new JsonObject
            {
                ["passed"] = true, ["actualPrivateHttpAndSdk"] = true, ["actualSqliteAndGit"] = true, ["hostEnforcedBeforePermissiveHandler"] = true,
                ["missingCapabilityRefused"] = true, ["profileBindingArchiveGitGuards"] = true, ["sharedRepositoryLeaseDuringDispatch"] = true,
                ["heldThroughOnCompleted"] = true, ["cancelAndExceptionRelease"] = true, ["legacyUnknownPreserved"] = true, ["collectedGenerations"] = 6,
                ["nativeApplicationsStarted"] = false, ["longLivedActivityAfterAckProven"] = false, ["installed"] = false
            }.ToJsonString(), token);
            Console.WriteLine("PASS mandatory host command admission/private HTTP/shared mutation lease/lifecycle: " + root);
        }
        finally { await app.StopAsync(token); }
    }
    private static JsonObject Manifest(string id, bool api)
    {
        var manifest = new JsonObject { ["id"] = id, ["name"] = "Own admission fixture", ["version"] = "1.0.0", ["apiVersion"] = 1,
            ["runtimeMode"] = "isolated-v1", ["assembly"] = "CommandFixture.dll", ["contributions"] = new JsonArray() };
        if (!api) return manifest;
        manifest["api"] = new JsonObject { ["contractVersion"] = "1.0", ["description"] = "Own mandatory admission", ["operations"] = new JsonArray(new JsonObject
        {
            ["id"] = "command.admitted", ["description"] = "Own effect after mandatory host guard", ["method"] = "POST", ["path"] = "/projects/{projectId}/admitted",
            ["context"] = "project", ["readOnly"] = false, ["hostAdmission"] = "application-command-v1", ["parameters"] = new JsonArray(), ["permissions"] = new JsonArray(),
            ["requestSchema"] = new JsonObject { ["type"] = "object", ["required"] = new JsonArray("requestId", "directory", "expectedProfileVersion", "expectedBindingRevision"), ["properties"] = new JsonObject
            {
                ["requestId"] = new JsonObject { ["type"] = "string", ["format"] = "uuid" }, ["directory"] = new JsonObject { ["type"] = "string" },
                ["expectedProfileVersion"] = new JsonObject { ["type"] = "string" }, ["expectedBindingRevision"] = new JsonObject { ["type"] = "integer" }, ["mode"] = new JsonObject { ["type"] = "string" }
            } }, ["responseSchema"] = new JsonObject { ["type"] = "object" }
        }) };
        return manifest;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Until(Func<bool> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private sealed class AdmissionSettings : IPluginProjectSettings
    {
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => Task.CompletedTask;
    }
}
