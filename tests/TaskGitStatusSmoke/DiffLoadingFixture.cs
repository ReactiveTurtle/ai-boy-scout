using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class DiffLoadingProfile
{
    public static async Task RunFixtureAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
        var existing = Environment.GetEnvironmentVariable("DIFF_PROFILE_FIXTURE");
        var root = Path.GetFullPath(existing ?? Path.Combine("artifacts", "task-git-diff", "fixture-" + Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(root, "project"); var worktree = Path.Combine(root, "рабочая папка задачи");
        var marker = Path.Combine(root, "fixture.json");
        if (existing is null)
        {
            Directory.CreateDirectory(repository);
            await Git(repository, token, "init", "--initial-branch=main");
            await Git(repository, token, "config", "user.name", "Diff loading fixture");
            await Git(repository, token, "config", "user.email", "fixture@example.invalid");
            await Git(repository, token, "config", "core.autocrlf", "false");
            for (var index = 0; index < 27; index++)
            {
                var path = Path.Combine(repository, "src", "module-" + index % 5, $"file-{index:00}.ts");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, string.Join('\n', Enumerable.Range(0, 45).Select(line => $"export const value{line} = 'original {index:00}';")) + "\n", token);
            }
            await Git(repository, token, "add", "."); await Git(repository, token, "commit", "-m", "fixture baseline");
            var baseline = await Git(repository, token, "rev-parse", "HEAD");
            await Git(repository, token, "update-ref", "refs/remotes/origin/feature/base", baseline.Trim());
            await Git(repository, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "fixture/task", worktree, "HEAD");
            foreach (var file in Directory.EnumerateFiles(Path.Combine(worktree, "src"), "*.ts", SearchOption.AllDirectories))
                await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file, token)).Replace("original", "modified"), token);
            await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { kind = "diff-loading-fixture-v1", repository, worktree, baseline = baseline.Trim() }), token);
        }
        else
        {
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(marker, token));
            if (manifest.RootElement.GetProperty("kind").GetString() != "diff-loading-fixture-v1" ||
                manifest.RootElement.GetProperty("repository").GetString() != repository || manifest.RootElement.GetProperty("worktree").GetString() != worktree)
                throw new Exception("Only reuse this test's own fixture with matching manifest paths.");
        }
        var head = await Git(worktree, token, "rev-parse", "HEAD");
        if ((await Git(repository, token, "for-each-ref", "--format=%(upstream)", "refs/heads/fixture/task")).Trim().Length != 0)
            throw new Exception("Fixture branch must have no upstream.");
        var gitDirectory = (await Git(worktree, token, "rev-parse", "--absolute-git-dir")).Trim();
        var indexBefore = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
        var contentBefore = Content(worktree);
        var label = Environment.GetEnvironmentVariable("DIFF_PROFILE_LABEL") ?? "before";
        if (label is not ("before" or "after")) throw new Exception("DIFF_PROFILE_LABEL must be before or after.");
        await MeasureAsync(repository, worktree, "feature/base", Path.Combine(root, label + ".json"), token, requireReady: true);
        var indexAfter = await File.ReadAllBytesAsync(Path.Combine(gitDirectory, "index"), token);
        if (head != await Git(worktree, token, "rev-parse", "HEAD") || !indexBefore.SequenceEqual(indexAfter))
            throw new Exception("Profiling changed fixture HEAD or index.");
        if (!contentBefore.SequenceEqual(Content(worktree))) throw new Exception("Profiling changed fixture file bytes.");
        Console.WriteLine("PASS immutable fixture profile; reuse DIFF_PROFILE_FIXTURE=" + root);
    }

    private static string[] Content(string worktree) => Directory.EnumerateFiles(Path.Combine(worktree, "src"), "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => path + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();

    private static async Task<string> Git(string directory, CancellationToken token, params string[] arguments)
    {
        var start = new ProcessStartInfo("git.exe") { WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add("--no-optional-locks");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
        if (process.ExitCode != 0) throw new Exception("Fixture Git failed: " + await stderr);
        return await stdout;
    }
}
