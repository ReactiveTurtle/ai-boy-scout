using System.Diagnostics;
using System.Text.Json;
using ModuleContracts.GitWorkspaces;

internal static class RecreatedDiffChecks
{
    public static async Task RunAsync(Func<Task<GitDiffSnapshot>> read, string repository, string worktree, string output,
        Func<string, string[], Task<string>> git, CancellationToken token)
    {
        var gitDirectory = await git(worktree, ["rev-parse", "--absolute-git-dir"]);
        var indexPath = Path.Combine(gitDirectory, "index");
        var common = await git(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"]);
        var configPath = Path.Combine(common, "config");
        var initialIndex = await File.ReadAllBytesAsync(indexPath, token);
        var initialConfig = await File.ReadAllBytesAsync(configPath, token);
        var initialHead = await git(worktree, ["rev-parse", "HEAD"]);
        var deleted = Path.Combine(worktree, "deleted.txt");
        var evidence = new List<object>();
        var hookDirectory = Path.Combine(output, "diff-read-hooks"); Directory.CreateDirectory(hookDirectory);
        var marker = Path.Combine(hookDirectory, "post-index-change-ran");
        var hook = Path.Combine(hookDirectory, "post-index-change");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nprintf '%s\\n' \"$GIT_INDEX_FILE\" >> '" + marker.Replace('\\', '/') + "'\n", token);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await git(repository, ["config", "core.hooksPath", hookDirectory]);
            await git(repository, ["config", "core.splitIndex", "true"]);
            // Positive control: the same native read-tree invokes the hook without the API override,
            // but still operates exclusively on a fixture-owned alternate index.
            var controlDirectory = Path.Combine(output, "diff-index-control"); Directory.CreateDirectory(controlDirectory);
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "git.exe" : "git")
            { WorkingDirectory = worktree, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in new[] { "-c", "core.splitIndex=false", "read-tree", "HEAD" }) start.ArgumentList.Add(argument);
            start.Environment["GIT_INDEX_FILE"] = Path.Combine(controlDirectory, "index");
            using (var process = Process.Start(start)!)
            {
                var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);
                Check(process.ExitCode == 0, "Native alternate-index control failed: " + await stdout + await stderr);
            }
            Check(File.Exists(marker), "Positive control must prove that post-index-change is executable");
            File.Delete(marker);
            var configured = await File.ReadAllBytesAsync(configPath, token);
            var sharedIndexes = Directory.GetFiles(gitDirectory, "sharedindex.*").Order(StringComparer.Ordinal).ToArray();
            async Task<GitDiffSnapshot> Observed()
            {
                var before = await File.ReadAllBytesAsync(indexPath, token);
                var snapshot = await read();
                Check(snapshot.State == "Ready", "Recreated-file Diff unavailable: " + snapshot.Message);
                var afterIndex = await File.ReadAllBytesAsync(indexPath, token);
                var afterConfig = await File.ReadAllBytesAsync(configPath, token);
                Check(before.SequenceEqual(afterIndex), "Read never changes the real index, including a staged deletion");
                Check(configured.SequenceEqual(afterConfig), "Read never persists its Git overrides");
                Check(await git(worktree, ["rev-parse", "HEAD"]) == initialHead, "Read leaves HEAD unchanged");
                Check(!File.Exists(marker), "Private index preparation must disable post-index-change hooks");
                Check(sharedIndexes.SequenceEqual(Directory.GetFiles(gitDirectory, "sharedindex.*").Order(StringComparer.Ordinal)),
                    "Private read cannot create repository shared-index artifacts");
                return snapshot;
            }
            async Task CheckFile(byte[] bytes, string kind, string label, bool identical = false)
            {
                await File.WriteAllBytesAsync(deleted, bytes, token);
                var snapshot = await Observed();
                var files = snapshot.Files.Where(file => file.Path == "deleted.txt").ToArray();
                if (identical) Check(files.Length == 0, "Exact restored baseline has no net Diff, not deletion/addition");
                else
                {
                    Check(files.Length == 1 && files[0] is { Status: "Modified", Source: "Untracked" } && files[0].Kind == kind,
                        "One net modified file, truthfully outside the index: " + label);
                    if (kind == "Text") Check(files[0].Patch!.Contains("-deleted content") && !files[0].Patch!.Contains("new file mode") &&
                        !files[0].Patch!.Contains("deleted file mode"), "Patch compares baseline to actual content, not /dev/null");
                    if (kind == "Unavailable") Check(files[0].Message!.Contains("Восстановленный файл") && !files[0].Message!.Contains("не читалось"),
                        "Large recreated-file message must not deny Git's native content comparison");
                    evidence.Add(new { label, file = files[0] });
                }
                var afterContent = await File.ReadAllBytesAsync(deleted, token);
                Check(bytes.SequenceEqual(afterContent), "Read leaves recreated content untouched");
                File.Delete(deleted);
            }
            await CheckFile("restored content\n"u8.ToArray(), "Text", "committed deletion/recreated text");
            await CheckFile("deleted content\n"u8.ToArray(), "Text", "identical restoration", identical: true);
            await CheckFile([], "Text", "empty restoration");
            await CheckFile([0, 255, 1, 0], "Binary", "binary restoration");
            await CheckFile(new byte[2 * 1024 * 1024 + 10], "Unavailable", "large restoration");
            await git(worktree, ["-c", "core.hooksPath=/dev/null", "-c", "core.splitIndex=false", "update-index", "--force-remove", "--", "shared.txt"]);
            var staged = await Observed();
            var shared = staged.Files.Where(file => file.Path == "shared.txt").ToArray();
            Check(shared.Length == 1 && shared[0] is { Status: "Modified", Source: "Untracked", Kind: "Text" } &&
                shared[0].Patch!.Contains("-remote change") && shared[0].Patch!.Contains("+task change"),
                "Staged index deletion plus preserved file is one net origin-to-worktree Diff");
            evidence.Add(new { label = "staged deletion", file = shared[0] });
        }
        finally
        {
            if (File.Exists(deleted)) File.Delete(deleted); // This fixture owns the originally absent path.
            await File.WriteAllBytesAsync(indexPath, initialIndex, token);
            await File.WriteAllBytesAsync(configPath, initialConfig, token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "recreated-diff-result.json"),
            JsonSerializer.Serialize(new { evidence, actualHookControl = true, realIndexAndConfigPreserved = true }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS recreated-file net Diff: committed/staged deletion, exact/text/empty/binary/large restoration; one origin comparison, no duplicate path; real index/HEAD/config/files preserved; native hook control and API override.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
