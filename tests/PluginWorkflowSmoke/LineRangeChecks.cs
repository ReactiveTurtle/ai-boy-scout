using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.GitChangesPlugin;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class LineRangeChecks
{
    public static async Task RunAsync(string output, HttpClient http, IServiceProvider services, CancellationToken token)
    {
        var root = Path.Combine(output, "line-ranges"); Directory.CreateDirectory(root);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Range fixture"); await Git("config", "user.email", "range@example.invalid");
        var baseline = Enumerable.Range(1, 40).Select(n => $"line{n:00}").ToArray();
        await Write(baseline); await Git("add", "."); await Git("commit", "-m", "base");
        await Git("checkout", "--no-track", "-b", "feature", "main");
        var feature = baseline.ToArray(); feature[1] = "branch02"; feature[2] = "branch03"; feature[33] = "branch34";
        await Write(feature); await Git("add", "."); await Git("commit", "-m", "branch changes");
        var staged = feature.ToArray(); staged[1] = "staged02"; await Write(staged); await Git("add", ".");
        var working = staged.ToArray(); working[2] = "working03"; await Write(working);
        Guid projectId;
        await using (var scope = services.CreateAsyncScope())
        { var project = Project.Create("Range fixture", root); projectId = project.Id; await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token); }
        var api = $"/api/plugins/git-changes/projects/{projectId}/review"; var before = await Fingerprint();
        AddRepositoryComment? parentRequest = null; RepositoryCommentDetail? parentSaved = null;
        foreach (var comparison in new[] { "Parent", "Staged", "Unstaged" })
        {
            var snapshot = await Snapshot(comparison); var file = snapshot.Files.Single(x => x.Path == "range.txt");
            foreach (var side in new[] { "Old", "New" })
            {
                var expected = side == "Old" ? comparison == "Parent" ? baseline : comparison == "Staged" ? feature : staged : comparison == "Staged" ? staged : working;
                var request = new AddRepositoryComment(Guid.NewGuid(), root, comparison, file.Id, file.Version!, "Замечание к диапазону", new(side, 1, 4));
                var saved = await Post(request);
                Check(saved.Comment.Target.Line is { Number: 1, EndNumber: 4 } line && line.Side == side && line.Text == string.Join('\n', expected.Take(4)), "Exact server-read complete range on " + comparison + "/" + side);
                Check(saved.Patch == file.Patch && (await Post(request)).Comment.Id == saved.Comment.Id, "Immutable patch and range replay");
                await Reject(request with { Line = new(side, 1, 3) }, HttpStatusCode.Conflict);
                if (comparison == "Parent" && side == "New") { parentRequest = request; parentSaved = saved; }
            }
            var invalid = new AddRepositoryComment(Guid.NewGuid(), root, comparison, file.Id, file.Version!, "invalid", new("New", 1, 0));
            await Reject(invalid, HttpStatusCode.BadRequest);
            await Reject(invalid with { RequestId = Guid.NewGuid(), Line = new("New", 1, 201) }, HttpStatusCode.BadRequest);
            await Reject(invalid with { RequestId = Guid.NewGuid(), Line = new("New", 1, 35) }, HttpStatusCode.BadRequest);
        }
        Check(JsonSerializer.Serialize(new ReviewLine("New", 1), new JsonSerializerOptions(JsonSerializerDefaults.Web)) == "{\"side\":\"New\",\"number\":1}", "Legacy single-line canonical payload has no new null property");
        var single = parentRequest! with { RequestId = Guid.NewGuid(), Line = new("New", 1) }; var singleSaved = await Post(single);
        Check(singleSaved.Comment.Target.Line?.EndNumber is null && (await Post(single)).Comment.Id == singleSaved.Comment.Id, "Legacy single-line save/replay remains compatible");
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = ParentCommentsChecks.OpenStore(scope.ServiceProvider);
            var original = await db.RepositoryReviewComments.AsNoTracking().SingleAsync(x => x.Id == singleSaved.Comment.Id, token);
            for (var i = 0; i < 55; i++) db.RepositoryReviewComments.Add(new()
            {
                Id = Guid.NewGuid(), RequestId = Guid.NewGuid(), ProjectId = original.ProjectId, Scope = original.Scope,
                RepositoryPath = original.RepositoryPath, Directory = original.Directory, RequestJson = original.RequestJson,
                Text = "Historical paging fixture " + i, TargetJson = original.TargetJson, Patch = original.Patch, CreatedAt = DateTimeOffset.UtcNow,
                Resolved = i == 0
            });
            await db.SaveChangesAsync(token);
        }
        var summaries = await http.GetFromJsonAsync<RepositoryCommentFileSummary[]>(api + "/comments/files?directory=" + Uri.EscapeDataString(root), token);
        Check(summaries is [{ Path: "range.txt", TotalCount: 62, OpenCount: 61 }], "File index includes all historical pages, not only latest50");
        var fileQuery = api + "/comments/file?directory=" + Uri.EscapeDataString(root) + "&path=" + Uri.EscapeDataString("range.txt");
        var firstPage = await http.GetFromJsonAsync<RepositoryCommentFilePage>(fileQuery, token);
        Check(firstPage is { TotalCount: 62, Items.Count: 50, NextBefore: not null }, "Per-file API is bounded and includes total/cursor");
        var lastPage = await http.GetFromJsonAsync<RepositoryCommentFilePage>(fileQuery + "&before=" + firstPage!.NextBefore, token);
        Check(lastPage is { Items.Count: 12, NextBefore: null } && !firstPage.Items.Select(x => x.Id).Intersect(lastPage.Items.Select(x => x.Id)).Any(), "File page cursor has no duplicates or omissions");
        var foreign = await http.GetFromJsonAsync<RepositoryCommentFileSummary[]>(api + "/comments/files?directory=" + Uri.EscapeDataString(Path.Combine(root, "other")), token);
        Check(foreign is { Length: 0 }, "File index is scoped to the exact worktree address");
        var injected = await http.GetFromJsonAsync<RepositoryCommentFilePage>(api + "/comments/file?directory=" + Uri.EscapeDataString(root) + "&path=" + Uri.EscapeDataString("range.txt' OR 1=1 --"), token);
        Check(injected is { Items.Count: 0, TotalCount: 0 }, "File path remains a bound SQL value, never an expression");
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = ParentCommentsChecks.OpenStore(scope.ServiceProvider);
            Check(!await db.RepositoryReviewJobs.AnyAsync(x => x.ProjectId == projectId, token), "Saving ranges never starts AI jobs");
            var row = await db.RepositoryReviewComments.AsNoTracking().SingleAsync(x => x.Id == singleSaved.Comment.Id, token);
            Check(!row.RequestJson.Contains("endNumber"), "Stored single-line fingerprint is unchanged");
        }
        var singleApi = $"/api/plugins/git-changes/projects/{projectId}/comments/{singleSaved.Comment.Id}/review";
        var oneRequest = new SingleCommentReviewRequest(Guid.NewGuid(), singleSaved.Comment.Revision, "fixture/reviewer");
        using (var stale = await http.PostAsJsonAsync(singleApi, oneRequest with { RequestId = Guid.NewGuid(), ExpectedRevision = 100 }, token))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Single-comment stale revision must not start a job");
        RepositoryReviewReceipt one;
        using (var response = await http.PostAsJsonAsync(singleApi, oneRequest, token))
        {
            Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            one = (await response.Content.ReadFromJsonAsync<RepositoryReviewReceipt>(token))!;
            Check(one.CommentIds.SequenceEqual([singleSaved.Comment.Id]), "Single-comment review captures exactly the selected ID, not all61 open comments");
        }
        using (var replayed = await http.PostAsJsonAsync(singleApi, oneRequest, token))
            Check((await replayed.Content.ReadFromJsonAsync<RepositoryReviewReceipt>(token))!.JobId == one.JobId, "Single-comment exact replay reuses the same job");
        using (var changed = await http.PostAsJsonAsync(singleApi, oneRequest with { Model = "fixture/changed" }, token))
            Check(changed.StatusCode == HttpStatusCode.Conflict, "Single-comment replay cannot change profile");
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = ParentCommentsChecks.OpenStore(scope.ServiceProvider);
            Check(await db.RepositoryReviewItems.CountAsync(x => x.JobId == one.JobId, token) == 1, "Only one item is persisted on single-review replay");
            // Controlled fixture completion; native reviewer execution is verified in the dedicated suite.
            await db.RepositoryReviewItems.Where(x => x.JobId == one.JobId).ExecuteUpdateAsync(x => x.SetProperty(row => row.Status, "Answered"), token);
            await db.RepositoryReviewJobs.Where(x => x.Id == one.JobId).ExecuteUpdateAsync(x => x.SetProperty(row => row.Status, "Completed").SetProperty(row => row.ActiveScope, (string?)null), token);
        }
        using (var response = await http.PostAsJsonAsync(api + "/jobs", new StartRepositoryReview(Guid.NewGuid(), root, "fixture/reviewer"), token)) Check(response.IsSuccessStatusCode, "Explicit range job captured");
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = ParentCommentsChecks.OpenStore(scope.ServiceProvider);
            var input = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.CommentId == parentSaved!.Comment.Id).Select(x => x.ContextJson).SingleAsync(token);
            using var data = JsonDocument.Parse(input); var line = data.RootElement.GetProperty("original").GetProperty("target").GetProperty("line");
            Check(line.GetProperty("endNumber").GetInt32() == 4 && line.GetProperty("text").GetString() == string.Join('\n', working.Take(4)), "Whole range reaches immutable agent context");
        }
        Check(await Fingerprint() == before, "Range save/job capture preserves native Git and files");
        working[2] = "changed after comment"; await Write(working);
        await Reject(parentRequest! with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        var replay = await Post(parentRequest!);
        Check(replay.Comment.Id == parentSaved!.Comment.Id && replay.Comment.Target.Line == parentSaved.Comment.Target.Line, "Range replay after source changes preserves bounds and all text");
        var largePath = Path.Combine(root, "large.txt"); await File.WriteAllLinesAsync(largePath, Enumerable.Repeat(new string('x', 7000), 5), token);
        var large = (await Snapshot("Unstaged")).Files.Single(x => x.Path == "large.txt");
        await Reject(new(Guid.NewGuid(), root, "Unstaged", large.Id, large.Version!, "large", new("New", 1, 5)), HttpStatusCode.BadRequest);
        await File.WriteAllLinesAsync(largePath, Enumerable.Range(1, 200).Select(n => $"row{n}"), token);
        large = (await Snapshot("Unstaged")).Files.Single(x => x.Path == "large.txt");
        Check((await Post(new(Guid.NewGuid(), root, "Unstaged", large.Id, large.Version!, "boundary", new("New", 1, 200)))).Comment.Target.Line?.EndNumber == 200, "Exactly 200 lines remain supported");
        Console.WriteLine("PASS line ranges HTTP/SQLite: Parent/Staged/Unstaged Old/New, complete quote+patch, old single replay, changed range replay/stale, reversed/gapped/200-line/quote limits, full agent context, no automatic AI/Git writes.");

        Task Write(string[] lines) => File.WriteAllLinesAsync(Path.Combine(root, "range.txt"), lines, token);
        Task<GitDiffSnapshot> Snapshot(string comparison) => comparison == "Parent" ? services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(root, root, token) : services.GetRequiredService<IGitWorktreeReader>().ReadChangesAsync(root, root, comparison, token);
        async Task<RepositoryCommentDetail> Post(AddRepositoryComment request)
        { using var response = await http.PostAsJsonAsync(api + "/comments", request, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, response.StatusCode + " " + text); return JsonSerializer.Deserialize<RepositoryCommentDetail>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!; }
        async Task Reject(AddRepositoryComment request, HttpStatusCode expected)
        { using var response = await http.PostAsJsonAsync(api + "/comments", request, token); Check(response.StatusCode == expected, "Range guard: " + response.StatusCode + " vs " + expected); }
        async Task<string> Fingerprint() => string.Join('\0', await Git("rev-parse", "HEAD"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token)), await Git("for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"), await Git("config", "--local", "--list"), await File.ReadAllTextAsync(Path.Combine(root, "range.txt"), token));
        async Task<string> Git(params string[] args)
        { var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in args) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stderr); return (await stdout).Trim(); }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
