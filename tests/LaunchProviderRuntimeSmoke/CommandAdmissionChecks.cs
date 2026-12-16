using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class CommandAdmissionChecks
{
    internal static async Task RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/short-command-admission", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var projects = Enumerable.Range(0, 34).Select(number => Project.Create("Own command fixture " + number, Path.Combine(root, "repo-" + number))).ToArray();
        foreach (var project in projects) Directory.CreateDirectory(project.FullPath);
        var directory = Path.Combine(root, "worktree"); Directory.CreateDirectory(directory);
        var owner = projects[0].CreateTask("Own legacy journal fixture", []); owner.SetWorktree(directory, "fixture/command-admission");
        var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        var saved = projects.Select(project => profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]))).ToArray();
        const string plugin = "command-admission-proof";
        await using var services = new ServiceCollection().AddLogging()
            .AddDbContext<TodoGraphDbContext>(options => options.UseSqlite("Data Source=" + Path.Combine(root, "fixture.db")))
            .AddSingleton<ApplicationLaunchAttempts>().AddSingleton<ApplicationLaunchBindings>().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            db.Projects.AddRange(projects);
            foreach (var project in projects) db.ProjectApplicationLaunchBindings.Add(new() { ProjectId = project.Id, PluginId = plugin, Revision = 1 });
            await db.SaveChangesAsync(token);
        }
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var bindings = services.GetRequiredService<ApplicationLaunchBindings>(); var attempts = services.GetRequiredService<ApplicationLaunchAttempts>();
        using var runtime = new TaskApplicationRuntime(profiles, bindings, attempts: attempts);
        IDisposable Enter(int index, Guid? requestId = null, string? version = null, long revision = 1, CancellationToken cancellation = default) =>
            runtime.BeginCommandDispatch(projects[index], requestId ?? Guid.NewGuid(), plugin, version ?? saved[index].Version, revision, cancellation);

        var id = Guid.NewGuid(); var leases = new List<IDisposable>();
        try
        {
            var first = Enter(0, id); leases.Add(first);
            Check(runtime.RunningInstances(projects[0].Id).Length == 0, "A short command was registered as a running application");
            Refuses(() => Enter(0, id), "a repeated active UUID");
            Refuses(() => runtime.SaveProfile(projects[0], saved[0]), "profile write while dispatching");
            Refuses(() => runtime.BindLaunchProvider(projects[0], plugin, 1), "binding write while dispatching");
            using (Enter(1)) Check(runtime.RunningInstances(projects[1].Id).Length == 0, "Independent project gained a process instance");
            foreach (var index in Enumerable.Range(1, 31)) leases.Add(Enter(index));
            Refuses(() => Enter(32), "more than 32 concurrent project dispatches");
            first.Dispose(); first.Dispose();
            using (Enter(0, id)) { }
        }
        finally { foreach (var lease in leases) lease.Dispose(); }

        Refuses(() => Enter(0, version: "changed-profile"), "stale profile");
        Refuses(() => Enter(0, revision: 2), "stale binding");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { using var denied = Enter(0, cancellation: cancelled.Token); throw new Exception("Cancelled command admitted"); }
            catch (OperationCanceledException) { }
        }
        using (Enter(0)) { }
        Check(bindings.Read(projects[0].Id).Revision == 1 && profiles.Read(projects[0]).Version == saved[0].Version, "Admission changed binding/profile");
        var legacyIntent = new ApplicationLaunchIntent([new(projects[0].Id, owner.Id, owner.Title!, directory,
            saved[0].Version, "Web", ".", ".todograph/launch/web.ps1", [], null)], null);
        var legacy = await attempts.ReserveAsync(plugin, 1, legacyIntent, token);
        legacy = await attempts.BeginDispatchAsync(legacy.Key, token);
        legacy = await attempts.MarkUnknownAsync(legacy.Key, "Own fixture acknowledgement lost; no process was created", token);
        var before = JsonSerializer.Serialize(await attempts.ReadByIdAsync(projects[0].Id, legacy.Key.Id, token));
        Refuses(() => Enter(0), "legacy Unknown attempt");
        using (var restarted = new TaskApplicationRuntime(profiles, bindings, attempts: new ApplicationLaunchAttempts(scopes)))
            Refuses(() => restarted.BeginCommandDispatch(projects[0], Guid.NewGuid(), plugin, saved[0].Version, 1, token), "legacy Unknown after a new host runtime");
        Check(before == JsonSerializer.Serialize(await attempts.ReadByIdAsync(projects[0].Id, legacy.Key.Id, token)), "A rejected command rewrote legacy UUID/history");
        await using (var scope = services.CreateAsyncScope())
            Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.CountAsync(token) == 1, "Short scopes created durable launch receipts");
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualSqliteAndProfiles = true, shortScopesAreNotInstances = true, profileAndBindingFenced = true,
            independentProject = true, maximumProjects = 32, cancelAndStaleRefused = true, legacyUnknownPreservedAcrossRuntime = true,
            callbacks = 0, nativeProcesses = 0, publicSdkConnected = false, removalCoordinated = false, installed = false
        }), token);
        Console.WriteLine("PASS short host command admission, no processes or new launch registry: " + root);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Refuses(Action action, string scenario)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new Exception("Accepted " + scenario);
    }
}
