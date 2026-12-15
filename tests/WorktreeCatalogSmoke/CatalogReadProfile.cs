using System.Diagnostics;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class CatalogReadProfile
{
    internal static async Task RunAsync(string repository, string output)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        var trace = Path.Combine(output, "git-trace"); Directory.CreateDirectory(trace);
        var previous = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
        try
        {
            await using var services = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
            var reader = services.GetRequiredService<IGitWorktreeSummaryReader>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var rounds = new List<object>();
            for (var round = 0; round < 3; round++)
            {
                var watch = Stopwatch.StartNew();
                var snapshot = await reader.ReadAsync(repository, deadline.Token);
                rounds.Add(new { round, ms = watch.Elapsed.TotalMilliseconds, snapshot });
                Console.WriteLine($"Catalog round {round}: {watch.Elapsed.TotalMilliseconds:F1} ms, {snapshot.Worktrees.Count} worktrees");
            }
            var commands = new List<object>();
            foreach (var file in Directory.GetFiles(trace))
            {
                using var start = JsonDocument.Parse(File.ReadLines(file).First(line => line.Contains("\"event\":\"start\"")));
                using var exit = JsonDocument.Parse(File.ReadLines(file).First(line => line.Contains("\"event\":\"exit\"")));
                commands.Add(new { argv = start.RootElement.GetProperty("argv").EnumerateArray().Select(x => x.GetString()).ToArray(),
                    seconds = exit.RootElement.GetProperty("t_abs").GetDouble(), code = exit.RootElement.GetProperty("code").GetInt32() });
            }
            await File.WriteAllTextAsync(Path.Combine(output, "profile.json"), JsonSerializer.Serialize(new { rounds, commands }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Profile saved: " + output);
        }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", previous); }
    }
}
