using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static partial class DiffLoadingProfile
{
    public static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        using var http = new HttpClient { BaseAddress = new(Environment.GetEnvironmentVariable("TODOGRAPH_URL") ?? "http://127.0.0.1:5207") };
        using var projects = JsonDocument.Parse(await http.GetStringAsync("/api/projects", token));
        var project = projects.RootElement.EnumerateArray().First();
        using var tasks = JsonDocument.Parse(await http.GetStringAsync($"/api/projects/{project.GetProperty("id").GetString()}/tasks", token));
        var task = tasks.RootElement.EnumerateArray().First(item => !item.GetProperty("isArchived").GetBoolean());
        var path = Environment.GetEnvironmentVariable("DIFF_TASK_PATH") ?? $"/projects/{project.GetProperty("id").GetString()}/tasks/{task.GetProperty("id").GetString()}";
        using var statusJson = JsonDocument.Parse(await http.GetStringAsync("/api" + path + "/git", token));
        var directory = statusJson.RootElement.GetProperty("worktreePath").GetString()!;
        var parent = statusJson.RootElement.GetProperty("originBaseRef").GetString();
        var repository = project.GetProperty("fullPath").GetString()!;
        await MeasureAsync(repository, directory, parent, "artifacts/task-git-diff/reader-profile/timing.json", token);
    }

    private static async Task MeasureAsync(string repository, string directory, string? parent, string outputFile, CancellationToken token, bool requireReady = false)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { repository, directory, parent }));
        await using var statusServices = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
        var timedStatus = new TimedStatusReader(statusServices.GetRequiredService<IGitStatusReader>());
        var services = new ServiceCollection().AddLogging().AddGitWorkspaces();
        services.AddSingleton<IGitStatusReader>(timedStatus);
        await using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IGitDiffReader>();
        var results = new List<object>();
        GitDiffSnapshot? snapshot = null;
        GitDiffVersion? expectedVersion = null;
        for (var sample = 0; sample < 5; sample++)
        {
            var timer = Stopwatch.StartNew();
            snapshot = await reader.ReadAsync(repository, directory, parent, false, token);
            var measurement = new { sample, totalMs = timer.Elapsed.TotalMilliseconds, statusMs = timedStatus.ElapsedMs,
                snapshot.State, snapshot.Message, snapshot.BaseRef, files = snapshot.Files.Count, snapshot.Version,
                snapshotSha256 = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot with { CapturedAt = DateTimeOffset.MinValue }))),
                status = timedStatus.LastSnapshot with { ObservedAt = DateTimeOffset.MinValue } };
            results.Add(measurement); Console.WriteLine(JsonSerializer.Serialize(measurement));
            if (requireReady && (snapshot.State != "Ready" || snapshot.Files.Count != 27 || snapshot.Files.Any(file => file.Patch is null)))
                throw new Exception("Expected a complete 27-file text snapshot: " + snapshot.Message);
            if (snapshot.State == "Ready")
            {
                expectedVersion ??= snapshot.Version;
                if (snapshot.Version != expectedVersion) throw new Exception("Fixture snapshot version changed between reads.");
            }
        }
        if (snapshot is { State: "Ready" })
        {
            var type = reader.GetType();
            var fingerprint = type.GetMethod("Fingerprint", BindingFlags.NonPublic | BindingFlags.Static)!;
            var safePath = type.GetMethod("SafePath", BindingFlags.NonPublic | BindingFlags.Static)!;
            var required = type.GetMethod("Required", BindingFlags.NonPublic | BindingFlags.Static)!;
            var raw = type.GetMethod("Raw", BindingFlags.NonPublic | BindingFlags.Static)!;
            var untracked = type.GetMethod("Untracked", BindingFlags.NonPublic | BindingFlags.Static)!;
            var diffArguments = type.GetMethod("DiffArguments", BindingFlags.NonPublic | BindingFlags.Static)!;
            async Task<string> Stage(string name, Func<Task<string>> action)
            {
                var timer = Stopwatch.StartNew(); var value = await action();
                var measurement = new { stage = name, ms = timer.Elapsed.TotalMilliseconds, chars = value.Length };
                results.Add(measurement); Console.WriteLine(JsonSerializer.Serialize(measurement)); return value;
            }
            Task<string> Invoke(MethodInfo method, params object?[] arguments) => (Task<string>)method.Invoke(null, arguments)!;
            await Stage("initial-base", () => Invoke(required, directory, new[] { "rev-parse", "--verify", "refs/remotes/" + snapshot.BaseRef }, token));
            await Stage("initial-head", () => Invoke(required, directory, new[] { "rev-parse", "--verify", "HEAD" }, token));
            await Stage("initial-raw", () => Invoke(raw, directory, snapshot.BaseCommit, token));
            await Stage("initial-untracked", () => Invoke(untracked, directory, token));
            await Stage("tracked-patch", () => Invoke(required, directory, diffArguments.Invoke(null, [snapshot.BaseCommit, true]), token));
            foreach (var file in snapshot.Files)
            {
                var timer = Stopwatch.StartNew();
                safePath.Invoke(null, [directory, file.Path]);
                var safePathMs = timer.Elapsed.TotalMilliseconds; timer.Restart();
                await (Task<string>)fingerprint.Invoke(null, [directory, file.Path, token])!;
                var measurement = new { file.Path, safePathMs, fingerprintMs = timer.Elapsed.TotalMilliseconds };
                results.Add(measurement); Console.WriteLine(JsonSerializer.Serialize(measurement));
            }
            await Stage("final-head", () => Invoke(required, directory, new[] { "rev-parse", "--verify", "HEAD" }, token));
            await Stage("final-base", () => Invoke(required, directory, new[] { "rev-parse", "--verify", "refs/remotes/" + snapshot.BaseRef }, token));
            await Stage("final-raw", () => Invoke(raw, directory, snapshot.BaseCommit, token));
            await Stage("final-untracked", () => Invoke(untracked, directory, token));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputFile))!);
        await File.WriteAllTextAsync(outputFile, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }), token);
    }

    private sealed class TimedStatusReader(IGitStatusReader inner) : IGitStatusReader
    {
        public double ElapsedMs { get; private set; }
        public GitStatusSnapshot LastSnapshot { get; private set; } = null!;
        public async Task<GitStatusSnapshot> ReadAsync(string repositoryPath, string? directory, string? parentBranch, bool fetchOrigin, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            var result = await inner.ReadAsync(repositoryPath, directory, parentBranch, fetchOrigin, token);
            ElapsedMs = timer.Elapsed.TotalMilliseconds;
            LastSnapshot = result;
            return result;
        }
    }
}
