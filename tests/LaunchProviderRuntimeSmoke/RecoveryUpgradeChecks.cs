using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using TodoGraph.Api.Applications;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

internal static class RecoveryUpgradeChecks
{
    internal static async Task RunAsync(string root, string repository, CancellationToken token)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddTodoGraphInfrastructure(Path.Combine(root, "prior-schema-upgrade.db"));
        await using var provider = services.BuildServiceProvider(); await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.GetService<IMigrator>().MigrateAsync("20261216121032_AddApplicationWorktreeGuardBinding", token);
        var project = Project.Create("Own prior-schema claim", repository); db.Projects.Add(project); await db.SaveChangesAsync(token);
        var id = Guid.NewGuid(); var owner = Guid.NewGuid(); var runtime = Guid.NewGuid(); var at = DateTimeOffset.UtcNow;
        var directory = Path.Combine(root, "prior-schema-directory");
        var service = new ApplicationServiceLaunchRequest(project.Id, owner, "Original owner", directory, "original-profile", "Web", ".", "never-run.ps1", [], ["Web"]) { ComponentName = "Web" };
        var intent = JsonSerializer.Serialize(new ApplicationLaunchIntent([service], null), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO application_launch_attempts
                (Id, ProjectId, TaskId, ComponentKey, RuntimeId, PluginId, BindingRevision, ProfileVersion, WorktreePath, IntentJson, State, ReceivedHandles, Revision, Error, CreatedAt, UpdatedAt)
            VALUES ({id}, {project.Id}, {owner}, {"Web"}, {runtime}, {"command-only-fixture"}, {1}, {service.ProfileVersion}, {directory}, {intent}, {"Unknown"}, {1}, {7}, {"Original uncertainty"}, {at}, {at})
            """, token);
        await db.Database.MigrateAsync(token);
        var row = await db.ApplicationLaunchAttempts.AsNoTracking().SingleAsync(value => value.Id == id, token);
        if (row.RuntimeId != runtime || row.TaskId != owner || row.IntentJson != intent || row.State != "Unknown" || row.ReceivedHandles != 1 || row.Revision != 7 ||
            row.Error != "Original uncertainty" || row.RecoveryJson is not null || row.RecoveryPending)
            throw new Exception("Recovery schema upgrade fabricated an assessment or changed the original abandoned claim/history");
    }
}
