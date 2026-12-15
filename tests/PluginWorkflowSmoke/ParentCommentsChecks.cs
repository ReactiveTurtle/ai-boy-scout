using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.GitChangesPlugin;
using Microsoft.Extensions.Configuration;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;

internal static class ParentCommentsChecks
{
    public static async Task RunAsync(string output, HttpClient http, IServiceProvider services, CancellationToken token)
    {
        var root = Path.Combine(output, "parent-comments"); Directory.CreateDirectory(root);
        await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Parent comments fixture"); await Git("config", "user.email", "fixture@example.invalid");
        await Write("value = 1\n"); await Git("add", "."); await Git("commit", "-m", "base"); var baseline = await Git("rev-parse", "HEAD");
        await Git("checkout", "--no-track", "-b", "feature", "main");
        await Write("value = 2\n"); await Git("add", "."); await Git("commit", "-m", "first feature commit");
        await Write("value = 3\n"); await Git("add", "."); await Git("commit", "-m", "second feature commit");
        Guid projectId;
        await using (var scope = services.CreateAsyncScope())
        {
            var project = Project.Create("Parent remarks fixture", root); projectId = project.Id;
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        }
        var path = $"/api/plugins/git-changes/projects/{projectId}/review";
        var snapshot = await services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(root, root, token);
        Check(snapshot.State == "Ready" && snapshot.BaseCommit == baseline, "Parent comment fixture has branch-wide Diff");
        var file = snapshot.Files.Single(); var before = await Fingerprint();
        var oldRequest = new AddRepositoryComment(Guid.NewGuid(), root, "Parent", file.Id, file.Version!, "Проверить исходное значение", new("Old", 1));
        var newRequest = oldRequest with { RequestId = Guid.NewGuid(), Text = "Проверить итоговое значение ветки", Line = new("New", 1) };
        var old = await Post<RepositoryCommentDetail>("/comments", oldRequest);
        var current = await Post<RepositoryCommentDetail>("/comments", newRequest);
        Check(old.Comment.Target.Comparison == "Parent" && old.Comment.Target.BaseRef == "refs/heads/main" && old.Comment.Target.BaseCommit == baseline &&
            old.Comment.Target.Line is { Side: "Old", Number: 1, Text: "value = 1" } && current.Comment.Target.Line is { Side: "New", Number: 1, Text: "value = 3" }, "Both sides use exact server-read fork/working line, never HEAD^1/index");
        Check(old.Patch == file.Patch && current.Patch == file.Patch, "Immutable historical Parent patch is saved");
        using (var foreign = await http.GetAsync($"/api/plugins/git-changes/projects/{Guid.NewGuid()}/review/comments/{old.Comment.Id}", token))
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Actual isolated HTTP pipeline enforces project ownership");
        using (var cross = new HttpRequestMessage(HttpMethod.Post, path + "/comments") { Content = JsonContent.Create(oldRequest with { RequestId = Guid.NewGuid() }) })
        {
            cross.Headers.Add("Origin", "https://untrusted.example"); using var denied = await http.SendAsync(cross, token);
            Check(denied.StatusCode == HttpStatusCode.Forbidden, "Actual host pipeline rejects cross-origin review mutation");
        }
        using (var retired = await http.GetAsync($"/api/projects/{projectId}/git/review/comments?directory=" + Uri.EscapeDataString(root), token))
            Check(retired.StatusCode == HttpStatusCode.Gone && retired.Headers.Location is null, "Retired host API is a tombstone, not an owner redirect/fallback");
        await Status(oldRequest with { RequestId = Guid.NewGuid(), Line = new("Old", 99) }, HttpStatusCode.BadRequest);
        await Status(oldRequest with { RequestId = Guid.NewGuid(), Comparison = "Unstaged" }, HttpStatusCode.Conflict);
        Check((await Post<RepositoryCommentDetail>("/comments", newRequest)).Comment.Id == current.Comment.Id, "Exact Parent request replay");
        await Status(newRequest with { Text = "different" }, HttpStatusCode.Conflict);
        await using (var scope = services.CreateAsyncScope())
        {
            await using var db = OpenStore(scope.ServiceProvider);
            Check(!await db.RepositoryReviewJobs.AnyAsync(x => x.ProjectId == projectId, token), "Saving remarks never starts AI/review jobs");
        }
        var firstJob = await CaptureJob("ContentMatchesCapturedVersion", "Ready", "value = 3");
        Check(before == await Fingerprint(), "Parent comments and job capture do not mutate Git/files");
        await CompleteFixtureJob(firstJob.JobId);
        await Write("value = 4\n");
        await Status(newRequest with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        var replay = await Post<RepositoryCommentDetail>("/comments", newRequest);
        Check(replay.Comment.Id == current.Comment.Id && replay.Patch == file.Patch && replay.Comment.Target.Line?.Text == "value = 3", "Replay after file change returns original evidence, not a retargeted line");
        var changedJob = await CaptureJob("NotConfirmed", "Ready", "value = 4"); await CompleteFixtureJob(changedJob.JobId);
        await Git("branch", "-D", "main"); // Isolated fixture only: force loss of named parent evidence.
        var missing = await services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(root, root, token);
        Check(missing.State == "MissingParent", "Fixture parent is now unavailable");
        await Status(newRequest with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        var missingJob = await CaptureJob("NotConfirmed", "MissingParent", null); await CompleteFixtureJob(missingJob.JobId);
        var history = await http.GetFromJsonAsync<RepositoryReviewState>(path + "/comments?directory=" + Uri.EscapeDataString(root), token);
        Check(history is { TotalCount: 2, OpenCount: 2 } && history.Items.All(item => item.Target.Comparison == "Parent"), "Both Parent remarks remain in the existing worktree history, never auto-resolved");
        Console.WriteLine("PASS Parent comments HTTP/SQLite: Old/New exact fork line+patch, replay/stale/invalid-line, no AI on save/Git mutation, real Parent job current vs Unstaged, changed/unavailable parent NotConfirmed, history preserved.");

        async Task<RepositoryReviewReceipt> CaptureJob(string applicability, string state, string? text)
        {
            var receipt = await Post<RepositoryReviewReceipt>("/jobs", new StartRepositoryReview(Guid.NewGuid(), root, "fixture/reviewer"));
            await using var scope = services.CreateAsyncScope(); await using var db = OpenStore(scope.ServiceProvider);
            var inputs = await db.RepositoryReviewItems.AsNoTracking().Where(item => item.JobId == receipt.JobId).Select(item => item.ContextJson).ToArrayAsync(token);
            Check(inputs.Length == 2, "Every Parent remark is captured for explicit processing");
            foreach (var input in inputs)
            {
                using var data = JsonDocument.Parse(input); var value = data.RootElement; var observed = value.GetProperty("current");
                Check(observed.GetProperty("comparison").GetString() == "Parent" && observed.GetProperty("state").GetString() == state && value.GetProperty("applicability").GetString() == applicability, "Agent receives the Parent snapshot/limitation, not another comparison");
                if (text is not null) Check(observed.GetProperty("file").GetProperty("patch").GetString()!.Contains("+" + text), "Current branch-wide patch is supplied");
                else Check(observed.GetProperty("file").ValueKind == JsonValueKind.Null, "Unavailable parent does not fall back to available Unstaged");
                Check(value.GetProperty("original").GetProperty("target").GetProperty("baseCommit").GetString() == baseline, "Historical base is immutable through current changes");
            }
            return receipt;
        }
        async Task CompleteFixtureJob(Guid id)
        {
            await using var scope = services.CreateAsyncScope();
            await using var db = OpenStore(scope.ServiceProvider);
            await db.RepositoryReviewJobs.Where(job => job.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(job => job.Status, "Completed").SetProperty(job => job.ActiveScope, (string?)null), token);
        }
        async Task<T> Post<T>(string suffix, object request)
        {
            using var response = await http.PostAsJsonAsync(path + suffix, request, token); var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, response.StatusCode + " " + text); return JsonSerializer.Deserialize<T>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        async Task Status(AddRepositoryComment request, HttpStatusCode expected)
        { using var response = await http.PostAsJsonAsync(path + "/comments", request, token); Check(response.StatusCode == expected, "Parent comment guard: " + response.StatusCode + " vs " + expected); }
        Task Write(string text) => File.WriteAllTextAsync(Path.Combine(root, "file.txt"), text, token);
        async Task<string> Fingerprint() => string.Join('\0', await Git("rev-parse", "HEAD"), Convert.ToHexString(await File.ReadAllBytesAsync(Path.Combine(root, ".git/index"), token)),
            await Git("for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)"), await Git("config", "--local", "--list"), await Git("worktree", "list", "--porcelain"), await File.ReadAllTextAsync(Path.Combine(root, "file.txt"), token));
        async Task<string> Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(token); Check(process.ExitCode == 0, string.Join(' ', arguments) + ": " + await stderr); return (await stdout).Trim();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    // Test-only inspection/phase seeding of the owned fixture store. Never resolve plugin
    // implementation from root DI; HTTP still crosses the real private plugin pipeline.
    // This typed inspection is deliberately not a collectible-ALC/collection proof.
    internal static RepositoryReviewDbContext OpenStore(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var directory = configuration["GitChanges:DataDirectory"] ?? throw new Exception("Fixture must explicitly configure GitChanges:DataDirectory; real user data is forbidden.");
        var file = Path.Combine(directory, "repository-reviews.sqlite");
        if (!File.Exists(file)) throw new Exception("Owner startup/import did not create the fixture review store: " + file);
        return new(new DbContextOptionsBuilder<RepositoryReviewDbContext>().UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = file, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite, Pooling = false }.ToString()).Options);
    }
}

// Deliberately holds newly queued review work until private-host shutdown. These
// suites inspect immutable capture/replay, not native execution; the direct owner
// and SessionManagement-wire suites verify execution separately. Cancellation must
// remain observable so plugin shutdown/drain cannot strand this fixture.
internal sealed class CaptureOnlyReviewSessions : ModuleContracts.Sessions.IChatSessions, ModuleContracts.Sessions.IReadOnlyChatRuns
{
    public async Task<ModuleContracts.Sessions.ChatInfo> CreateAsync(ModuleContracts.Sessions.CreateChatRequest request, CancellationToken token)
    { await Task.Delay(Timeout.InfiniteTimeSpan, token); throw new Exception("Capture-only session wait unexpectedly completed"); }
    public Task<ModuleContracts.Sessions.ChatInfo?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException("No native registry in capture-only fixture");
    public Task<ModuleContracts.Sessions.ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<string> RunAsync(ModuleContracts.Sessions.ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    { await guard(); await Task.Delay(Timeout.InfiniteTimeSpan, token); throw new Exception("Capture-only run wait unexpectedly completed"); }
}
