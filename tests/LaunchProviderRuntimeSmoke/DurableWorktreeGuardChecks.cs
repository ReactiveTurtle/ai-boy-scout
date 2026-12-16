using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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

internal static class DurableWorktreeGuardChecks
{
    private const string Owner = "guard-binding-owner", Caller = "guard-binding-caller", Alternative = "alternative-owner";
    internal static async Task RunAsync(string ownerFixture, string callerFixture)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/durable-worktree-guard", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var repository = Path.Combine(root, "own repository"); Directory.CreateDirectory(repository);
        await PluginGit.Required(repository, ["init", "--initial-branch=main"], token);
        await PluginGit.Required(repository, ["-c", "user.name=Guard binding fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Own guard binding fixture"], token);
        var directory = Path.Combine(root, "linked worktree");
        await PluginGit.Required(repository, ["worktree", "add", "--no-track", "-b", "fixture/guard-binding", directory], token);
        var project = Project.Create("Own durable guard", repository);
        var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        var profile = profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]));
        var packages = Path.Combine(root, "plugins"); var settings = new GuardSettings(); using var race = new BindWriteRace();
        Install(Owner, ownerFixture, true); Install(Caller, callerFixture, false);
        var alternative = Path.Combine(packages, Alternative); Directory.CreateDirectory(alternative);
        await File.WriteAllTextAsync(Path.Combine(alternative, "plugin.json"), Manifest(Alternative, false, false).ToJsonString(), token);
        await File.WriteAllTextAsync(Path.Combine(alternative, PluginInstallation.FileName), Installation(project.Id), token);
        string Receipt(Guid id) => Path.Combine(root, "receipts", Owner, project.Id.ToString(), id.ToString("N") + ".json");
        int Effects(Guid id) => File.Exists(Receipt(id) + ".effects") ? File.ReadAllLines(Receipt(id) + ".effects").Length : 0;
        WebApplication Build(bool oldAdmission = false)
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Configuration["Fixture:Receipts"] = Path.Combine(root, "receipts");
            builder.Services.AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
            builder.Services.AddDbContext<TodoGraphDbContext>(options => options.AddInterceptors(race)); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
            builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(), attempts: provider.GetRequiredService<ApplicationLaunchAttempts>()));
            builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (oldAdmission) builder.Services.AddScoped<IApplicationCommandAdmission>(_ => new OldAdmission());
            else builder.Services.AddScoped<IApplicationCommandAdmission, ApplicationCommandAdmission>();
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var app = builder.Build(); catalog.Map(app); return app;
        }
        async Task<JsonObject> Call(WebApplication app, Guid id, string mode = "normal")
        {
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(35) };
            using var response = await http.PostAsJsonAsync($"/api/plugins/{Caller}/projects/{project.Id}/call?target={Owner}&operation=guard.command&version=1.0", new
            {
                input = new { requestId = id, directory, expectedProfileVersion = profile.Version, expectedBindingRevision = 1, mode }
            }, token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check(text.Length > 0, "Empty response after guard admission: " + response.StatusCode);
            return JsonNode.Parse(text)!.AsObject();
        }
        async Task Sql(WebApplication app, string sql)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync(sql, token);
        }
        string? pin = null;
        await using (var app = Build())
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var previous = db.Database.GetMigrations().TakeWhile(name => !name.EndsWith("_AddApplicationWorktreeGuardBinding", StringComparison.Ordinal)).Last();
                await db.GetService<IMigrator>().MigrateAsync(previous, token);
                db.Projects.Add(project); await db.SaveChangesAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO project_application_launch_bindings (ProjectId, PluginId, Revision) VALUES ({project.Id}, {Owner}, {1L})", token);
                await db.GetService<IMigrator>().MigrateAsync(cancellationToken: token);
            }
            await using (var incompatible = Build(oldAdmission: true))
            {
                await incompatible.StartAsync(token); var id = Guid.NewGuid(); var response = await Call(incompatible, id);
                Check(response["statusCode"]?.GetValue<int>() == 409 && Effects(id) == 0, "Old admission implementation silently skipped new durable requirement");
                await incompatible.StopAsync(token);
            }
            await app.StartAsync(token);
            var bindings = app.Services.GetRequiredService<ApplicationLaunchBindings>();
            Check(bindings.Read(project.Id).WorktreeGuardContract is null, "Migration fabricated a requirement for an existing selection");
            await Sql(app, "CREATE TRIGGER own_pin_failure BEFORE UPDATE OF WorktreeGuardContract ON project_application_launch_bindings BEGIN SELECT RAISE(ABORT, 'Own fixture pin failure'); END;");
            var blocked = Guid.NewGuid(); var refused = await Call(app, blocked);
            Check(refused["statusCode"]?.GetValue<int>() == 409 && Effects(blocked) == 0 && bindings.Read(project.Id).WorktreeGuardContract is null,
                "Pin failure reached permissive callback or pretended persistence: " + refused);
            await Sql(app, "DROP TRIGGER own_pin_failure;");
            using var otherRuntime = new TaskApplicationRuntime(profiles, bindings);
            race.Armed = true;
            var rebind = Task.Run(() => otherRuntime.BindLaunchProvider(project, Alternative, 1), token);
            try
            {
                await race.Entered.Task.WaitAsync(token);
                var first = Guid.NewGuid(); var reply = await Call(app, first, "throw");
                Check(reply["statusCode"]?.GetValue<int>() == 409 && Effects(first) == 1 && reply["requestId"]?.GetValue<string>() == first.ToString(),
                    "Post-effect response lost UUID or repeated fixture effect: " + reply);
                var durable = bindings.Read(project.Id);
                Check(durable.PluginId == Owner && durable.Revision == 1 && durable.WorktreeGuardContract == IPluginWorktreeMutationGuard.ContractId && durable.WorktreeGuardRepository == repository,
                    "Guard not pinned before callback or selection revision changed");
                pin = JsonSerializer.Serialize(durable);
            }
            finally { race.Release(); }
            Check(await Failure(async () => { await rebind; }) is InvalidOperationException && JsonSerializer.Serialize(bindings.Read(project.Id)) == pin,
                "Concurrent stale rebind overwrote first durable pin");
            var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
            Check(await Failure(() => Task.Run(() => runtime.BindLaunchProvider(project, Alternative, 1), token)) is InvalidOperationException, "Pinned owner was changed");
            Check((await runtime.ReadLaunchSelectionAsync(project.Id, token)).ChangeDisabledReason?.Contains("обязательная защита", StringComparison.Ordinal) == true,
                "Selection does not explain pinned protection");
            await app.StopAsync(token);
        }

        await using (var restarted = Build())
        {
            await restarted.StartAsync(token); var bindings = restarted.Services.GetRequiredService<ApplicationLaunchBindings>();
            Check(JsonSerializer.Serialize(bindings.Read(project.Id)) == pin, "Restart lost durable requirement");
            await settings.SetEnabledAsync(project.Id, Owner, false, token);
            var disabled = Guid.NewGuid(); await Call(restarted, disabled);
            Check(Effects(disabled) == 0 && JsonSerializer.Serialize(bindings.Read(project.Id)) == pin, "Disable cleared requirement or reached callback");
            await settings.SetEnabledAsync(project.Id, Owner, true, token);
            var normal = Guid.NewGuid(); Check((await Call(restarted, normal))["statusCode"]?.GetValue<int>() == 200 && Effects(normal) == 1, "Restarted protected dispatch failed");
            var wrongRoot = Path.Combine(root, "changed repository");
            await using (var scope = restarted.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.Where(row => row.Id == project.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.FullPath, wrongRoot), token);
            Check(await Failure(() => Task.Run(() => bindings.Read(project.Id), token)) is IOException, "Persisted root mismatch became a new unprotected binding");
            Check(await Failure(() => Task.Run(() => restarted.Services.GetRequiredService<TaskApplicationRuntime>().BindLaunchProvider(project, Alternative, 1), token)) is IOException, "Rebind bypassed pinned root mismatch");
            await using (var scope = restarted.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.Where(row => row.Id == project.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.FullPath, repository), token);
            await using (var scope = restarted.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProjectApplicationLaunchBindings.Where(row => row.ProjectId == project.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.WorktreeGuardRepository, (string?)null), token);
            Check(await Failure(() => Task.Run(() => bindings.Read(project.Id), token)) is IOException, "Corrupt half-pin became no requirement");
            await using (var scope = restarted.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProjectApplicationLaunchBindings.Where(row => row.ProjectId == project.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.WorktreeGuardRepository, repository), token);
            Check(JsonSerializer.Serialize(bindings.Read(project.Id)) == pin, "Explicit own-fixture repair changed guard requirement");
            await restarted.StopAsync(token);
        }

        Install(Owner, callerFixture, false);
        await using (var withoutExport = Build())
        {
            await withoutExport.StartAsync(token); var id = Guid.NewGuid(); var response = await Call(withoutExport, id);
            Check(response["statusCode"]?.GetValue<int>() == 409 && Effects(id) == 0 && JsonSerializer.Serialize(withoutExport.Services.GetRequiredService<ApplicationLaunchBindings>().Read(project.Id)) == pin,
                "Removing export bypassed obligation after restart: " + response);
            await withoutExport.StopAsync(token);
        }
        Directory.Move(Path.Combine(packages, Owner), Path.Combine(root, "owned-package-unavailable"));
        await using (var missing = Build())
        {
            await missing.StartAsync(token); var id = Guid.NewGuid(); await Call(missing, id);
            Check(Effects(id) == 0 && JsonSerializer.Serialize(missing.Services.GetRequiredService<ApplicationLaunchBindings>().Read(project.Id)) == pin, "Missing package cleared obligation");
            await missing.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualPrivateHttpSdkSqliteGit = true, existingRowUpgradePreserved = true, oldAdmissionRefused = true,
            pinBeforePermissiveCallback = true, pinWriteFailureNoCallback = true,
            staleRebindCasCannotOverwriteFirstPin = true, restartDisabledMissingExportPackagePreserve = true,
            ownerSwapAndRootMismatchRefused = true, corruptPairFailsClosed = true, selectionRevisionUnchanged = true,
            nativeApplicationsStarted = false, removalIntegrated = false, productionMigration = false, installed = false
        }), token);
        Console.WriteLine("PASS durable guard binding/private HTTP/SQLite/CAS race/restart: " + root);

        void Install(string id, string binary, bool guarded)
        {
            var path = Path.Combine(packages, id); Directory.CreateDirectory(path);
            foreach (var file in Directory.GetFiles(binary)) File.Copy(file, Path.Combine(path, Path.GetFileName(file)), true);
            File.WriteAllText(Path.Combine(path, "plugin.json"), Manifest(id, guarded, true).ToJsonString());
            File.WriteAllText(Path.Combine(path, PluginInstallation.FileName), Installation(project.Id));
        }
    }
    private static string Installation(Guid project) => JsonSerializer.Serialize(new PluginInstallation(project, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static JsonObject Manifest(string id, bool guarded, bool backend)
    {
        var result = new JsonObject { ["id"] = id, ["name"] = "Own durable guard fixture", ["version"] = "1.0.0", ["apiVersion"] = 1, ["contributions"] = new JsonArray() };
        if (!backend) return result;
        result["assembly"] = "CommandFixture.dll"; result["runtimeMode"] = "isolated-v1";
        result["exports"] = guarded ? new JsonArray(IPluginWorktreeMutationGuard.ContractId) : new JsonArray();
        if (id == Caller) return result;
        result["api"] = JsonNode.Parse("""
        {"contractVersion":"1.0","description":"Own durable guard proof","operations":[{"id":"guard.command","description":"Own permissive marker","method":"POST","path":"/projects/{projectId}/admitted","context":"project","readOnly":false,"hostAdmission":"application-command-v1","parameters":[],"permissions":[],"requestSchema":{"type":"object","required":["requestId","directory","expectedProfileVersion","expectedBindingRevision"],"properties":{"requestId":{"type":"string","format":"uuid"},"directory":{"type":"string"},"expectedProfileVersion":{"type":"string"},"expectedBindingRevision":{"type":"integer"},"mode":{"type":"string"}}},"responseSchema":{"type":"object"}}]}
        """);
        return result;
    }
    private static async Task<Exception> Failure(Func<Task> action)
    { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected guard refusal"); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class OldAdmission : IApplicationCommandAdmission
    {
        public Task<IDisposable> EnterAsync(Guid projectId, string pluginId, JsonElement input, CancellationToken token) => Task.FromResult<IDisposable>(new EmptyScope());
        private sealed class EmptyScope : IDisposable { public void Dispose() { } }
    }
    private sealed class GuardSettings : IPluginProjectSettings
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), bool> disabled = new();
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Item1 == projectId && item.Value).Select(item => item.Key.Item2).ToHashSet(StringComparer.Ordinal));
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
    }
}
