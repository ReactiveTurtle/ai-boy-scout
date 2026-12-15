using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Api.RepositoryReviews;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using TodoGraph.PluginSupport;

static class HostScenario
{
    public static async Task RunAsync(string worktreesPackage, string changesPackage)
    {
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-loading/private-http", Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(output, "repository"); var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(repository);
        foreach (var source in new[] { worktreesPackage, changesPackage })
        {
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "plugin.json")))!;
            var id = manifest["id"]!.GetValue<string>();
            if (id is not ("git-worktrees" or "git-changes")) throw new Exception("Only the explicitly selected two owners are allowed.");
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            { var target = Path.Combine(packages, id, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        }
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        async Task Git(params string[] args) => await PluginGit.Required(repository, args, token);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Private snapshot fixture"); await Git("config", "user.email", "snapshot@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "first\n", token); await Git("add", "."); await Git("commit", "-m", "baseline");
        await Git("switch", "--no-track", "-c", "fixture/private-snapshots");
        var project = Guid.NewGuid(); var settings = new Settings(); var db = Path.Combine(output, "host.sqlite");
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "data"); builder.Configuration["Plugins:ImportSnapshotsDirectory"] = Path.Combine(output, "imports");
            builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "queue"); builder.Configuration["BackgroundReadCache:IntervalSeconds"] = "2";
            builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(db).AddGitWorkspaces().AddGitWorkspaceRegistry(db);
            // Same four explicit trusted library registrations as AppHost. Without them
            // the fixture privately loads SQLite native callbacks, unlike the actual host.
            builder.Services.AddPluginSharedLibrary(typeof(DbContext),"Microsoft.EntityFrameworkCore",PluginSharedLibraries.PackageVersion(typeof(DbContext)));
            builder.Services.AddPluginSharedLibrary(typeof(BackingFieldAttribute),"Microsoft.EntityFrameworkCore.Abstractions",PluginSharedLibraries.PackageVersion(typeof(BackingFieldAttribute)));
            builder.Services.AddPluginSharedLibrary(typeof(RelationalDatabaseFacadeExtensions),"Microsoft.EntityFrameworkCore.Relational",PluginSharedLibraries.PackageVersion(typeof(RelationalDatabaseFacadeExtensions)));
            builder.Services.AddPluginSharedLibrary(typeof(Microsoft.Data.Sqlite.SqliteConnection),"Microsoft.Data.Sqlite.Core",PluginSharedLibraries.PackageVersion(typeof(Microsoft.Data.Sqlite.SqliteConnection)));
            builder.Services.AddSingleton<IPluginProjectContext>(new Projects(repository)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddSingleton<IPluginGitChangesReader, PluginGitChangesReader>();
            using var logs = LoggerFactory.Create(_ => { }); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("fixture"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
        await using (var app = Build())
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await context.Database.MigrateAsync(token);
                var archive = await new LegacyRepositoryReviewMigration(context).ExportAsync(token);
                await app.Services.GetRequiredService<PluginImportSnapshotStore>().AssignAsync("git-changes", null, null, Guid.NewGuid(), new("repository-review-v1", archive.SourceId, archive.Sha256, archive.Json), token);
            }
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            async Task<JsonObject> Read(string id, string path)
            { using var response = await http.GetAsync($"/api/plugins/{id}/projects/{project}/{path}", token); var text = await response.Content.ReadAsStringAsync(token); if (!response.IsSuccessStatusCode) throw new Exception(response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
            var localPath = "snapshots?" + "directory=" + Uri.EscapeDataString(repository) + "&part=local";
            var parentPath = "snapshots?" + "directory=" + Uri.EscapeDataString(repository) + "&part=parent";
            await Read("git-worktrees", "catalog"); await Read("git-worktrees", "sizes"); await Read("git-changes", localPath); await Read("git-changes", parentPath);
            async Task Until(Func<Task<bool>> condition, string message) { var end = DateTime.UtcNow.AddSeconds(25); while (!await condition()) { if (DateTime.UtcNow > end) throw new Exception(message); await Task.Delay(100, token); } }
            await Until(async () => (await Read("git-worktrees", "catalog"))["loaded"]!.GetValue<bool>(), "Private catalog did not load");
            await Until(async () => (await Read("git-worktrees", "sizes"))["loaded"]!.GetValue<bool>(), "Private size snapshot did not load");
            await Until(async () => (await Read("git-worktrees", "sizes"))["snapshot"]?["worktrees"]?[0]?["bytes"]?.GetValue<long>() == 6, "Private incremental size queue did not measure its first folder");
            var measured = (await Read("git-worktrees", "sizes"))["snapshot"]!["worktrees"]!.AsArray().Single()!;
            Check(measured["bytes"]!.GetValue<long>() == 6 && measured["error"] is null && measured["observedAt"] is not null, "Private HTTP size included shared .git history or lost per-row timestamp");
            var description = await http.GetFromJsonAsync<JsonObject>($"/api/plugin-catalog/git-worktrees?projectId={project}", token);
            var operation = description!["api"]!["operations"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "sizes.read")!;
            Check(operation["readOnly"]!.GetValue<bool>() && operation["description"]!.GetValue<string>().Contains("ignored/build") && operation["responseSchema"]!["properties"]!["snapshot"]!["properties"]!["worktrees"]!["items"]!["properties"]!["observedAt"] is not null,
                "Dynamic agent discovery did not deliver sizes operation/schema/limitations before use");
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var publicRead = await scope.ServiceProvider.GetRequiredService<IPluginPublicApi>().ReadAsync("git-worktrees", "sizes.read", "1.0", project, new JsonObject(), token);
                Check(publicRead["statusCode"]!.GetValue<int>() == 200 && publicRead["body"]!["snapshot"]!["worktrees"]![0]!["bytes"]!.GetValue<long>() == 6, "Discovered sizes operation is not readable through the public SDK");
            }
            var sizeTime = measured["observedAt"]!.ToJsonString();
            await File.AppendAllTextAsync(Path.Combine(repository, ".git/info/exclude"), "\ngenerated/\n", token);
            Directory.CreateDirectory(Path.Combine(repository, "generated"));
            await File.WriteAllBytesAsync(Path.Combine(repository, "generated/ignored.bin"), new byte[4096], token);
            await Until(async () => (await Read("git-worktrees", "sizes"))["snapshot"]!["worktrees"]![0]!["bytes"]!.GetValue<long>() == 4102, "Private worker missed ignored files");
            Check((await Read("git-worktrees", "sizes"))["snapshot"]!["worktrees"]![0]!["observedAt"]!.ToJsonString() != sizeTime, "Private measurement time did not advance");
            await settings.SetEnabledAsync(project, "git-worktrees", false, token);
            Check((await http.GetAsync($"/api/plugins/git-worktrees/projects/{project}/sizes", token)).StatusCode == HttpStatusCode.Forbidden, "Disabled sizes endpoint remained readable");
            Check((await http.PostAsync($"/api/plugins/git-worktrees/projects/{project}/sizes/refresh", null, token)).StatusCode == HttpStatusCode.Forbidden, "Disabled sizes refresh bypassed owner guard");
            await settings.SetEnabledAsync(project, "git-worktrees", true, token);
            await Until(async () => (await Read("git-changes", localPath))["loaded"]!.GetValue<bool>(), "Private local snapshot did not load");
            await Until(async () => (await Read("git-changes", parentPath))["loaded"]!.GetValue<bool>(), "Private native Parent snapshot did not load");
            var before = (await Read("git-changes", localPath))["observedAt"]!.ToJsonString();
            await File.WriteAllTextAsync(Path.Combine(repository, "file.txt"), "second\n", token);
            // No snapshot GETs for this interval; server alone must refresh the owned files.
            await Until(() => Task.FromResult(Directory.EnumerateFiles(Path.Combine(output, "data/git-changes/read-snapshots"), "*.json")
                .Select(file => JsonNode.Parse(File.ReadAllText(file))!)
                .Any(saved => saved["part"]?.GetValue<string>() == "local" && saved["updatedAt"]?.ToJsonString() != before && saved["snapshot"]?["unstaged"]?["files"]?.AsArray().Count == 1)), "Private worker did not persist changed native Diff without HTTP reads");
            var updated = await Read("git-changes", localPath);
            Check(updated["observedAt"]!.ToJsonString() != before && updated["snapshot"]!["unstaged"]!["files"]!.AsArray().Count == 1, "Private worker stopped with closed screen");
            await settings.SetEnabledAsync(project, "git-changes", false, token);
            Check((await http.GetAsync($"/api/plugins/git-changes/projects/{project}/{localPath}", token)).StatusCode == HttpStatusCode.Forbidden, "Disabled snapshot route was readable");
            Check((await Read("git-worktrees", "catalog"))["loaded"]!.GetValue<bool>(), "Disabled Diff affected independent catalog");
            await settings.SetEnabledAsync(project, "git-changes", true, token);
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
            foreach (var id in new[] { "git-worktrees", "git-changes" })
            {
                var path = Path.Combine(packages, id, "plugin.json"); var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                var old = manifest["version"]!.GetValue<string>(); var version = Version.Parse(old); var next = $"{version.Major}.{version.Minor}.{version.Build + 1}";
                Console.WriteLine("Collecting actual owner generation: "+id);
                PluginRuntimeStatus result;
                try { result = await runtime.ReloadAsync(id, old, _ => { manifest["version"] = next; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(20), token); }
                catch
                {
                    var roots=ReadFrameworkRoots();await File.WriteAllTextAsync(Path.Combine(output,"retention-diagnostic.json"),System.Text.Json.JsonSerializer.Serialize(roots),token);Console.WriteLine("Retention diagnostics: "+output);
                    if(Environment.GetEnvironmentVariable("SNAPSHOT_DUMP_TOOL") is {Length:>0} tool)
                    {
                        var start=new System.Diagnostics.ProcessStartInfo(tool){UseShellExecute=false};foreach(var argument in new[]{"collect","--process-id",Environment.ProcessId.ToString(),"--type","Heap","--output",Path.Combine(output,"owned-fixture.dmp")})start.ArgumentList.Add(argument);
                        using var dump=System.Diagnostics.Process.Start(start)!;await dump.WaitForExitAsync(token);
                    }
                    await app.StopAsync(token);throw;
                }
                Check(result.State == "Running" && result.RetiredGenerations == 1, "Actual owner generation failed collection: " + id);
            }
            Check((await Read("git-changes", localPath))["loaded"]!.GetValue<bool>(), "Reload lost persistent last-good snapshot");
            Check((await Read("git-worktrees", "sizes"))["loaded"]!.GetValue<bool>(), "Reload lost persistent sizes");
            await app.StopAsync(token);
        }
        await using (var app = Build())
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var watches = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/git-changes/projects/{project}/background", token);
            Check(watches!["items"]!.AsArray().Count == 2, "Private host restart lost known contexts"); await app.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), """{"passed":true,"actualPluginCatalog":true,"actualPrivateHttp":true,"actualNativeGit":true,"sizesWithIgnoredFiles":true,"sizesDisabledReadAndRefresh":true,"closedScreen":true,"disabledRoute":true,"restart":true,"bothOwnerGenerationsCollected":true,"installed":false}""", token);
        Console.WriteLine("PASS actual owner private HTTP/workers/restart/collection: " + output);
    }
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static string[] ReadFrameworkRoots()
    {
        // Diagnostic read only: never clear a framework cache or weaken collection.
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic;
        var roots=new List<string>();
        bool Private(Type type)=>System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(type.Assembly)?.IsCollectible==true;
        void Read(object? dictionary,string name)
        {
            if(dictionary is not System.Collections.IDictionary entries)return;
            foreach(var key in entries.Keys)
            {
                if(key is Type t&&Private(t))roots.Add(name+" -> "+t.FullName);
                if(key is System.Runtime.CompilerServices.ITuple tuple)for(var i=0;i<tuple.Length;i++)
                {var type=tuple[i] as Type??(tuple[i] as System.Reflection.MemberInfo)?.DeclaringType;if(type is not null&&Private(type))roots.Add(name+" -> "+type.FullName);}
            }
        }
        var binding=typeof(Microsoft.AspNetCore.Http.RequestDelegateFactory).Assembly.GetType("Microsoft.AspNetCore.Http.ParameterBindingMethodCache");
        var instance=binding?.GetField("Instance",flags)?.GetValue(null);
        if(instance is not null)foreach(var field in binding!.GetFields(flags))if(!field.IsStatic)Read(field.GetValue(instance),"Binding."+field.Name);
        var accessor=typeof(System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver).GetField("s_memberAccessor",flags)?.GetValue(null);
        var wrapper=accessor?.GetType().GetField("_cache",flags)?.GetValue(accessor);
        if(wrapper is not null)Read(wrapper.GetType().GetField("_cache",flags)?.GetValue(wrapper),"JSON.accessor");
        return roots.Distinct().ToArray();
    }
    sealed class Projects(string repository) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => Task.FromResult(repository);
        public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask;
    }
    sealed class Settings : IPluginProjectSettings
    {
        readonly HashSet<(Guid,string)> disabled = [];
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) { lock(disabled) return Task.FromResult<IReadOnlySet<string>>(disabled.Where(e => e.Item1 == projectId).Select(e => e.Item2).ToHashSet()); }
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { lock(disabled) { if(enabled)disabled.Remove((projectId,pluginId));else disabled.Add((projectId,pluginId)); } return Task.CompletedTask; }
    }
}
