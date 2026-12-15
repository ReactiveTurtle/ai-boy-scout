using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Worktrees;

/// <summary>Shares only the initial preparation window of read-only UI requests, not mutation checks.</summary>
public sealed class PluginGitChangesReader(IServiceScopeFactory scopes) : IPluginGitChangesReader
{
    private sealed record Key(Guid ProjectId, string Repository, string Directory);
    private sealed class Flight(Func<Task<PluginGitChangesSnapshot>> start)
    {
        public Lazy<Task<PluginGitChangesSnapshot>> Work { get; } = new(start, LazyThreadSafetyMode.ExecutionAndPublication);
    }
    private readonly object sync = new();
    private readonly Dictionary<Key, Flight> preparing = [];

    public async Task<PluginGitChangesSnapshot> ReadAsync(Guid projectId, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        directory = PluginGit.Address(directory);
        string repository;
        await using (var scope = scopes.CreateAsyncScope())
            repository = PluginGit.Address(await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().RepositoryAsync(projectId, token));
        token.ThrowIfCancellationRequested();
        // Keep path spelling in the key: existing plugin tokens include the supplied directory spelling.
        var key = new Key(projectId, repository, directory);
        Flight flight;
        lock (sync)
        {
            if (!preparing.TryGetValue(key, out flight!))
            {
                Flight? created = null;
                created = new Flight(() => CaptureAsync(key, created!));
                preparing.Add(key, flight = created);
            }
        }
        var work = flight.Work.Value;
        // If all observers depart, observe a later fault without retaining the result or request scopes.
        _ = work.ContinueWith(completed => { _ = completed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await work.WaitAsync(token);
    }

    private void Close(Key key, Flight flight)
    {
        lock (sync)
            if (preparing.TryGetValue(key, out var current) && ReferenceEquals(current, flight)) preparing.Remove(key);
    }

    private async Task<PluginGitChangesSnapshot> CaptureAsync(Key key, Flight flight)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var projects = scope.ServiceProvider.GetRequiredService<IPluginProjectContext>();
            var summaries = scope.ServiceProvider.GetRequiredService<IGitWorktreeSummaryReader>();
            var reader = scope.ServiceProvider.GetRequiredService<IGitWorktreeReader>();
            async Task DemandProject() {
                if (!PluginGit.Same(key.Repository, await projects.RepositoryAsync(key.ProjectId, token)))
                    throw new InvalidOperationException("Репозиторий проекта изменился. Перечитайте группы.");
            }
            await DemandProject();
            var before = await PluginGit.Observe(projects, summaries, key.ProjectId, key.Directory, token);
            // No request arriving after this point can inherit content read before that request began.
            Close(key, flight);
            var staged = await reader.ReadChangesAsync(key.Repository, before.Directory, "Staged", token);
            var unstaged = await reader.ReadChangesAsync(key.Repository, before.Directory, "Unstaged", token);
            var after = await PluginGit.Observe(projects, summaries, key.ProjectId, key.Directory, token);
            if (before.Token != after.Token) throw new InvalidOperationException("Index/HEAD изменился. Перечитайте группы.");
            await DemandProject();
            return new(before.Token, before.Head, before.Branch, staged, unstaged);
        }
        finally { Close(key, flight); }
    }
}
