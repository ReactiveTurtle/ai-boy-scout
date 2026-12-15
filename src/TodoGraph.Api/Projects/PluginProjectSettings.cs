using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Projects;

public sealed class PluginProjectSettings(TodoGraphDbContext db) : IPluginProjectSettings
{
    public async Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token)
    {
        await DemandProject(projectId, token);
        return (await db.ProjectPluginSettings.AsNoTracking().Where(item => item.ProjectId == projectId && !item.Enabled)
            .Select(item => item.PluginId).ToListAsync(token)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token)
    {
        await DemandProject(projectId, token);
        if (!enabled && pluginId == TodoGraph.Api.Development.DevelopmentDialogAvailability.PluginId &&
            (await db.DevelopmentAssignments.AnyAsync(item => item.ProjectId == projectId &&
                (item.State == "Queued" || item.State == "CreatingChat" || item.State == "Running" || item.State == "Uncertain"), token) ||
             await db.TaskSupplements.AnyAsync(item => item.ProjectId == projectId && item.DialogueModel != null &&
                (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying"), token)))
            throw new InvalidOperationException("Диалог ещё обрабатывает сообщение или поручение. Дождитесь результата либо остановите поручение перед отключением плагина.");
        // SQLite's atomic upsert also handles concurrent first writes from different tabs.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO project_plugin_settings (ProjectId, PluginId, Enabled) VALUES ({projectId}, {pluginId}, {enabled})
            ON CONFLICT (ProjectId, PluginId) DO UPDATE SET Enabled = excluded.Enabled
            """, token);
    }

    private async Task DemandProject(Guid projectId, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(item => item.Id == projectId, token)) throw new KeyNotFoundException();
    }
}
