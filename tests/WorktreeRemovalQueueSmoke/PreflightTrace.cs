using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal sealed class PreflightTrace(IGitWorktreeSummaryReader inner, string file) : IGitWorktreeSummaryReader
{
    private readonly object gate = new();
    internal static void Add(IServiceCollection services, string file)
    {
        var original = services.Last(item => item.ServiceType == typeof(IGitWorktreeSummaryReader));
        services.Remove(original);
        services.AddSingleton<IGitWorktreeSummaryReader>(provider => new PreflightTrace((IGitWorktreeSummaryReader)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), file));
    }
    public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token) => Read("inventory", repository, () => inner.ReadAsync(repository, token));
    public Task<GitWorktreeListEntry> ReadWorktreeAsync(string repository, string directory, CancellationToken token) => Read("worktree", directory, () => inner.ReadWorktreeAsync(repository, directory, token));
    private async Task<T> Read<T>(string kind, string path, Func<Task<T>> read)
    {
        var id = Guid.NewGuid(); var clock = Stopwatch.StartNew(); Write(new { id, kind, path, state = "start", at = DateTimeOffset.UtcNow });
        try { var result = await read(); Write(new { id, state = "completed", elapsedMs = clock.ElapsedMilliseconds }); return result; }
        catch (Exception error) { Write(new { id, state = "error", elapsedMs = clock.ElapsedMilliseconds, type = error.GetType().Name, message = error.Message }); throw; }
    }
    private void Write(object value) { lock (gate) File.AppendAllText(file, JsonSerializer.Serialize(value) + "\n"); }
}
