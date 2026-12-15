using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationLaunchBinding(string? PluginId, long Revision);

/// <summary>Host-owned routing intent, not package enablement. A missing DLL never clears this record.</summary>
public sealed class ApplicationLaunchBindings(IServiceScopeFactory scopes)
{
    public ApplicationLaunchBinding Read(Guid projectId)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = db.ProjectApplicationLaunchBindings.AsNoTracking().SingleOrDefault(item => item.ProjectId == projectId);
            if (row is null) return new(null, 0);
            if (!ValidId(row.PluginId) || row.Revision < 1)
                throw new IOException("Привязка плагина запуска повреждена. Прежний запуск не разрешён.");
            return new(row.PluginId, row.Revision);
        }
        catch (DbException error)
        {
            throw new IOException("Не удалось прочитать привязку плагина запуска. Прежний запуск не разрешён; восстановите доступ к хранилищу.", error);
        }
    }

    // Only the runtime calls this, under its instance/admission lock. No automatic installation binding.
    internal ApplicationLaunchBinding Bind(Guid projectId, string pluginId, long expectedRevision)
    {
        if (!ValidId(pluginId) || expectedRevision is < 0 or long.MaxValue)
            throw new ArgumentException("Укажите ID плагина запуска и актуальную версию привязки.");
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        if (!db.Projects.Any(project => project.Id == projectId)) throw new KeyNotFoundException();
        if (!scope.ServiceProvider.GetRequiredService<IPluginProjectScope>().Allows(pluginId, projectId))
            throw new InvalidOperationException("Плагин не установлен для этого проекта. Привязка не изменена.");
        // Read/validate even for a stale first write. Corruption must not be reinterpreted as an unbound project.
        var current = Read(projectId);
        if (current.Revision != expectedRevision) throw Stale();
        var nextRevision = expectedRevision + 1;
        var changed = expectedRevision == 0
            ? db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO project_application_launch_bindings (ProjectId, PluginId, Revision)
                VALUES ({projectId}, {pluginId}, {nextRevision}) ON CONFLICT (ProjectId) DO NOTHING
                """)
            : db.ProjectApplicationLaunchBindings.Where(item => item.ProjectId == projectId && item.Revision == expectedRevision)
                .ExecuteUpdate(setters => setters.SetProperty(item => item.PluginId, pluginId).SetProperty(item => item.Revision, nextRevision));
        if (changed != 1) throw Stale();
        return new(pluginId, nextRevision);
    }

    internal static string? LegacyDisabledReason(ApplicationLaunchBinding? binding) => binding?.PluginId is { } id
        ? $"Для проекта выбран плагин запуска «{id}». Прежний механизм запуска недоступен." : null;

    internal static bool ValidId(string? id) => id is not null && Regex.IsMatch(id, "\\A[a-z][a-z0-9-]{1,63}\\z", RegexOptions.CultureInvariant);
    private static InvalidOperationException Stale() => new("Привязка запуска изменилась. Перечитайте её перед сохранением.");
}
