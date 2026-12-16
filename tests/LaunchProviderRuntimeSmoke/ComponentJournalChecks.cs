using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class ComponentJournalChecks
{
    internal static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/component-launch-journal", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        var project = Project.Create("Component journal", Path.Combine(output, "repository")); Directory.CreateDirectory(project.FullPath);
        var owner = project.CreateTask("Fixture owner", []); var other = project.CreateTask("Other owner", []);
        var directory = Path.Combine(output, "worktree"); Directory.CreateDirectory(directory);
        owner.SetWorktree(directory, "fixture/components"); other.SetWorktree(directory, "fixture/components");
        var legacy = Project.Create("Preserved old history", Path.Combine(output, "legacy")); Directory.CreateDirectory(legacy.FullPath);
        var oldOwner = legacy.CreateTask("Old fixture", []); var oldDirectory = Path.Combine(output, "old-worktree"); Directory.CreateDirectory(oldDirectory); oldOwner.SetWorktree(oldDirectory, "fixture/old");
        var profileStore = new ApplicationProfileStore(Path.Combine(output, "profiles"));
        var profile = profileStore.Write(project, new([new("Api", ".", "throw 'Not executed'", []), new("Web", ".", "throw 'Not executed'", []), new("Proxy", ".", "throw 'Not executed'", [])])
            { IndependentComponents = true, StartComponents = [new("Api", []), new("Web", []), new("Proxy", ["Api", "Web"])] });
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var oldIntent = new ApplicationLaunchIntent([new(legacy.Id, oldOwner.Id, "Old fixture", oldDirectory, "old-version", "coordinator", ".", ".todograph/launch/old.ps1", [], null)], null);
        var oldId = Guid.NewGuid(); var database = Path.Combine(output, "fixture.db");
        await using var services = new ServiceCollection().AddLogging().AddDbContext<TodoGraphDbContext>(options => options.UseSqlite("Data Source=" + database))
            .AddSingleton<ApplicationLaunchAttempts>().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            Check(!db.Database.HasPendingModelChanges(), "Component migration model drift");
            var previous = db.Database.GetMigrations().TakeWhile(id => !id.EndsWith("_AddApplicationComponentAttempts", StringComparison.Ordinal)).Last();
            await db.GetService<IMigrator>().MigrateAsync(previous, token);
            db.Projects.AddRange(project, legacy);
            await db.SaveChangesAsync(token);
            // Seed only the columns present before the migration, not the current EF model.
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO project_application_launch_bindings (ProjectId,PluginId,Revision) VALUES ({project.Id},{"component-proof"},{1})", token);
            var oldJson = JsonSerializer.Serialize(oldIntent, json); var oldRuntime = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO application_launch_attempts (Id,ProjectId,TaskId,RuntimeId,PluginId,BindingRevision,ProfileVersion,WorktreePath,IntentJson,State,ReceivedHandles,Revision,CreatedAt,UpdatedAt) VALUES ({oldId},{legacy.Id},{oldOwner.Id},{oldRuntime},{"old-provider"},{1},{"old-version"},{oldDirectory},{oldJson},{"Reserved"},{0},{1},{now},{now})", token);
            await db.Database.MigrateAsync(token);
            Check((await db.ApplicationLaunchAttempts.AsNoTracking().SingleAsync(token)).ComponentKey == "", "Upgrade did not preserve the old whole-launch key");
        }
        var store = services.GetRequiredService<ApplicationLaunchAttempts>();
        var old = await store.ReadByIdAsync(legacy.Id, oldId, token);
        Check(old is { State: "Reserved", OwnedByCurrentRuntime: false } && old.Intent.Services[0].ComponentName is null, "Old journal history/intent lost");
        ApplicationLaunchIntent Intent(string name, IProcessWorkContext? context = null) => new([ApplicationLaunchProviderRequests.CaptureComponent(project, context ?? owner, directory, profile, name, profile.Version)], null);
        var competing = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            try { return await store.ReserveComponentAsync("component-proof", 1, Intent("Api"), Guid.NewGuid(), token); }
            catch (InvalidOperationException) { return null; }
        }));
        Check(competing.Count(value => value is not null) == 1, "Concurrent component starts produced duplicate reservations");
        var api = competing.Single(value => value is not null)!;
        var web = await store.ReserveComponentAsync("component-proof", 1, Intent("Web"), Guid.NewGuid(), token);
        Check((await store.ReadComponentsAsync(project.Id, owner.Id, directory, token)).Length == 2, "Independent reservation blocked a distinct component");
        Check(await store.ReadActiveAsync(project.Id, owner.Id, token) is null, "Legacy single-attempt projection confused component reservations");
        await Refuses(() => store.ReserveComponentAsync("component-proof", 1, Intent("Proxy", other), Guid.NewGuid(), token), "cross-owner at the same directory");
        var changed = new ApplicationLaunchIntent([Intent("Proxy").Services[0] with { ProfileVersion = "changed-version" }], null);
        await Refuses(() => store.ReserveComponentAsync("component-proof", 1, changed, Guid.NewGuid(), token), "mixed profile at the same directory");
        var legacyMix = new ApplicationLaunchIntent([Intent("Api").Services[0] with { ComponentName = null }], null);
        await Refuses(() => store.ReserveAsync("component-proof", 1, legacyMix, token), "whole launch mixed with component attempts");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var duplicate = await db.ApplicationLaunchAttempts.AsNoTracking().SingleAsync(row => row.Id == api.Key.Id, token);
            duplicate.Id = Guid.NewGuid(); duplicate.ComponentKey = "aPi"; db.ApplicationLaunchAttempts.Add(duplicate);
            try { await db.SaveChangesAsync(token); throw new Exception("SQLite accepted a duplicate component key differing only by case"); }
            catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 }) { }
        }
        api = await store.BeginDispatchAsync(api.Key, token); api = await store.RecordHandleAsync(api.Key, token);
        web = await store.BeginDispatchAsync(web.Key, token); web = await store.RecordHandleAsync(web.Key, token);
        api = await store.BeginCleanupAsync(api.Key, token); api = await store.CompleteCleanupAsync(api.Key, token);
        Check(api.State == "Completed" && (await store.ReadComponentsAsync(project.Id, owner.Id, directory, token)).Single().Key.Id == web.Key.Id, "Component cleanup retired its sibling");
        await Refuses(() => store.ReserveComponentAsync("component-proof", 1, Intent("Api"), api.Key.Id, token), "replay of a completed command UUID");
        Check((await store.ReadByIdAsync(project.Id, api.Key.Id, token))?.State == "Completed", "Lost receipt cannot be reconciled by exact command ID");
        Check(await store.ReadByIdAsync(legacy.Id, api.Key.Id, token) is null, "Command history leaked across projects");
        var restarted = new ApplicationLaunchAttempts(services.GetRequiredService<IServiceScopeFactory>());
        Check(!(await restarted.ReadComponentsAsync(project.Id, owner.Id, directory, token)).Single().OwnedByCurrentRuntime, "Restart pretended to restore native ownership");
        await Refuses(() => restarted.BeginCleanupAsync(web.Key, token), "cleanup by an unrelated runtime");
        var nextApi = await store.ReserveComponentAsync("component-proof", 1, Intent("Api"), Guid.NewGuid(), token);
        nextApi = await store.BeginDispatchAsync(nextApi.Key, token);
        nextApi = await store.MarkUnknownAsync(nextApi.Key, "Owned fixture lost acknowledgement", token);
        Check(nextApi.State == "Unknown" && (await store.ReadAtWorktreeAsync(project.Id, directory, token))?.Key.Id == nextApi.Key.Id, "Unknown component lost its directory fence");
        await Refuses(() => store.CompleteCleanupAsync(nextApi.Key, token), "unknown callback cannot be released as success");
        Check(profileStore.Read(project).Version == profile.Version, "Journal changed saved scripts/profile");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, upgradedLegacyRow = true, caseInsensitiveComponentFence = true, exactCommandReconciliation = true, callbacks = 0, realServiceManagementStarted = false }), token);
        Console.WriteLine("PASS component journal/upgrade/reservation/cleanup/restart/Unknown: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Refuses(Func<Task> action, string name)
    {
        try { await action(); } catch (InvalidOperationException) { return; }
        throw new Exception("Accepted " + name);
    }
}
