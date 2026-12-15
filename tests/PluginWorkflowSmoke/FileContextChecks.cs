using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.GitChangesPlugin;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class FileContextChecks
{
    public static async Task RunAsync(string output, HttpClient http, IServiceProvider services, CancellationToken token, bool browser = false)
    {
        var root = Path.Combine(output, "file-context"); Directory.CreateDirectory(root);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Context fixture"); await Git("config", "user.email", "fixture@example.invalid");
        var baseline = Enumerable.Range(1, 120).Select(n => $"line{n:000}").ToArray();
        const string path = "контекст[1].txt";
        foreach (var name in new[] { path, "контекст1.txt", "rename-old.txt" }) await Write(name, baseline);
        var recreatedBaseline = baseline.Select(line => "recreated-" + line).ToArray(); await Write("recreated.txt", recreatedBaseline);
        var manyLines = Enumerable.Range(1, 6000).Select(n => $"many{n:0000}").ToArray(); await Write("many.txt", manyLines);
        var wideLines = Enumerable.Range(1, 1000).Select(n => new string('x', 350) + n).ToArray(); await Write("wide.txt", wideLines);
        await Git("add", "."); await Git("commit", "-m", "baseline"); await Git("checkout", "--no-track", "-b", "feature/context", "main");
        var branch = baseline.ToArray(); branch[29] = "branch030"; await Write(path, branch);
        await Git("mv", "rename-old.txt", "rename-new.txt"); await Write("rename-new.txt", branch);
        await Git("add", "."); await Git("commit", "-m", "branch edits and rename");
        var staged = branch.ToArray(); staged[59] = "staged060"; await Write(path, staged); await Git("add", "--", ":(literal)" + path);
        var working = staged.ToArray(); working[89] = "working090"; await Write(path, working);
        var neighbor = baseline.ToArray(); neighbor[29] = "neighbor must not be read by a glob"; await Write("контекст1.txt", neighbor);
        manyLines[2999] = "many changed"; await Write("many.txt", manyLines); wideLines[499] = "wide changed"; await Write("wide.txt", wideLines);
        await Git("rm", "--", "recreated.txt"); var recreated = recreatedBaseline.ToArray(); recreated[64] = "recreated065"; await Write("recreated.txt", recreated);
        Guid projectId;
        await using (var scope = services.CreateAsyncScope())
        { var project = Project.Create("File context", root); projectId = project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token); }
        var before = await Fingerprint();
        var captured = new Dictionary<string, GitDiffFile>(); AddRepositoryComment? replayRequest = null; RepositoryCommentDetail? savedRange = null;
        var anchors = new List<RepositoryCommentView>();
        foreach (var comparison in new[] { "Parent", "Staged", "Unstaged" })
        {
            var original = await Snapshot(comparison); var file = original.Files.Single(x => x.Path == path); captured[comparison] = file;
            var full = await Context(file, comparison, 1_000_000);
            Check(full.Complete && full.Version == file.Version && full.FileId == file.Id && full.Comparison == comparison,
                comparison + " full native context keeps canonical v1 file identity/version");
            Check(full.Patch.Contains(" line001\n") && full.Patch.Contains(" line120\n") && !full.Patch.Contains("neighbor must not be read"), "Leading/end lines and literal pathspec, not filename glob");
            var limited = await Context(file, comparison, 23);
            Check(!limited.Complete && limited.ContextLines == 23, "Bounded +20 context does not falsely claim whole-file completion");
            var hidden = comparison == "Parent" ? 20 : comparison == "Staged" ? 50 : 80;
            Check(limited.Patch.Contains($" line{hidden:000}\n") && !file.Patch!.Contains($" line{hidden:000}\n"), "Previously invisible unchanged lines actually arrive from native Git");
            foreach (var side in new[] { "Old", "New" })
            {
                var request = new AddRepositoryComment(Guid.NewGuid(), root, comparison, file.Id, file.Version!, "Замечание к подгруженному контексту", new(side, hidden, hidden + 2), 23);
                var saved = await Save(request);
                anchors.Add(saved.Comment);
                Check(saved.Comment.Target.Line?.Text == string.Join('\n', baseline.Skip(hidden - 1).Take(3)) && saved.Patch == limited.Patch,
                    comparison + "/" + side + " context range quote/patch are read and persisted by the server");
                Check((await Save(request)).Comment.Id == saved.Comment.Id, "Expanded-context range replay returns the same immutable comment");
                using (var changed = await http.PostAsJsonAsync($"/api/plugins/git-changes/projects/{projectId}/review/comments", request with { ContextLines = 43 }, token))
                    Check(changed.StatusCode == HttpStatusCode.Conflict, "Replay cannot silently change context depth");
                if (comparison == "Parent" && side == "New") { replayRequest = request; savedRange = saved; }
            }
            var again = (await Snapshot(comparison)).Files.Single(x => x.Id == file.Id);
            Check(again.Version == file.Version && again.Patch == file.Patch, "Loading more context never rewrites the ordinary snapshot/patch");
        }
        var parent = await Snapshot("Parent"); var renamed = parent.Files.Single(x => x.Path == "rename-new.txt");
        Check(renamed.OldPath == "rename-old.txt" && (await Context(renamed, "Parent", 1_000_000)).Patch.Contains(" line001\n"), "Rename old/new path mapping survives context expansion");
        var restored = parent.Files.Single(x => x.Path == "recreated.txt"); var restoredContext = await Context(restored, "Parent", 1_000_000);
        Check(restored.Source == "Untracked" && restored.Status == "Modified" && restoredContext.Patch.Contains("-recreated-line065\n+recreated065") && restoredContext.Patch.Contains(" recreated-line001\n"),
            "Parent recreated-after-index-deletion uses the same private baseline index, not deletion/untracked duplication");
        foreach (var largePath in new[] { "many.txt", "wide.txt" })
        {
            var file = (await Snapshot("Unstaged")).Files.Single(x => x.Path == largePath);
            Check((await Context(file, "Unstaged", 23)).Patch.Length > 0, "Smaller context remains available when whole-file would exceed a limit");
            using var limited = await http.GetAsync(ContextUrl(file, "Unstaged", 1_000_000), token);
            Check(limited.StatusCode == HttpStatusCode.Conflict, "Oversized full context is explicit, never silently truncated");
        }
        using (var invalid = await http.GetAsync(ContextUrl(captured["Parent"], "Parent", 0), token)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid context depth is rejected");
        Check(await Fingerprint() == before, "Expansion/save/rename/recreated/limit checks preserve HEAD/index/refs/config and every fixture file");
        working[0] = "changed after observation"; await Write(path, working);
        using (var stale = await http.GetAsync(ContextUrl(captured["Parent"], "Parent", 23), token))
        {
            var body = await stale.Content.ReadAsStringAsync(token);
            Check(stale.StatusCode == HttpStatusCode.Conflict && body.Contains("FileVersionChanged"), "Stale context is fenced with a specific version-changed result");
        }
        Check((await Context(captured["Staged"], "Staged", 23)).Version == captured["Staged"].Version, "Staged context does not silently follow newer working-file content");
        Check((await Save(replayRequest!)).Comment.Target.Line == savedRange!.Comment.Target.Line, "Previously saved expanded quote replays after file changes without retargeting");
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = ParentCommentsChecks.OpenStore(scope.ServiceProvider);
            Check(!await db.RepositoryReviewJobs.AnyAsync(x => x.ProjectId == projectId, token), "Context viewing/comment saving never starts AI");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "file-context-result.json"), JsonSerializer.Serialize(new { passed = true, root, projectId, comparisons = captured.Keys, expandedRangeQuote = true, literalPaths = true, rename = true, recreated = true, stale = true, canonicalVersionStable = true, noGitWrites = true }), token);
        await File.WriteAllTextAsync(Path.Combine(output, "line-relevance-anchors.json"), JsonSerializer.Serialize(anchors, new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        var relevanceBefore = await Fingerprint();
        var relevanceStart = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/PluginWorkflowSmoke/line-relevance.mjs", http.BaseAddress!.ToString().TrimEnd('/'), projectId.ToString(), root, output }) relevanceStart.ArgumentList.Add(argument);
        using (var relevance = Process.Start(relevanceStart)!) { await relevance.WaitForExitAsync(token); Check(relevance.ExitCode == 0, "Native line relevance and shift tracking"); }
        Check(await Fingerprint() == relevanceBefore, "Line relevance checks preserve all Git data and restore only their isolated fixture edits");
        if (browser)
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/PluginWorkflowSmoke/file-context-browser.mjs", http.BaseAddress!.ToString().TrimEnd('/'), projectId.ToString(), root, output }) start.ArgumentList.Add(argument);
            using var chrome = Process.Start(start)!; await chrome.WaitForExitAsync(token); Check(chrome.ExitCode == 0, "Visible Chrome hidden-context workflow");
        }
        Console.WriteLine("PASS native hidden context HTTP/SQLite/Git: same canonical version, +20/full, Old/New expanded-range save/replay, Staged/Unstaged/Parent, literal names, rename/recreated, limits/stale, no AI or Git writes. " + output);

        Task Write(string name, string[] lines) => File.WriteAllLinesAsync(Path.Combine(root, name), lines, token);
        Task<GitDiffSnapshot> Snapshot(string comparison) => comparison == "Parent" ? services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(root, root, token)
            : services.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(root, root, comparison, token);
        string ContextUrl(GitDiffFile file, string comparison, int lines) => $"/api/plugins/git-changes/projects/{projectId}/context?directory={Uri.EscapeDataString(root)}&comparison={comparison}&fileId={Uri.EscapeDataString(file.Id)}&version={Uri.EscapeDataString(file.Version!.Id)}&contextLines={lines}";
        async Task<GitFileContext> Context(GitDiffFile file, string comparison, int lines)
        { using var response = await http.GetAsync(ContextUrl(file, comparison, lines), token); if (!response.IsSuccessStatusCode) throw new Exception(response.StatusCode + " " + await response.Content.ReadAsStringAsync(token)); return (await response.Content.ReadFromJsonAsync<GitFileContext>(token))!; }
        async Task<RepositoryCommentDetail> Save(AddRepositoryComment request)
        { using var response = await http.PostAsJsonAsync($"/api/plugins/git-changes/projects/{projectId}/review/comments", request, token); if (!response.IsSuccessStatusCode) throw new Exception(response.StatusCode + " " + await response.Content.ReadAsStringAsync(token)); return (await response.Content.ReadFromJsonAsync<RepositoryCommentDetail>(token))!; }
        async Task<string> Fingerprint() => string.Join('\0', await Git("rev-parse", "HEAD"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token)),
            await Git("for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"), await Git("config", "--local", "--list"),
            string.Join('\0', Directory.GetFiles(root, "*.txt").Order(StringComparer.Ordinal).Select(file => file + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))))));
        async Task<string> Git(params string[] args)
        { var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; start.ArgumentList.Add("--no-optional-locks"); foreach (var arg in args) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(token); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim(); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
}
