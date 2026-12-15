using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationLaunchIntent(IReadOnlyList<ApplicationServiceLaunchRequest> Services, ApplicationPresetOrigin? Preset)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationComponentAction? Action { get; init; }
}
public sealed record ApplicationLaunchAttemptKey(Guid ProjectId, Guid TaskId, Guid Id, long Revision);
public sealed record ApplicationLaunchAttempt(ApplicationLaunchAttemptKey Key, string PluginId, long BindingRevision,
    ApplicationLaunchIntent Intent, string State, int ReceivedHandles, bool OwnedByCurrentRuntime, string? Error,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Host-only write-ahead admission, not an executor or a registry of live processes.
/// A new runtime can discover but cannot resume or silently release an older runtime's attempt.</summary>
public sealed partial class ApplicationLaunchAttempts(IServiceScopeFactory scopes)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Guid runtimeId = Guid.NewGuid();

    // Synchronous host configuration writes already share the runtime gate. An abandoned durable claim
    // must fence profile/binding changes even before any task's async status has restored it in memory.
    internal bool HasActive(Guid projectId)
    {
        try
        {
            using var scope = scopes.CreateScope();
            return scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts
                .Any(row => row.ProjectId == projectId && row.State != "Completed" && row.State != "Cancelled");
        }
        catch (DbException error) { throw Storage(error); }
    }

    public async Task<ApplicationLaunchAttempt?> ReadActiveAsync(Guid projectId, Guid taskId, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await Active(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), projectId, taskId).Where(row => row.ComponentKey == "")
                .AsNoTracking().SingleOrDefaultAsync(token);
            return row is null ? null : View(row);
        }
        catch (DbException error) { throw Storage(error); }
    }

    public async Task<ApplicationLaunchAttempt?> ReadAtWorktreeAsync(Guid projectId, string directory, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await AtWorktree(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), projectId, directory, token);
            return row is null ? null : View(row);
        }
        catch (DbException error) { throw Storage(error); }
    }

    public async Task<ApplicationLaunchAttempt?> ReadByIdAsync(Guid projectId, Guid id, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == id, token);
            return row is null ? null : View(row);
        }
        catch (DbException error) { throw Storage(error); }
    }

    public async Task<ApplicationLaunchAttempt[]> ReadComponentsAsync(Guid projectId, Guid ownerId, string directory, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var rows = await AtWorktreeRows(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), projectId, directory, token);
            if (rows.Any(row => row.TaskId != ownerId || row.ComponentKey == ""))
                throw new InvalidOperationException("В worktree есть единый запуск либо попытка другого владельца. Независимый запуск не является обходом.");
            return rows.Select(View).Where(attempt => attempt.Intent.Action is null).ToArray();
        }
        catch (DbException error) { throw Storage(error); }
    }

    public Task<ApplicationLaunchAttempt> ReserveAsync(string pluginId, long bindingRevision, ApplicationLaunchIntent intent, CancellationToken token) =>
        ReserveCoreAsync(pluginId, bindingRevision, intent, null, component: false, token);

    public Task<ApplicationLaunchAttempt> ReserveComponentAsync(string pluginId, long bindingRevision, ApplicationLaunchIntent intent,
        Guid operationId, CancellationToken token)
    {
        if (operationId == Guid.Empty || intent.Services.Count != 1 || intent.Services[0].ComponentName is null)
            throw new ArgumentException("Передайте UUID команды и snapshot ровно одного компонента.");
        return ReserveCoreAsync(pluginId, bindingRevision, intent, operationId, component: true, token);
    }

    private async Task<ApplicationLaunchAttempt> ReserveCoreAsync(string pluginId, long bindingRevision,
        ApplicationLaunchIntent intent, Guid? operationId, bool component, CancellationToken token)
    {
        // Detach all caller-owned collections before the first await; never mutate an admitted snapshot.
        var json = JsonSerializer.Serialize(intent, Json);
        var captured = Decode(json);
        var first = captured.Services[0];
        var componentKey = ComponentKey(captured);
        if (component != (componentKey.Length > 0)) throw new ArgumentException("Тип reservation не соответствует snapshot компонента.");
        if (bindingRevision < 1 || !ApplicationLaunchBindings.ValidId(pluginId)) throw new ArgumentException("Укажите сохранённую привязку запуска.");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await CheckAdmission(db, first.ProjectId, first.OwnerId, pluginId, bindingRevision, first.WorktreePath, token);
            var ownerRows = await Active(db, first.ProjectId, first.OwnerId).AsNoTracking().ToArrayAsync(token);
            if (ownerRows.Any(row => Conflicts(row, captured))) throw ActiveAttempt();
            var directoryRows = await AtWorktreeRows(db, first.ProjectId, first.WorktreePath, token);
            if (directoryRows.Any(row => row.TaskId != first.OwnerId || Conflicts(row, captured) || row.PluginId != pluginId ||
                row.BindingRevision != bindingRevision || row.ProfileVersion != first.ProfileVersion))
                throw new InvalidOperationException("В этом worktree уже есть незавершённая попытка. Другой owner/task не разрешает повторный callback.");
            var now = DateTimeOffset.UtcNow;
            var row = new ApplicationLaunchAttemptRecord
            {
                Id = operationId ?? Guid.NewGuid(), ProjectId = first.ProjectId, TaskId = first.OwnerId, ComponentKey = componentKey, RuntimeId = runtimeId,
                PluginId = pluginId, BindingRevision = bindingRevision, ProfileVersion = first.ProfileVersion,
                WorktreePath = first.WorktreePath, IntentJson = json, Revision = 1, CreatedAt = now, UpdatedAt = now,
            };
            db.ApplicationLaunchAttempts.Add(row);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return View(row);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 or 1555 })
        { throw ActiveAttempt(); }
        catch (DbException error) { throw Storage(error); }
        catch (DbUpdateException error) { throw Storage(error); }
    }

    // Commit Dispatching BEFORE invoking the provider. Failure to commit is not permission to call it.
    public Task<ApplicationLaunchAttempt> BeginDispatchAsync(ApplicationLaunchAttemptKey key, CancellationToken token) =>
        Change(key, ["Reserved", "Starting"], async (db, row, intent) =>
        {
            if (row.ReceivedHandles >= intent.Services.Count) throw Stale();
            await CheckAdmission(db, row.ProjectId, row.TaskId, row.PluginId, row.BindingRevision, row.WorktreePath, token);
            row.State = "Dispatching";
        }, token);

    // Commit this receipt only AFTER the exact returned handle has joined the single runtime registry.
    public Task<ApplicationLaunchAttempt> RecordHandleAsync(ApplicationLaunchAttemptKey key, CancellationToken token) =>
        Change(key, ["Dispatching"], (_, row, intent) =>
        {
            row.ReceivedHandles++;
            row.State = row.ReceivedHandles == intent.Services.Count ? "Managed" : "Starting";
            return Task.CompletedTask;
        }, token);

    public Task<ApplicationLaunchAttempt> BeginCleanupAsync(ApplicationLaunchAttemptKey key, CancellationToken token) =>
        Change(key, ["Starting", "Managed"], (_, row, _) => { row.State = "Closing"; return Task.CompletedTask; }, token);

    // The caller must have disposed ALL known handles. Unknown/in-flight callbacks cannot use this path.
    public Task<ApplicationLaunchAttempt> CompleteCleanupAsync(ApplicationLaunchAttemptKey key, CancellationToken token) =>
        Change(key, ["Reserved", "Closing"], (_, row, _) =>
        { row.State = row.State == "Reserved" ? "Cancelled" : "Completed"; return Task.CompletedTask; }, token);

    public Task<ApplicationLaunchAttempt> MarkUnknownAsync(ApplicationLaunchAttemptKey key, string error, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(error)) throw new ArgumentException("Сохраните причину неопределённого результата.");
        return Change(key, ["Dispatching", "Starting", "Managed", "Closing"], (_, row, _) =>
        { row.State = "Unknown"; row.Error = error; return Task.CompletedTask; }, token);
    }

    private async Task<ApplicationLaunchAttempt> Change(ApplicationLaunchAttemptKey key, string[] allowed,
        Func<TodoGraphDbContext, ApplicationLaunchAttemptRecord, ApplicationLaunchIntent, Task> change, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.ApplicationLaunchAttempts.SingleOrDefaultAsync(item => item.Id == key.Id &&
                item.ProjectId == key.ProjectId && item.TaskId == key.TaskId, token) ?? throw Stale();
            var current = View(row); // Validate persisted state before any write, including cleanup.
            if (!current.OwnedByCurrentRuntime || row.Revision != key.Revision || row.Revision == long.MaxValue || !allowed.Contains(row.State)) throw Stale();
            await change(db, row, current.Intent);
            row.Revision++;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return View(row);
        }
        catch (DbUpdateConcurrencyException) { throw Stale(); }
        catch (DbException error) { throw Storage(error); }
        catch (DbUpdateException error) { throw Storage(error); }
    }

    private static IQueryable<ApplicationLaunchAttemptRecord> Active(TodoGraphDbContext db, Guid projectId, Guid taskId) =>
        db.ApplicationLaunchAttempts.Where(row => row.ProjectId == projectId && row.TaskId == taskId && row.State != "Completed" && row.State != "Cancelled");

    private static async Task<ApplicationLaunchAttemptRecord?> AtWorktree(TodoGraphDbContext db, Guid projectId, string directory, CancellationToken token)
    {
        var rows = await AtWorktreeRows(db, projectId, directory, token);
        // Legacy callers only need the directory fence. Component consumers address every exact ID.
        return rows.OrderByDescending(row => row.State == "Unknown").ThenBy(row => row.CreatedAt).ThenBy(row => row.Id).FirstOrDefault();
    }

    private static async Task<ApplicationLaunchAttemptRecord[]> AtWorktreeRows(TodoGraphDbContext db, Guid projectId, string directory, CancellationToken token)
    {
        // Compare using the same OS path semantics as the managed registry. SQLite
        // upper()/NOCASE alone is not equivalent for non-ASCII Windows paths.
        var rows = await db.ApplicationLaunchAttempts.AsNoTracking().Where(row => row.ProjectId == projectId &&
            row.State != "Completed" && row.State != "Cancelled").ToArrayAsync(token);
        var matches = rows.Where(row => WorktreeApplicationAddress.Same(row.WorktreePath, directory)).ToArray();
        if (matches.Length > 1 && (matches.Any(row => row.ComponentKey.Length == 0) ||
            matches.Select(row => row.TaskId).Distinct().Count() != 1 || matches.Select(row => row.ProfileVersion).Distinct().Count() != 1 ||
            matches.Select(row => (row.PluginId, row.BindingRevision)).Distinct().Count() != 1 ||
            matches.Select(row => row.ComponentKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != matches.Length))
            throw new IOException("В worktree сохранены несовместимые активные попытки. Сверьте исходные квитанции; новый запуск запрещён.");
        return matches;
    }

    private async Task CheckAdmission(TodoGraphDbContext db, Guid projectId, Guid taskId, string pluginId, long revision,
        string worktree, CancellationToken token)
    {
        _ = await AtWorktreeRows(db, projectId, worktree, token);
        if (!await db.ProjectApplicationLaunchBindings.AnyAsync(row => row.ProjectId == projectId && row.PluginId == pluginId && row.Revision == revision, token))
            throw new InvalidOperationException("Привязка запуска изменилась. Перечитайте статус перед запуском.");
        var project = await db.Projects.Where(row => row.Id == projectId)
            .Select(row => new { row.FullPath, TaskAllowed = row.Tasks.Any(task => task.Id == taskId && !task.IsArchived) }).SingleOrDefaultAsync(token);
        if (project is null) throw new InvalidOperationException("Проект недоступен для запуска.");
        if (!project.TaskAllowed)
        {
            var workspace = await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(row => row.Id == taskId && row.ProjectId == projectId && !row.IsArchived, token);
            if (workspace?.WorktreePath is null || !WorktreeApplicationAddress.Same(workspace.WorktreePath, worktree) ||
                !WorktreeApplicationAddress.Same(workspace.RepositoryPath, project.FullPath))
                throw new InvalidOperationException("Исходный контекст запуска не принадлежит этому проекту/worktree или архивирован.");
            WorktreeApplicationAddress.DemandPlain(worktree);
            await using var scope = scopes.CreateAsyncScope();
            var git = scope.ServiceProvider.GetRequiredService<IGitWorktreeIdentityReader>();
            var state = await git.ReadAsync(project.FullPath, worktree, token);
            if (state.State != "Ready") throw new InvalidOperationException(state.Message ?? "Worktree больше не доступен проекту. Вызов провайдера не разрешён.");
        }
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.FullPath)).Equals(Path.TrimEndingDirectorySeparator(worktree), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Основная копия проекта не является worktree запуска задачи.");
    }

    private ApplicationLaunchAttempt View(ApplicationLaunchAttemptRecord row)
    {
        var intent = Decode(row.IntentJson);
        var first = intent.Services[0];
        var count = intent.Services.Count;
        var validProgress = row.State switch
        {
            "Reserved" or "Cancelled" => row.ReceivedHandles == 0,
            "Dispatching" => row.ReceivedHandles >= 0 && row.ReceivedHandles < count,
            "Starting" => row.ReceivedHandles > 0 && row.ReceivedHandles < count,
            "Managed" => row.ReceivedHandles == count,
            "Closing" or "Completed" => row.ReceivedHandles > 0 && row.ReceivedHandles <= count,
            "Unknown" => row.ReceivedHandles >= 0 && row.ReceivedHandles <= count && !string.IsNullOrWhiteSpace(row.Error),
            _ => false,
        };
        if (!validProgress || row.Id == Guid.Empty || row.RuntimeId == Guid.Empty || row.Revision < 1 || row.BindingRevision < 1 ||
            !ApplicationLaunchBindings.ValidId(row.PluginId) || first.ProjectId != row.ProjectId || first.OwnerId != row.TaskId ||
            first.ProfileVersion != row.ProfileVersion || first.WorktreePath != row.WorktreePath || row.ComponentKey != ComponentKey(intent))
            throw new IOException("Журнал запуска повреждён. Повторный запуск не разрешён; восстановите хранилище.");
        return new(new(row.ProjectId, row.TaskId, row.Id, row.Revision), row.PluginId, row.BindingRevision, intent,
            row.State, row.ReceivedHandles, row.RuntimeId == runtimeId, row.Error, row.CreatedAt, row.UpdatedAt);
    }

    private static ApplicationLaunchIntent Decode(string json)
    {
        try
        {
            var intent = JsonSerializer.Deserialize<ApplicationLaunchIntent>(json, Json);
            if (intent?.Services is not { Count: > 0 } services || services[0] is not { } first || first.ProjectId == Guid.Empty ||
                first.OwnerId == Guid.Empty || string.IsNullOrWhiteSpace(first.ProfileVersion) || !Path.IsPathFullyQualified(first.WorktreePath) ||
                services.Any(item => item is null || item.ProjectId != first.ProjectId || item.OwnerId != first.OwnerId ||
                    item.ProfileVersion != first.ProfileVersion || item.WorktreePath != first.WorktreePath ||
                    item.OwnerLabel != first.OwnerLabel || string.IsNullOrWhiteSpace(item.ServiceName) ||
                    string.IsNullOrWhiteSpace(item.ScriptPath) || item.Ports is null ||
                    (item.SelectedComponents is null) != (first.SelectedComponents is null) ||
                    !(item.SelectedComponents ?? []).SequenceEqual(first.SelectedComponents ?? [], StringComparer.Ordinal)) ||
                services.Select(item => item.ServiceName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != services.Count)
                throw new JsonException("Несогласованный snapshot запуска.");
            if (first.ComponentName is { } component && (services.Count != 1 || component != first.ServiceName || component.Length is < 1 or > 64 ||
                !char.IsAsciiLetter(component[0]) || component.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-')) ||
                first.SelectedComponents is not { Count: 1 } || first.SelectedComponents[0] != component))
                throw new JsonException("Несогласованный snapshot независимого компонента.");
            if (intent.Action is { } action && (services.Count != 1 || action.Component != first.ComponentName ||
                string.IsNullOrWhiteSpace(action.Id) || action.Id.Length > 48 || string.IsNullOrWhiteSpace(action.Contract) || action.Contract.Length > 128 ||
                string.IsNullOrWhiteSpace(action.Title) || action.Title.Length > 80 || string.IsNullOrWhiteSpace(action.Description) || action.Description.Length > 1000))
                throw new JsonException("Несогласованный snapshot действия компонента.");
            return intent with { Services = Array.AsReadOnly(services.Select(item => item with
                { Ports = Array.AsReadOnly(item.Ports.ToArray()), SelectedComponents = item.SelectedComponents is null ? null : Array.AsReadOnly(item.SelectedComponents.ToArray()) }).ToArray()) };
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException)
        { throw new IOException("Не удалось прочитать контекст попытки запуска. Повторный запуск не разрешён.", error); }
    }

    private static InvalidOperationException Stale() => new("Попытка запуска изменилась или принадлежит прежнему runtime. Перечитайте статус; callback не разрешён.");
    private static InvalidOperationException ActiveAttempt() => new("У задачи уже есть незавершённая попытка запуска. Перечитайте её результат; повторный callback не разрешён.");
    private static IOException Storage(Exception error) => new("Хранилище попыток запуска недоступно. Запуск и автоматический повтор не разрешены; восстановите доступ к хранилищу.", error);
}
