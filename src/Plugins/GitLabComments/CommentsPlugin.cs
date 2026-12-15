using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using Microsoft.AspNetCore.Mvc;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class CommentsPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<GitLabConnection>();
        services.AddSingleton<ReviewStore>();
        services.AddSingleton<CommentsSynchronizer>();
        services.AddScoped<ReviewService>();
        services.AddScoped<DiscussionCodeContexts>();
        services.AddSingleton<ReviewImplementationStore>();
        services.AddScoped<ReviewImplementation>();
        services.AddScoped<IPluginAssignmentGuard>(provider => provider.GetRequiredService<ReviewImplementation>());
        services.AddScoped<WorktreeConnections>();
        services.AddScoped<WorktreeMrSearch>();
        services.AddScoped<DiscussionReplies>();
        services.AddScoped<NoteDeletion>();
        services.AddScoped<DiscussionResolution>();
        services.AddScoped<ReviewBatches>();
        services.AddScoped<NativeReviewer>();
        services.AddScoped<ReviewResearchTools>();
        services.AddScoped<ReviewResearchDecisions>();
        services.AddSingleton<ReviewRunner>();
        services.AddScoped<GitLabReader>();
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, CommentsJsonContext.Default));
        services.AddHostedService<CommentsWorker>();
        services.AddHostedService<ReviewWorker>();
        services.AddHostedService<AutomaticCodeContexts>();
        services.AddHostedService<ResolutionDecisionWorker>();
        services.AddHostedService<ReviewBatchWorker>();
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/subscriptions", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token);
            return CommentsJson.Result(store.All().Where(item => item.ProjectId == projectId).Select(ReviewStore.View).ToArray());
        });
        endpoints.MapGet("/projects/{projectId:guid}/worktree", (Guid projectId, string directory, [FromServices] WorktreeConnections worktrees, CancellationToken token) => CommentsJson.ResultAsync(worktrees.ReadAsync(projectId, directory, token)));
        endpoints.MapGet("/projects/{projectId:guid}/merge-requests", (Guid projectId, string directory, [FromServices] WorktreeMrSearch search, CancellationToken token) => CommentsJson.ResultAsync(search.FindAsync(projectId, directory, token)));
        endpoints.MapGet("/projects/{projectId:guid}/account", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] GitLabReader reader, CancellationToken token) =>
        { await projects.RepositoryAsync(projectId, token); return CommentsJson.Result(await reader.ReadAccountAsync(projectId, token)); });
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions", (Guid projectId, [FromBody] SubscribeRequest request, [FromServices] WorktreeConnections worktrees, CancellationToken token) => CommentsJson.ResultAsync(worktrees.ConnectAsync(projectId, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/sync", async (Guid projectId, Guid id,
            [FromServices] IPluginProjectContext projects, [FromServices] CommentsSynchronizer sync, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token);
            return CommentsJson.Result(ReviewStore.View(await sync.SyncAsync(projectId, id, token)));
        });
        endpoints.MapPut("/projects/{projectId:guid}/subscriptions/{id:guid}/mark", async (Guid projectId, Guid id, [FromBody] MarkRequest request,
            [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token);
            return CommentsJson.Result(ReviewStore.View(await store.ChangeAsync(projectId, id, value => store.Mark(value, request), token)));
        });
        endpoints.MapPut("/projects/{projectId:guid}/subscriptions/{id:guid}/local-status", async (Guid projectId, Guid id, [FromBody] MarkRequest request,
            [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token);
            if (request.State is not ("New" or "Done") || request.RequestId is null || request.RequestId == Guid.Empty || request.ExpectedMarkRevision is null || request.ExpectedBinding is null)
                throw new ArgumentException("Локальное действие — открыть или закрыть — требует точной редакции и RequestId.");
            var value = await store.ChangeAsync(projectId, id, current => store.Mark(current, request), token);
            var mark = value.Marks[request.DiscussionId]; return CommentsJson.Result(mark with { Revision = DiscussionStatuses.Revision(mark) });
        });
        endpoints.MapPut("/projects/{projectId:guid}/subscriptions/{id:guid}/tracking", async (Guid projectId, Guid id, [FromBody] TrackingRequest request,
            [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token);
            return CommentsJson.Result(ReviewStore.View(await store.ChangeAsync(projectId, id, value => value with { Enabled = request.Enabled }, token)));
        });
        endpoints.MapGet("/projects/{projectId:guid}/subscriptions/{id:guid}/history/{edition:int}", async (Guid projectId, Guid id, int edition,
            [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        {
            await projects.RepositoryAsync(projectId, token); var value = store.Read(projectId, id);
            return edition < 1 || edition > value.History.Count ? Results.NotFound() : CommentsJson.Result(value.History[edition - 1]);
        });
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/reviews", async (Guid projectId, Guid id, [FromBody] ReviewRequest request,
            [FromServices] ReviewService reviews, CancellationToken token) => CommentsJson.Result(await reviews.SubmitAsync(projectId, id, request, token)));
        // Display-only read/capture; persists its observation, never changes code, marks or GitLab.
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/code-context", async (Guid projectId, Guid id, [FromBody] CodeContextRequest request,
            [FromServices] WorktreeConnections worktrees, [FromServices] ReviewStore store, [FromServices] CommentsSynchronizer sync, [FromServices] GitLabReader reader, [FromServices] DiscussionCodeContexts contexts, [FromServices] IPluginProjectSettings settings, CancellationToken token) =>
        {
            await worktrees.DemandCurrentAsync(projectId, id, request.Directory, request.ExpectedWorktreeRevision, token);
            var value = await sync.SyncAsync(projectId, id, token);
            if (value.Error is not null || value.SynchronizedAt is null || DateTimeOffset.UtcNow - value.SynchronizedAt > TimeSpan.FromMinutes(5))
                throw new InvalidOperationException("Свежий MR не подтверждён; прежний снимок сохранён. Обновите подключение и повторите проверку.");
            var snapshot = value.History.Last();
            var discussion = snapshot.Discussions.SingleOrDefault(item => item.Id == request.DiscussionId && item.Version == request.ExpectedVersion)
                ?? throw new InvalidOperationException("Обсуждение изменилось. Перечитайте его перед проверкой кода.");
            if (ReviewIdentity.Binding(snapshot) != request.ExpectedBinding) throw new InvalidOperationException("Версия MR изменилась. Перечитайте обсуждения.");
            var diff = await reader.ReviewDiffAsync(projectId, snapshot, discussion, token);
            var context = await contexts.CaptureAsync(projectId, request.Directory, request.ExpectedWorktreeRevision, snapshot, discussion, diff, token);
            await worktrees.DemandCurrentAsync(projectId, id, request.Directory, request.ExpectedWorktreeRevision, token);
            if ((await settings.DisabledAsync(projectId, token)).Contains("gitlab-comments")) throw new InvalidOperationException("Плагин отключён; наблюдение кода не сохранено.");
            await store.ChangeAsync(projectId, id, current =>
            {
                if (current.History.LastOrDefault() is not { } latest || ReviewIdentity.Binding(latest) != context.Binding ||
                    !latest.Discussions.Any(item => item.Id == context.DiscussionId && item.Version == context.Version))
                    throw new InvalidOperationException("Контекст MR изменился во время чтения; версии не смешаны.");
                return current with { CodeContexts = new Dictionary<string, DiscussionCodeContext>(current.CodeContexts ?? new Dictionary<string, DiscussionCodeContext>()) { [context.DiscussionId] = context } };
            }, token);
            return CommentsJson.Result(new CodeContextView(context, await contexts.IsCurrentAsync(projectId, context, token), context.Warning));
        });
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/reviews/{requestId:guid}/check", async (Guid projectId, Guid id, Guid requestId,
            [FromServices] ReviewService reviews, CancellationToken token) => CommentsJson.Result(await reviews.CheckAsync(projectId, id, requestId, token)));
        endpoints.MapGet("/projects/{projectId:guid}/subscriptions/{id:guid}/implementations", (Guid projectId, Guid id, string directory, string revision,
            [FromServices] ReviewImplementation workflow, CancellationToken token) => CommentsJson.ResultAsync(workflow.ReadAsync(projectId, id, directory, revision, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/implementations", (Guid projectId, Guid id, [FromBody] ReviewFixRequest request,
            [FromServices] ReviewImplementation workflow, CancellationToken token) => CommentsJson.ResultAsync(workflow.AcceptAsync(projectId, id, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/implementations/{assignmentId:long}/control", (Guid projectId, Guid id, long assignmentId,
            [FromBody] ReviewFixControl request, [FromServices] ReviewImplementation workflow, CancellationToken token) =>
                CommentsJson.ResultAsync(workflow.ControlAsync(projectId, id, assignmentId, request.RequestId, request.Action, request.ExpectedRevision, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/replies", (Guid projectId, Guid id, [FromBody] ReplyRequest request,
            [FromServices] DiscussionReplies replies, CancellationToken token) => CommentsJson.ResultAsync(replies.SendAsync(projectId, id, request, token)));
        endpoints.MapGet("/projects/{projectId:guid}/subscriptions/{id:guid}/replies/{requestId:guid}", async (Guid projectId, Guid id, Guid requestId,
            [FromServices] IPluginProjectContext projects, [FromServices] ReviewStore store, CancellationToken token) =>
        { await projects.RepositoryAsync(projectId, token); return CommentsJson.Result((store.Read(projectId, id).Replies ?? []).SingleOrDefault(item => item.RequestId == requestId) ?? throw new KeyNotFoundException()); });
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/replies/{requestId:guid}/acknowledge", (Guid projectId, Guid id, Guid requestId,
            [FromBody] ReplyAcknowledgement request, [FromServices] DiscussionReplies replies, CancellationToken token) => CommentsJson.ResultAsync(replies.AcknowledgeAsync(projectId, id, requestId, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/deletions", (Guid projectId, Guid id, [FromBody] NoteDeleteRequest request,
            [FromServices] NoteDeletion deletions, CancellationToken token) => CommentsJson.ResultAsync(deletions.SendAsync(projectId, id, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/deletions/{requestId:guid}/acknowledge", (Guid projectId, Guid id, Guid requestId,
            [FromBody] NoteDeleteAcknowledgement request, [FromServices] NoteDeletion deletions, CancellationToken token) => CommentsJson.ResultAsync(deletions.AcknowledgeAsync(projectId, id, requestId, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/resolutions", (Guid projectId, Guid id, [FromBody] ResolutionRequest request,
            [FromServices] DiscussionResolution resolutions, CancellationToken token) => CommentsJson.ResultAsync(resolutions.SendAsync(projectId, id, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/resolutions/{requestId:guid}/control", (Guid projectId, Guid id, Guid requestId,
            [FromBody] ResolutionControl request, [FromServices] DiscussionResolution resolutions, CancellationToken token) => CommentsJson.ResultAsync(resolutions.ControlAsync(projectId, id, requestId, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/batches/preview", (Guid projectId, Guid id, [FromBody] BatchPreviewRequest request,
            [FromServices] ReviewBatches batches, CancellationToken token) => CommentsJson.ResultAsync(batches.PreviewAsync(projectId, id, request, token)));
        endpoints.MapPost("/projects/{projectId:guid}/subscriptions/{id:guid}/batches/{batchId:guid}/control", (Guid projectId, Guid id, Guid batchId, [FromBody] BatchControlRequest request,
            [FromServices] ReviewBatches batches, CancellationToken token) => CommentsJson.ResultAsync(batches.ControlAsync(projectId, id, batchId, request, token)));
    }
}

public sealed class CommentsSynchronizer(ReviewStore store, IServiceScopeFactory scopes)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> active = new();
    public async Task<Subscription> SyncAsync(Guid projectId, Guid id, CancellationToken token)
    {
        var requestedAt = DateTimeOffset.UtcNow;
        var gate = active.GetOrAdd(id, _ => new(1, 1));
        await gate.WaitAsync(token);
        try
        {
            var value = store.Read(projectId, id);
            if (value.Error is null && value.SynchronizedAt >= requestedAt) return value;
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().RepositoryAsync(projectId, token);
            var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
            if ((await settings.DisabledAsync(projectId, token)).Contains("gitlab-comments"))
                throw new InvalidOperationException("Плагин GitLab отключён для проекта; синхронизация не выполняется.");
            try
            {
                var snapshot = await scope.ServiceProvider.GetRequiredService<GitLabReader>().ReadAsync(projectId, value.Url, token);
                if ((await settings.DisabledAsync(projectId, token)).Contains("gitlab-comments"))
                    throw new UnauthorizedAccessException("Плагин отключён во время чтения; снимок не применяется.");
                return await store.ChangeAsync(projectId, id, current => store.Merge(current, snapshot), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or HttpRequestException or System.Text.Json.JsonException or KeyNotFoundException or OperationCanceledException)
            {
                // Never persist remote bodies/headers or exception URLs, which may contain sensitive server data.
                var message = error is InvalidOperationException ? error.Message : error is OperationCanceledException ? "Истекло ожидание GitLab; прежний снимок сохранён." : "GitLab недоступен или вернул неполные данные; прежний снимок сохранён.";
                return await store.ChangeAsync(projectId, id, current => current with { AttemptedAt = DateTimeOffset.UtcNow, Error = message }, token);
            }
        }
        finally { gate.Release(); }
    }
}

public sealed class CommentsWorker(ReviewStore store, CommentsSynchronizer sync, ILogger<CommentsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var item in store.All().Where(item => item.Enabled))
                {
                    if (item.AttemptedAt is { } attempted && DateTimeOffset.UtcNow - attempted < TimeSpan.FromSeconds(60)) continue;
                    try { await sync.SyncAsync(item.ProjectId, item.Id, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                    catch (Exception error) { logger.LogWarning("GitLab subscription {Id} not synchronized ({FailureType}).", item.Id, error.GetType().Name); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning("GitLab comments iteration unavailable ({FailureType}).", error.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}

