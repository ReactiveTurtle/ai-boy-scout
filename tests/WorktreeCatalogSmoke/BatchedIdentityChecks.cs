using System.Diagnostics;
using System.Text.Json;
using ModuleContracts.GitWorkspaces;

internal static class BatchedIdentityChecks
{
    internal static async Task RunAsync(string output, string root, IGitWorktreeSummaryReader reader, CancellationToken token)
    {
        var directory = Path.Combine(output, "identity-guard");
        await Git(root, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "identity-guard", directory, "main");
        var ready = await reader.ReadWorktreeAsync(root, directory, token);
        Check(ready.Summary.State == "Ready", "Valid batched identity rejected");
        Directory.Move(directory, directory + "-saved");
        Directory.CreateDirectory(directory);
        await Git(directory, token, "init", "--initial-branch=foreign");
        await Rejected("wrong-common");
        Directory.Move(directory, directory + "-foreign");
        Directory.CreateDirectory(directory); // Falls through to the enclosing repository, not the registered root.
        await Rejected("wrong-root");
        if (!OperatingSystem.IsWindows())
        {
            var multiline = Path.Combine(output, "identity\nnewline");
            await Git(root, token, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "identity-newline", multiline, "main");
            Check((await reader.ReadWorktreeAsync(root, multiline, token)).Summary.State == "Ready", "Multiline identity fallback broke valid worktree");
        }
        Console.WriteLine("PASS batched identity: valid registration, wrong common/root rejected before status; newline fallback on non-Windows.");

        async Task Rejected(string name)
        {
            var trace = Path.GetFullPath(Path.Combine(output, name + "-trace.jsonl"));
            var previous = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
            GitWorktreeListEntry observed;
            try
            {
                Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
                observed = await reader.ReadWorktreeAsync(root, directory, token);
            }
            finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", previous); }
            Check(observed.Summary.State != "Ready" && observed.Summary.IsDirty is null && observed.Summary.ChangedFileCount is null,
                name + " fabricated a clean/count observation");
            var events = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line));
            Check(!events.Any(e => e.GetProperty("event").GetString() == "cmd_name" && e.GetProperty("name").GetString() == "status"),
                name + " ran status before identity was accepted");
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Git(string directory, CancellationToken token, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token); var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token); await output;
        Check(process.ExitCode == 0, await error);
    }
}
