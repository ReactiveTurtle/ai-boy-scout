using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationLaunchBinding(string? PluginId, long Revision)
{
    public string? WorktreeGuardContract { get; init; }
    public string? WorktreeGuardRepository { get; init; }
}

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
            if ((row.WorktreeGuardContract is null) != (row.WorktreeGuardRepository is null) ||
                row.WorktreeGuardContract is not null && (row.WorktreeGuardContract != IPluginWorktreeMutationGuard.ContractId || !ValidRoot(row.WorktreeGuardRepository)))
                throw new IOException("Обязательная защита worktree повреждена/неподдержана. Требование не снято; восстановите исходную binding, не повторяйте native команду.");
            if (row.WorktreeGuardRepository is { } pinned)
            {
                var actual = db.Projects.AsNoTracking().Where(item => item.Id == projectId).Select(item => item.FullPath).SingleOrDefault();
                if (!ValidRoot(actual) || !SameRoot(pinned, actual!))
                    throw new IOException("Корень проекта не совпадает с закреплённой защитой worktree. Верните исходный корень или согласуйте отдельный проверенный переход; требование не снято.");
            }
            return new(row.PluginId, row.Revision) { WorktreeGuardContract = row.WorktreeGuardContract, WorktreeGuardRepository = row.WorktreeGuardRepository };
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
        if (current.WorktreeGuardContract is not null && current.PluginId != pluginId)
            throw new InvalidOperationException(GuardChangeReason(current));
        var nextRevision = expectedRevision + 1;
        var changed = expectedRevision == 0
            ? db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO project_application_launch_bindings (ProjectId, PluginId, Revision)
                VALUES ({projectId}, {pluginId}, {nextRevision}) ON CONFLICT (ProjectId) DO NOTHING
                """)
            : db.ProjectApplicationLaunchBindings.Where(item => item.ProjectId == projectId && item.Revision == expectedRevision &&
                item.WorktreeGuardContract == current.WorktreeGuardContract && item.WorktreeGuardRepository == current.WorktreeGuardRepository)
                .ExecuteUpdate(setters => setters.SetProperty(item => item.PluginId, pluginId).SetProperty(item => item.Revision, nextRevision));
        if (changed != 1) throw Stale();
        return current with { PluginId = pluginId, Revision = nextRevision };
    }

    // Только под runtime gate до callback. Selection revision не меняется: пользовательский
    // выбор тот же; дополнительные concurrency predicates не дают rebind затереть первый pin.
    internal void RequireWorktreeGuard(Guid projectId, string pluginId, long revision, string repository, string contract)
    {
        if (contract != IPluginWorktreeMutationGuard.ContractId || !ValidRoot(repository))
            throw new ArgumentException("Требуется поддержанный host guard contract и абсолютный корень.");
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var current = Read(projectId);
        if (current.PluginId != pluginId || current.Revision != revision) throw Stale();
        if (current.WorktreeGuardContract is not null)
        {
            if (current.WorktreeGuardContract != contract || !SameRoot(current.WorktreeGuardRepository!, repository)) throw Stale();
            return;
        }
        var rawRoot = db.Projects.AsNoTracking().Where(item => item.Id == projectId).Select(item => item.FullPath).SingleOrDefault();
        if (!ValidRoot(rawRoot) || !SameRoot(rawRoot!, repository)) throw Stale();
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));
        var changed = db.ProjectApplicationLaunchBindings.Where(item => item.ProjectId == projectId && item.PluginId == pluginId && item.Revision == revision &&
            item.WorktreeGuardContract == null && item.WorktreeGuardRepository == null && db.Projects.Any(project => project.Id == projectId && project.FullPath == rawRoot))
            .ExecuteUpdate(setters => setters.SetProperty(item => item.WorktreeGuardContract, contract).SetProperty(item => item.WorktreeGuardRepository, normalized));
        if (changed != 1)
        {
            var observed = Read(projectId);
            if (observed.PluginId != pluginId || observed.Revision != revision || observed.WorktreeGuardContract != contract ||
                observed.WorktreeGuardRepository is null || !SameRoot(observed.WorktreeGuardRepository, normalized)) throw Stale();
        }
    }

    internal static string? GuardChangeReason(ApplicationLaunchBinding binding) => binding.WorktreeGuardContract is null ? null :
        "Для выбранного владельца закреплена обязательная защита worktree. Смена владельца требует отдельной проверки завершения прежних операций и безопасного перехода; автоматическое снятие защиты не поддержано.";
    private static bool ValidRoot(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 4096 && !path.Any(char.IsControl) && Path.IsPathFullyQualified(path);
    private static bool SameRoot(string left, string right) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static string? LegacyDisabledReason(ApplicationLaunchBinding? binding) => binding?.PluginId is { } id
        ? $"Для проекта выбран плагин запуска «{id}». Прежний механизм запуска недоступен." : null;

    internal static bool ValidId(string? id) => id is not null && Regex.IsMatch(id, "\\A[a-z][a-z0-9-]{1,63}\\z", RegexOptions.CultureInvariant);
    private static InvalidOperationException Stale() => new("Привязка запуска изменилась. Перечитайте её перед сохранением.");
}
