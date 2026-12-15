using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.GitChangesPlugin;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class ReviewFileChecks
{
    public static async Task RunAsync(string output, HttpClient http, IServiceProvider services, CancellationToken token)
    {
        var root = Path.Combine(output, "review-file-speed"); Directory.CreateDirectory(root);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Review fixture"); await Git("config", "user.email", "review@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "selected[1].txt"), "before\n", token);
        await Git("add", "."); await Git("commit", "-m", "baseline"); await Git("checkout", "--no-track", "-b", "feature/review", "main");
        await File.WriteAllTextAsync(Path.Combine(root, "selected[1].txt"), "after\n", token);
        for (var i = 0; i < 80; i++) await File.WriteAllTextAsync(Path.Combine(root, $"neighbor-{i:000}.txt"), $"neighbor {i}\n", token);
        Guid projectId;
        await using (var scope = services.CreateAsyncScope())
        { var project = Project.Create("Review speed", root); projectId = project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token); }
        var local = services.GetRequiredService<IGitWorktreeReader>(); var parent = services.GetRequiredService<IGitParentDiffReader>();
        var reader = services.GetRequiredService<IGitReviewFileReader>();
        var before = await Fingerprint(); var measures = new List<object>();
        foreach (var comparison in new[] { "Unstaged", "Parent" })
        {
            var clock = Stopwatch.StartNew(); var full = await Snapshot(); var fullMs = clock.Elapsed.TotalMilliseconds;
            var file = full.Files.Single(x => x.Path == "selected[1].txt");
            var trace = Path.Combine(output, "review-file-" + comparison + ".jsonl"); var priorTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
            RepositoryCommentDetail saved;
            var request = new AddRepositoryComment(Guid.NewGuid(), root, comparison, file.Id, file.Version!, "Быстрое замечание", new("New", 1));
            double saveMs;
            try
            {
                Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace.Replace('\\', '/'));
                clock.Restart(); saved = await Save(request); saveMs = clock.Elapsed.TotalMilliseconds;
            }
            finally { Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", priorTrace); }
            Check(saved.Patch == file.Patch && saved.Comment.Target.FileVersion == file.Version && saved.Comment.Target.Line?.Text == "after", "Selected server patch/quote/version differs from the canonical full viewer");
            Check(saved.Comment.Target.SnapshotVersion != full.Version, "Selection must not pretend to be the whole group version");
            var starts = (await File.ReadAllLinesAsync(trace, token)).Select(line => JsonSerializer.Deserialize<JsonElement>(line))
                .Where(item => item.GetProperty("event").GetString() == "start")
                .Select(item => item.GetProperty("argv").EnumerateArray().Select(arg => arg.GetString()).ToArray()).ToArray();
            var patches = starts.Where(argv => argv.Contains("--patch") || argv.Contains("--no-index")).ToArray();
            Check(patches.Length == 1 && patches.All(argv => argv.Last() == "selected[1].txt"), "Comment save generated a neighbor/full-group patch");
            var selectedClock = Stopwatch.StartNew(); var selected = await reader.ReadAsync(root, root, comparison, file.Id, file.Version!, null, token);
            var selectedMs = selectedClock.Elapsed.TotalMilliseconds;
            Check(selected.Files.Count == 1 && selected.Files[0] == file, "Single-file capture disagrees with the full viewer");
            Check((await Save(request)).Comment.Id == saved.Comment.Id, "Exact replay duplicated a comment");
            await File.AppendAllTextAsync(Path.Combine(root, "neighbor-000.txt"), "unrelated edit\n", token);
            Check((await Save(request with { RequestId = Guid.NewGuid() })).Comment.Target.FileVersion == file.Version, "Unrelated file edit invalidated selected content");
            using (var conflict = await http.PostAsJsonAsync($"/api/plugins/git-changes/projects/{projectId}/review/comments", request with { Text = "changed payload" }, token))
                Check(conflict.StatusCode == HttpStatusCode.Conflict, "RequestId accepted changed payload");
            measures.Add(new { comparison, fullMs, selectedMs, saveMs, fullFiles = full.Files.Count, patchCommands = patches.Length, speedup = fullMs / selectedMs });
            Console.WriteLine($"PERF {comparison}: full {fullMs:F0}ms/{full.Files.Count} files, selected {selectedMs:F0}ms, HTTP save {saveMs:F0}ms; patches={patches.Length}");
            Task<GitDiffSnapshot> Snapshot() => comparison == "Parent" ? parent.ReadParentChangesAsync(root, root, token) : local.ReadChangesAsync(root, root, comparison, token);
        }
        // The fixture intentionally changed one neighbor; check everything else remains untouched.
        await File.WriteAllTextAsync(Path.Combine(root, "neighbor-000.txt"), "neighbor 0\n", token);
        Check(await Fingerprint() == before, "Capture/save/replay changed Git or working content");
        var observed = await local.ReadChangesAsync(root, root, "Unstaged", token); var target = observed.Files.Single(x => x.Path == "selected[1].txt");
        await File.AppendAllTextAsync(Path.Combine(root, target.Path), "stale\n", token);
        await Reject(() => reader.ReadAsync(root, root, "Unstaged", target.Id, target.Version!, null, token));
        foreach (var invalid in new[] { Path.Combine(root, "nested"), Path.Combine(output, "missing"), "relative" })
            await Reject(() => reader.ReadAsync(root, invalid, "Unstaged", target.Id, target.Version!, null, token));
        var foreign = Path.Combine(output, "foreign-review-repository"); Directory.CreateDirectory(foreign);
        var init = new ProcessStartInfo("git") { WorkingDirectory = foreign, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "init", "--initial-branch=main" }) init.ArgumentList.Add(argument);
        using (var process = Process.Start(init)!) { await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Foreign fixture init"); }
        await Reject(() => reader.ReadAsync(root, foreign, "Unstaged", target.Id, target.Version!, null, token));
        // File-level remarks still support an explicit MetadataOnly limitation (no invented quote).
        await File.WriteAllBytesAsync(Path.Combine(root, "large-unavailable.bin"), new byte[3 * 1024 * 1024], token);
        var limited = (await local.ReadChangesAsync(root, root, "Unstaged", token)).Files.Single(x => x.Path == "large-unavailable.bin");
        Check(limited.Version?.Kind == "MetadataOnly", "Fixture must carry an explicit content limitation");
        var metadataSaved = await Save(new(Guid.NewGuid(), root, "Unstaged", limited.Id, limited.Version!, "Замечание к файлу без доступного содержимого"));
        Check(metadataSaved.Comment.Target.FileVersion == limited.Version && metadataSaved.Comment.Target.Line is null && metadataSaved.Patch is null,
            "MetadataOnly file-level remark changed semantics or fabricated content");
        using (var cancellation = new CancellationTokenSource())
        { cancellation.Cancel(); try { await reader.ReadAsync(root, root, "Unstaged", target.Id, target.Version!, null, cancellation.Token); throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { } }
        await File.WriteAllTextAsync(Path.Combine(output, "review-file-result.json"), JsonSerializer.Serialize(new { passed = true, measures, sameCanonicalFileVersion = true,
            noNeighborPatches = true, replay = true, staleRejected = true, invalidAddressRejected = true, cancelled = true, gitUnchanged = true }), token);
        Console.WriteLine("PASS selected review capture: real HTTP/Git/SQLite, canonical version+quote, trace without neighbor patches, stale/replay/address/cancellation; " + output);

        async Task<RepositoryCommentDetail> Save(AddRepositoryComment request)
        { using var response = await http.PostAsJsonAsync($"/api/plugins/git-changes/projects/{projectId}/review/comments", request, token); var body = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, body); return JsonSerializer.Deserialize<RepositoryCommentDetail>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!; }
        async Task<string> Fingerprint() => string.Join('\0', await Git("rev-parse", "HEAD"), await Git("config", "--local", "--list"), await Git("for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"),
            Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(root, ".git", "index"), token)), string.Join('\0', await Task.WhenAll(Directory.GetFiles(root, "*.txt").Order().Select(path => File.ReadAllTextAsync(path, token)))));
        async Task<string> Git(params string[] args)
        { var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in new[] { "--no-optional-locks" }.Concat(args)) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); return (await stdout).Trim(); }
    }
    private static async Task Reject(Func<Task> action) { try { await action(); } catch (GitFileContextChangedException) { return; } throw new Exception("Expected stale/unavailable capture to fail"); }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
