using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

// Detached display facts only: no command permissions, process handles, logs or receipts.
internal sealed record LaunchIndicatorAction(string Id, string? State);
internal sealed record LaunchIndicator(string Name, string State, LaunchIndicatorAction[] Actions);
internal sealed record LaunchIndicators(string Directory, DateTimeOffset ObservedAt,
    IReadOnlyList<ApplicationLaunchPresentationEntry> LaunchPresentation, LaunchIndicator[] Services);

internal sealed class WorktreeLaunchIndicators : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 128 });
    private readonly ConcurrencyLimiter reads = new(new ConcurrencyLimiterOptions
    { PermitLimit = 3, QueueLimit = 48, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });

    internal async Task<LaunchIndicators> ReadAsync(WorktreeApplicationLaunch app, Guid project, string directory, CancellationToken token)
    {
        var path = WorktreeApplicationAddress.Full(directory);
        using var lease = await reads.AcquireAsync(1, token);
        if (!lease.IsAcquired) throw new InvalidOperationException("Очередь проверки запусков заполнена. Повторим при следующем обновлении.");
        return await app.ReadIndicatorsAsync(project, path, cache, token);
    }

    public void Dispose() { reads.Dispose(); cache.Dispose(); }
}

public sealed partial class WorktreeApplicationLaunch
{
    internal async Task<LaunchIndicators> ReadIndicatorsAsync(Guid projectId, string path, MemoryCache cache, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        if (WorktreeApplicationAddress.Same(project.FullPath, path)) throw new ArgumentException("Выберите дополнительную рабочую копию.");
        var (binding, provider) = await runtime.IndicatorProviderAsync(projectId, token);
        var profile = runtime.GetProfile(project);
        var key = (projectId, project.FullPath, path, binding, profile.Version);
        if (cache.TryGetValue(key, out LaunchIndicators? hit) && hit is not null)
            return hit with { LaunchPresentation = provider.LaunchPresentation };

        var owner = await Owner(project, path, token);
        var result = await runtime.IndicatorSnapshotAsync(project, owner, path, profile, provider, token);
        token.ThrowIfCancellationRequested();
        cache.Set(key, result, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(2)));
        return result;
    }
}

public sealed partial class TaskApplicationRuntime
{
    internal async Task<((string Plugin, long Revision), ApplicationLaunchProviderInfo)> IndicatorProviderAsync(Guid project, CancellationToken token)
    {
        var binding = launchBindings?.Read(project);
        if (binding?.PluginId is null || providers is null)
            throw new InvalidOperationException("Выберите провайдера запуска в настройках проекта.");
        var provider = (await providers.ReadAsync(project, token)).SingleOrDefault(p => p.PluginId == binding.PluginId);
        if (provider is not { Enabled: true }) throw new InvalidOperationException(provider?.Reason ?? "Провайдер запуска недоступен. Проверьте настройки проекта.");
        return ((binding.PluginId, binding.Revision), provider);
    }

    internal async Task<LaunchIndicators> IndicatorSnapshotAsync(Project project, IProcessWorkContext? owner, string path,
        ApplicationProfile profile, ApplicationLaunchProviderInfo provider, CancellationToken token)
    {
        // Inspect the existing runtime and journal without restoring, reconciling or stopping anything.
        var saved = owner is null || attempts is null ? [] : await attempts.IndicatorAttemptsAsync(project.Id, path, token);
        TaskApplicationStatus snapshot;
        lock (gate)
        {
            var instance = owner is null ? null : instances.GetValueOrDefault(owner.Id);
            if (instance is not null && (instance.ProjectId != project.Id || !WorktreeApplicationAddress.Same(instance.WorktreePath, path)))
                throw new InvalidOperationException("Рабочая копия запуска изменилась. Обновите список.");
            // Null disables the full preflight path (including Directory.Exists on client input).
            snapshot = Snapshot(project, owner, null, profile);
            var services = snapshot.Services.Select(service =>
            {
                var launch = instance?.ComponentLaunches?.GetValueOrDefault(service.Name) ?? instance?.Launch;
                var attempt = saved.FirstOrDefault(row => row.Intent.Action is null && row.Intent.Services.Any(s =>
                    (s.ComponentName ?? s.ServiceName) == service.Name));
                var state = launch is { Waiting: true } || attempt is not null &&
                    (attempt.State == "Unknown" || !attempt.OwnedByCurrentRuntime || launch?.Attempt?.Key.Id != attempt.Key.Id)
                    ? "Unknown" : launch is { StopRequested: true, Closed: false } ? "Stopping"
                    : launch?.Pending == true ? "Starting" : service.State;
                return service with { State = state };
            }).ToArray();
            snapshot = snapshot with { Services = services };
        }
        if (profile.IndependentComponents)
            snapshot = await AttachComponentActionsAsync(project, owner, path, snapshot, provider, token);
        return new(path, snapshot.ObservedAt, provider.LaunchPresentation, snapshot.Services.Select(service =>
            new LaunchIndicator(service.Name, service.State, service.Actions.Select(a => new LaunchIndicatorAction(a.Id, a.Operation?.State)).ToArray())).ToArray());
    }
}

public sealed partial class ApplicationLaunchAttempts
{
    internal async Task<ApplicationLaunchAttempt[]> IndicatorAttemptsAsync(Guid project, string path, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraph.Infrastructure.Persistence.TodoGraphDbContext>();
        return (await AtWorktreeRows(db, project, path, token)).Select(View).ToArray();
    }
}
