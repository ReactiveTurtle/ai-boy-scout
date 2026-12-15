using System.Diagnostics;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class ReadOnlyRemovalTiming
{
    internal static async Task RunAsync(string repository, string directory)
    {
        var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-removal-read-timing", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var services = new ServiceCollection(); services.AddGitWorkspaces(); await using var provider = services.BuildServiceProvider();
        var summary = provider.GetRequiredService<IGitWorktreeSummaryReader>(); var reader = provider.GetRequiredService<IGitWorktreeReader>();
        var observations = new List<object>();
        async Task Measure(string label, Func<Task<object>> read)
        {
            var clock = Stopwatch.StartNew();
            try { var result = await read(); observations.Add(new { label, elapsedMs = clock.ElapsedMilliseconds, result }); }
            catch (Exception error) { observations.Add(new { label, elapsedMs = clock.ElapsedMilliseconds, error = error.GetType().Name, message = error.Message }); }
            Console.WriteLine(JsonSerializer.Serialize(observations[^1]));
        }
        await Measure("full inventory/summary", async () => { var view = await summary.ReadAsync(repository, token); return new { count = view.Worktrees.Count }; });
        await Measure("exact worktree summary", async () => { var view = await summary.ReadWorktreeAsync(repository, directory, token); return new { view.Summary.State, view.Summary.Message }; });
        await Measure("exact status used before mutation", async () => { var view = await reader.ReadStatusAsync(repository, directory, null, false, token); return new { view.State }; });
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { repository, directory, observations, mutationExecuted = false }), token);
        Console.WriteLine("Read-only removal preflight timings: " + output);
    }
}
