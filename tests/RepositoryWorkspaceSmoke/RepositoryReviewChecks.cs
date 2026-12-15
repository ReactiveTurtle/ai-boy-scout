using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Sessions;
using TodoGraph.GitChangesPlugin;
using ModuleContracts.Plugins;
using TodoGraph.Application.Projects;

internal static class RepositoryReviewChecks
{
    public static async Task RunAsync(HttpClient http, Guid project, string directory, IServiceProvider services, CancellationToken token)
    {
        var path = $"/api/plugins/git-changes/projects/{project}/review";
        var query = "?directory=" + Uri.EscapeDataString(directory);
        var git = services.GetRequiredService<IGitWorktreeReader>();
        var snapshot = await git.ReadChangesAsync(directory, directory, "Unstaged", token);
        var file = snapshot.Files.Single();
        var request = new AddRepositoryComment(Guid.NewGuid(), directory, "Unstaged", file.Id, file.Version!, "Проверить смысл нового значения", new("New", 1));
        var first = await Post<RepositoryCommentDetail>("/comments", request);
        Check(first.Comment.Target.Line?.Text == "export const value = 2;" && first.Patch == file.Patch, "Server-captured immutable line and patch");
        Check((await Post<RepositoryCommentDetail>("/comments", request)).Comment.Id == first.Comment.Id, "Exact replay");
        await Status("/comments", request with { Text = "different" }, HttpStatusCode.Conflict);
        await Status("/comments", request with { RequestId = Guid.NewGuid(), Line = new("New", 99) }, HttpStatusCode.BadRequest);
        await Status("/comments", request with { RequestId = Guid.NewGuid(), ExpectedVersion = new("v1:" + new string('0', 64), "ContentFingerprint") }, HttpStatusCode.Conflict);
        using (var foreign = await http.GetAsync($"/api/plugins/git-changes/projects/{Guid.NewGuid()}/review/comments/{first.Comment.Id}", token)) Check(foreign.StatusCode == HttpStatusCode.NotFound, "Project ownership");
        using (var retired = await http.GetAsync($"/api/projects/{project}/git/review/comments" + query, token))
            Check(retired.StatusCode == HttpStatusCode.Gone && retired.Headers.Location is null, "Legacy API is retired, without redirect or archive fallback");
        // Host no-store/origin guards are asserted through the actual isolated pipeline
        // in PluginWorkflowSmoke/ParentCommentsChecks, not reimplemented in this direct fixture.
        using (var fakeTask = await http.PostAsJsonAsync(path + "/jobs", new { requestId = Guid.NewGuid(), directory, model = "fixture/reviewer", taskId = Guid.NewGuid() }, token))
            Check(fakeTask.StatusCode == HttpStatusCode.BadRequest, "No TaskId contract escape");
        var close = new DecideRepositoryComment(Guid.NewGuid(), 0, true);
        Check((await Post<RepositoryDecisionReceipt>($"/comments/{first.Comment.Id}/decision", close)).Revision == 1, "Close");
        Check((await Post<RepositoryDecisionReceipt>($"/comments/{first.Comment.Id}/decision", close)).Revision == 1, "Decision replay");
        await Status($"/comments/{first.Comment.Id}/decision", close with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Post<RepositoryDecisionReceipt>($"/comments/{first.Comment.Id}/decision", new DecideRepositoryComment(Guid.NewGuid(), 1, false));
        // More than one page: the owner must capture ALL IDs, not just the currently visible page.
        for (var i = 0; i < 50; i++) await Post<RepositoryCommentDetail>("/comments", request with { RequestId = Guid.NewGuid(), Text = "Открытый вопрос " + i, Line = null });
        var page = await Get<RepositoryReviewState>("/comments" + query);
        Check(page.Items.Count == 50 && page.NextBefore is not null && page.OpenCount == 51, "Paged list and global open count");
        var second = await Get<RepositoryReviewState>("/comments" + query + "&before=" + page.NextBefore);
        Check(second.Items.Single().Id == first.Comment.Id && second.NextBefore is null, "Stable second page");
        var start = new StartRepositoryReview(Guid.NewGuid(), directory, "fixture/reviewer");
        var receipt = await Post<RepositoryReviewReceipt>("/jobs", start);
        Check(receipt.CommentIds.Count == 51 && receipt.CommentIds.Distinct().Count() == 51, "All-open batch capture");
        Check((await Post<RepositoryReviewReceipt>("/jobs", start)).JobId == receipt.JobId, "Job replay");
        await Status("/jobs", start with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        var later = await Post<RepositoryCommentDetail>("/comments", request with { RequestId = Guid.NewGuid(), Text = "После старта" });
        Check(!receipt.CommentIds.Contains(later.Comment.Id), "Later comment waits for next batch");
        var agent = services.GetRequiredService<ReviewFixtureAgent>();
        await using var runnerScope = services.CreateAsyncScope();
        var runner = runnerScope.ServiceProvider.GetRequiredService<RepositoryReviewRunner>();
        await Task.WhenAll(runner.ProcessAsync(receipt.JobId, token), runner.ProcessAsync(receipt.JobId, token));
        var completed = await Get<RepositoryReviewState>("/comments" + query);
        Check(completed.ActiveJob is null && completed.LatestJob is { Status: "Completed", Total: 51, Completed: 51 } && completed.OpenCount == 52, "Every captured comment answered; none auto-resolved");
        Check(agent.Replies == 51 && agent.Creates == 51, "Exclusive runner lease");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            var items = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.JobId == receipt.JobId).ToArrayAsync(token);
            Check(items.All(item => agent.Requests.Any(run => run.InputId == "msg_worktree_review_" + item.Id.ToString("N") && run.ChatId == item.ChatId &&
                run.Context == item.ContextJson && run.Directory == directory && run.MaySubmit)), "New items keep exact historical ID/context/chat through the public session seam");
        }
        var replies = await Get<RepositoryReplyPage>($"/comments/{first.Comment.Id}/replies");
        Check(replies.Items.Single() is { Status: "Answered", CommentId: var id } && id == first.Comment.Id, "Per-ID answer");
        // Durable phases after restart: never repeat unknown chat creation or unknown input admission.
        var next = await Post<RepositoryReviewReceipt>("/jobs", start with { RequestId = Guid.NewGuid() });
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            var items = await db.RepositoryReviewItems.Where(x => x.JobId == next.JobId).OrderBy(x => x.Sequence).ToArrayAsync(token);
            foreach (var item in items) { item.Status = "Answered"; item.Reply = "Fixture previous answer"; }
            items[0].Status = "CreatingChat";
            items[1].Status = "Awaiting"; items[1].ChatId = Guid.NewGuid();
            await db.SaveChangesAsync(token);
        }
        await runner.ProcessAsync(next.JobId, token);
        Check(agent.Creates == 51 && agent.RecoveryCalls == 1, "Restart reconciles only registered input; no chat creation replay");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            var recovered = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.JobId == next.JobId).OrderBy(x => x.Sequence).Skip(1).FirstAsync(token);
            Check(agent.Requests.Single(run => run.InputId == "msg_worktree_review_" + recovered.Id.ToString("N")) is { MaySubmit: false } saved && saved.Context == recovered.ContextJson && saved.ChatId == recovered.ChatId,
                "Historical Awaiting uses its original chat/input/context with MaySubmit false");
        }
        completed = await Get<RepositoryReviewState>("/comments" + query);
        Check(completed.LatestJob is { Status: "CompletedWithIssues", Failed: 1 } && completed.OpenCount == 52, "Unknown creation explicit failure, comments stay open");
        var detail = await Get<RepositoryCommentDetail>($"/comments/{first.Comment.Id}");
        Check(detail.Patch == first.Patch && detail.Comment.Target == first.Comment.Target, "Historical evidence unchanged after jobs");
        // The public session seam may fail: persist a per-item failure, never close
        // the comment, switch provider or replay completed/failed native work.
        using (var response = await http.PostAsJsonAsync($"/api/plugins/git-changes/projects/{project}/comments/{first.Comment.Id}/review",
            new SingleCommentReviewRequest(Guid.NewGuid(), detail.Comment.Revision, "fixture/reviewer"), token))
        {
            Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            var failed = (await response.Content.ReadFromJsonAsync<RepositoryReviewReceipt>(token))!;
            agent.FailRuns = true; var creates = agent.Creates; var runs = agent.Replies;
            await runner.ProcessAsync(failed.JobId, token); await runner.ProcessAsync(failed.JobId, token); agent.FailRuns = false;
            completed = await Get<RepositoryReviewState>("/comments" + query);
            detail = await Get<RepositoryCommentDetail>($"/comments/{first.Comment.Id}");
            Check(completed.LatestJob is { Status: "CompletedWithIssues", Failed: 1 } && completed.OpenCount == 52 &&
                detail.Comment is { Resolved: false, LatestReply.Status: "Failed" } && detail.Comment.LatestReply.Error!.Contains("fixture session failure") &&
                agent.Creates == creates + 1 && agent.Replies == runs + 1, "Session failure stays addressed/open and does not create or submit replacement work");
        }
        // Close fixture remarks explicitly without deleting their immutable history.
        foreach (var comment in page.Items.Concat(second.Items).Append(later.Comment))
        {
            detail = await Get<RepositoryCommentDetail>($"/comments/{comment.Id}");
            await Post<RepositoryDecisionReceipt>($"/comments/{comment.Id}/decision", new DecideRepositoryComment(Guid.NewGuid(), detail.Comment.Revision, true));
        }
        Console.WriteLine("PASS: direct owner HTTP/SQLite replay, anchors, ownership, paging, all-open capture, leases, per-ID answers, original Awaiting recovery/session failure; no automatic closure. Not an isolated collection proof.");

        async Task<T> Get<T>(string suffix) => (await http.GetFromJsonAsync<T>(path + suffix, token))!;
        async Task<T> Post<T>(string suffix, object data)
        {
            using var response = await http.PostAsJsonAsync(path + suffix, data, token);
            var text = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, suffix + ": " + response.StatusCode + " " + text);
            return JsonSerializer.Deserialize<T>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        async Task Status(string suffix, object data, HttpStatusCode expected)
        { using var response = await http.PostAsJsonAsync(path + suffix, data, token); Check(response.StatusCode == expected, suffix + ": " + response.StatusCode); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}

internal sealed class ReviewFixtureAgent : IChatSessions, IReadOnlyChatRuns
{
    public int Creates, Replies, RecoveryCalls;
    public bool FailRuns;
    public System.Collections.Concurrent.ConcurrentBag<ReadOnlyChatRunRequest> Requests { get; } = [];
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    { Interlocked.Increment(ref Creates); return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
    public Task<ChatInfo?> GetAsync(Guid chatId, CancellationToken token) => throw new NotSupportedException();
    public Task<ChatMessages?> ReadMessagesAsync(Guid chatId, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        await guard();
        if (!request.MaySubmit) Interlocked.Increment(ref RecoveryCalls); else await beforeSubmit();
        Interlocked.Increment(ref Replies);
        Requests.Add(request);
        using var data = JsonDocument.Parse(request.Context); var commentId = data.RootElement.GetProperty("commentId").GetGuid();
        if (request.Model != "fixture/reviewer" || request.InstructionKey != "worktree-review" ||
            !request.InputId.StartsWith("msg_worktree_review_", StringComparison.Ordinal) ||
            !Guid.TryParseExact(request.InputId["msg_worktree_review_".Length..], "N", out _) ||
            request.Instructions != RepositoryReviewAgent.InstructionsFor(request.Context) || !request.InterruptOnFailure || request.Tools.Count != 0)
            throw new Exception("Wrong public SessionManagement review contract");
        if (FailRuns) throw new ReadOnlyChatModelFailureException("fixture session failure: original provider did not return an answer");
        return JsonSerializer.Serialize(new RepositoryReviewAnswer(commentId, "Answered", "Предложение: уточнить назначение значения и добавить проверку. Код не изменялся."), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
}

internal sealed class ReviewFixtureSnapshots : IPluginImportSnapshots
{
    private PluginImportSnapshot? snapshot;
    public void Assign(TodoGraph.Api.RepositoryReviews.LegacyRepositoryReviewSnapshot source) => snapshot = new(RepositoryReviewPersistence.ImportId, source.SourceId, source.Sha256, source.Json);
    public Task<PluginImportSnapshotInfo?> DescribeAsync(string importId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var value = snapshot;
        return Task.FromResult(value is not null && value.ImportId == importId ? new PluginImportSnapshotInfo(importId, value.SourceId, value.Sha256, System.Text.Encoding.UTF8.GetByteCount(value.Json)) : null);
    }
    public Task<PluginImportSnapshot> ReadAsync(string importId, CancellationToken token)
    { token.ThrowIfCancellationRequested(); return Task.FromResult(snapshot is { } value && value.ImportId == importId ? value : throw new IOException("No fixture import assignment")); }
}

internal sealed class ReviewFixtureProjects(IProjectRepository projects) : IPluginProjectContext
{
    public async Task<string> RepositoryAsync(Guid id, CancellationToken token) => (await projects.GetByIdAsync(id, token))?.FullPath ?? throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => throw new NotSupportedException("Review fixture never admits mutating workflow work");
}
internal sealed class ReviewFixtureAdmission : IPluginProjectScope, IPluginProjectSettings, IPluginProjectAvailability
{
    public bool Allows(string pluginId, Guid projectId) => pluginId == "git-changes";
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
    public Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) => Task.FromResult(Allows(pluginId, projectId));
}
