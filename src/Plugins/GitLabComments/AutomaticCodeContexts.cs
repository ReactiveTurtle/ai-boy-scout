using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed record CodeRefreshState(string State, DateTimeOffset At, string? Error = null);

/// <summary>Read-only refresh is a server operation, not an implicit paid AI run.
/// UI reads saved results independently; no large foreground request barrier.</summary>
public sealed class AutomaticCodeContexts(ReviewStore store, IServiceScopeFactory scopes, ILogger<AutomaticCodeContexts> logger, Microsoft.Extensions.Configuration.IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (bool.TryParse(configuration["GitLabComments:AutomaticCodeContexts"], out var enabled) && !enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
                var worktrees = scope.ServiceProvider.GetRequiredService<WorktreeConnections>();
                var contexts = scope.ServiceProvider.GetRequiredService<DiscussionCodeContexts>();
                var reader = scope.ServiceProvider.GetRequiredService<GitLabReader>();
                var ownership = scope.ServiceProvider.GetRequiredService<IPluginProjectScope>();
                foreach (var project in store.All().Where(item => item.Enabled).GroupBy(item => item.ProjectId))
                {
                    if (!ownership.Allows("gitlab-comments", project.Key) || (await settings.DisabledAsync(project.Key, stoppingToken)).Contains("gitlab-comments")) continue;
                    foreach (var binding in worktrees.All(project.Key))
                    {
                        try
                        {
                            using var lease = store.ReviewLease(binding.SubscriptionId, new Guid("aa72ce9e-f8a8-4142-86c2-a4d118a35664"));
                            await worktrees.DemandCurrentAsync(project.Key, binding.SubscriptionId, binding.Directory, binding.Revision, stoppingToken);
                            var value = store.Read(project.Key, binding.SubscriptionId);
                            if (!value.Enabled || value.Error is not null || value.SynchronizedAt is null || DateTimeOffset.UtcNow - value.SynchronizedAt > TimeSpan.FromMinutes(5)) continue;
                            var snapshot = value.History.Last();
                            // Oldest check first prevents an inaccessible file from starving
                            // remaining discussions. No new UI/AI work is queued here.
                            var candidates = snapshot.Discussions.OrderBy(d => value.CodeContexts?.ContainsKey(d.Id) == true ? 0 : 1)
                                .ThenBy(d => value.CodeRefresh?.GetValueOrDefault(d.Id)?.At ?? DateTimeOffset.MinValue).ToArray();
                            var captured = 0;
                            foreach (var discussion in candidates)
                            {
                                stoppingToken.ThrowIfCancellationRequested();
                                var previous = value.CodeContexts?.GetValueOrDefault(discussion.Id);
                                var prior = value.CodeRefresh?.GetValueOrDefault(discussion.Id);
                                if (prior?.State is "Error" && DateTimeOffset.UtcNow - prior.At < TimeSpan.FromMinutes(1)) continue;
                                var same = previous is not null && previous.Version == discussion.Version && previous.Binding == ReviewIdentity.Binding(snapshot) &&
                                    TodoGraph.PluginSupport.PluginGit.Same(previous.Directory, binding.Directory) && previous.WorktreeRevision == binding.Revision;
                                if (same && DateTimeOffset.UtcNow - previous!.ObservedAt < TimeSpan.FromMinutes(2) && await contexts.IsCurrentAsync(project.Key, previous, stoppingToken) != false) continue;
                                if (captured++ >= 2) break;
                                await State("Checking");
                                try
                                {
                                    if ((await settings.DisabledAsync(project.Key, stoppingToken)).Contains("gitlab-comments")) break;
                                    await worktrees.DemandCurrentAsync(project.Key, binding.SubscriptionId, binding.Directory, binding.Revision, stoppingToken);
                                    var diff = await reader.ReviewDiffAsync(project.Key, snapshot, discussion, stoppingToken);
                                    var context = await contexts.CaptureAsync(project.Key, binding.Directory, binding.Revision, snapshot, discussion, diff, stoppingToken);
                                    await worktrees.DemandCurrentAsync(project.Key, binding.SubscriptionId, binding.Directory, binding.Revision, stoppingToken);
                                    if ((await settings.DisabledAsync(project.Key, stoppingToken)).Contains("gitlab-comments")) break;
                                    await store.ChangeAsync(project.Key, binding.SubscriptionId, current =>
                                    {
                                        if (current.Error is not null || current.History.LastOrDefault() is not { } latest || ReviewIdentity.Binding(latest) != context.Binding ||
                                            !latest.Discussions.Any(d => d.Id == context.DiscussionId && d.Version == context.Version)) return current;
                                        var observations = new Dictionary<string, DiscussionCodeContext>(current.CodeContexts ?? new Dictionary<string, DiscussionCodeContext>());
                                        if (!observations.TryGetValue(discussion.Id, out var newer) || newer.ObservedAt <= context.ObservedAt) observations[discussion.Id] = context;
                                        return current with { CodeContexts = observations, CodeRefresh = Set(current, discussion.Id, new("Ready", DateTimeOffset.UtcNow, context.Warning)) };
                                    }, stoppingToken);
                                }
                                catch (Exception error) when (error is not OutOfMemoryException && !stoppingToken.IsCancellationRequested)
                                { await State("Error", "Автоматическая проверка не завершена. Прежний снимок сохранён; проверьте доступ и повторите проверку."); }
                                async Task State(string state, string? error = null) => _ = await store.ChangeAsync(project.Key, binding.SubscriptionId,
                                    current => current with { CodeRefresh = Set(current, discussion.Id, new(state, DateTimeOffset.UtcNow, error)) }, stoppingToken);
                            }
                        }
                        catch (Exception error) when (error is not OutOfMemoryException && !stoppingToken.IsCancellationRequested)
                        { logger.LogDebug("Automatic GitLab code capture deferred ({FailureType}).", error.GetType().Name); }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning("Automatic GitLab code capture unavailable ({FailureType}).", error.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    private static Dictionary<string, CodeRefreshState> Set(Subscription current, string discussionId, CodeRefreshState state) =>
        new(current.CodeRefresh ?? new Dictionary<string, CodeRefreshState>()) { [discussionId] = state };
}
