using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class ReviewRunner(ReviewStore store, IServiceScopeFactory scopes, ILogger<ReviewRunner> logger)
{
    public async Task RunAsync(Guid projectId, Guid subscriptionId, Guid requestId, CancellationToken token)
    {
        FileStream lease;
        try { lease = store.ReviewLease(subscriptionId, requestId); }
        catch (IOException) { return; } // A live writer owns this job, including across host instances.
        using (lease)
        {
            var job = ReviewService.Find(store.Read(projectId, subscriptionId), requestId);
            if (job.Status is not ("Queued" or "Running")) return;
            await using var scope = scopes.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<ReviewService>();
            try { await service.DemandEnabled(projectId, token); }
            catch (ReviewGuardException) { return; } // Preserve a queued/recoverable job while disabled.
            try
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token); budget.CancelAfter(TimeSpan.FromMinutes(5)); var ct = budget.Token;
                if (job.Phase == "PreparingContext")
                {
                    await Save(job with { Status = "Running" });
                    job = await service.PrepareAsync(projectId, subscriptionId, job, ct);
                }
                if (job.Phase == "CreatingChat")
                    throw new ReviewGuardException("Исход создания review-чата неизвестен. Автоматическое создание нового запрещено.");
                if (job.Phase == "Queued")
                {
                    if (job.Request.Directory is not null) await scope.ServiceProvider.GetRequiredService<WorktreeConnections>().DemandCurrentAsync(projectId, subscriptionId, job.Request.Directory, job.Request.ExpectedWorktreeRevision, ct);
                    if (job.CodeContext is { } code && await scope.ServiceProvider.GetRequiredService<DiscussionCodeContexts>().IsCurrentAsync(projectId, code, ct) == false)
                    { await Save(job with { Phase = "Finished", Status = "Stale", Error = "Локальный код изменился до запуска; сессия не создавалась.", CompletedAt = DateTimeOffset.UtcNow }); return; }
                    if (!ReviewIdentity.Current(store.Read(projectId, subscriptionId), job.Request))
                    { await Save(job with { Phase = "Finished", Status = "Stale", Error = "Редакция изменилась до запуска; сессия не создавалась.", CompletedAt = DateTimeOffset.UtcNow }); return; }
                    await Save(job with { Phase = "CreatingChat", Status = "Running", Error = null });
                    var created = await scope.ServiceProvider.GetRequiredService<IChatSessions>().CreateAsync(new(
                        "GitLab review · !" + store.Read(projectId, subscriptionId).History.Last().Iid + " · " + requestId.ToString("N"), job.Directory, null), ct);
                    // Once ChatId is known, host cancellation must not erase that address.
                    await Save(job with { ChatId = created.ChatId, Phase = "Ready" });
                }
                if (job.ChatId is null) throw new ReviewGuardException("У review нет зарегистрированного ChatId.");
                if (job.Phase == "Ready" && !ReviewIdentity.Current(store.Read(projectId, subscriptionId), job.Request))
                { await Save(job with { Phase = "Finished", Status = "Stale", Error = "Редакция изменилась до input; исходный чат сохранён без нового сообщения.", CompletedAt = DateTimeOffset.UtcNow }); return; }
                await Save(job with { Status = "Running", Error = null });
                var answer = await scope.ServiceProvider.GetRequiredService<NativeReviewer>().RunAsync(job,
                    async () =>
                    {
                        await service.DemandEnabled(projectId, ct);
                        if (job.Request.Directory is not null) await scope.ServiceProvider.GetRequiredService<WorktreeConnections>().DemandCurrentAsync(projectId, subscriptionId, job.Request.Directory, job.Request.ExpectedWorktreeRevision, ct);
                        if (!ReviewIdentity.Current(store.Read(projectId, subscriptionId), job.Request))
                            throw new ReviewGuardException("Редакция изменилась до отправки. Input не отправлен.");
                        if (job.CodeContext is { } code && await scope.ServiceProvider.GetRequiredService<DiscussionCodeContexts>().IsCurrentAsync(projectId, code, ct) == false)
                            throw new ReviewGuardException("Локальный код изменился до отправки. Input не отправлен; перечитайте контекст.");
                        await Save(job with { Phase = "Sent" }); // durable admission intent, before the only POST /prompt
                    }, async () =>
                    {
                        // Native polling and client-MCP callbacks run concurrently.
                        // Never share the runner's scoped EF unit of work between them.
                        await using var guardScope = scopes.CreateAsyncScope();
                        await guardScope.ServiceProvider.GetRequiredService<ReviewService>().DemandEnabled(projectId, ct);
                    }, ct, job.ContractVersion >= 7 ? scope.ServiceProvider.GetRequiredService<ReviewResearchTools>().Create(projectId, job, async researchToken =>
                    {
                        await using var researchScope = scopes.CreateAsyncScope();
                        var researchServices = researchScope.ServiceProvider;
                        await researchServices.GetRequiredService<ReviewService>().DemandEnabled(projectId, researchToken);
                        var observed = await researchServices.GetRequiredService<WorktreeConnections>().DemandObservationAsync(projectId, subscriptionId, job.Directory, job.Request.ExpectedWorktreeRevision, researchToken);
                        if (!ReviewIdentity.Current(store.Read(projectId, subscriptionId), job.Request)) throw new ReviewGuardException("Редакция обсуждения/MR изменилась; новые чтения остановлены. Исходный анализ сохранён.");
                        if (job.CodeContext is { } captured && await researchServices.GetRequiredService<DiscussionCodeContexts>().IsCurrentAtAsync(captured, observed, new Dictionary<string, CodeText>(StringComparer.Ordinal), researchToken) == false)
                            throw new ReviewGuardException("Git/исходный файл изменился после подготовки. Новые чтения остановлены; запустите анализ текущей редакции, не смешивая версии.");
                    }) : null);
                var currentContext = true;
                if (job.ContractVersion >= 4)
                {
                    // Recheck current remote edition and local capture before applying
                    // any new automatic mark. Failure preserves the analysis, not authority.
                    try
                    {
                        await scope.ServiceProvider.GetRequiredService<WorktreeConnections>().DemandCurrentAsync(projectId, subscriptionId, job.Directory, job.Request.ExpectedWorktreeRevision, ct);
                        var refreshed = await scope.ServiceProvider.GetRequiredService<CommentsSynchronizer>().SyncAsync(projectId, subscriptionId, ct);
                        currentContext = refreshed.Error is null && ReviewIdentity.Current(refreshed, job.Request) &&
                            (job.CodeContext is not { } captured || await scope.ServiceProvider.GetRequiredService<DiscussionCodeContexts>().IsCurrentAsync(projectId, captured, ct) != false);
                        await service.DemandEnabled(projectId, ct);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested) { currentContext = false; }
                }
                var finished = job with { Phase = "Finished", Status = answer.Outcome, Reply = answer.Reply, Recommendation = answer.Recommendation, Error = null, CompletedAt = DateTimeOffset.UtcNow,
                    ResearchWait = job.ResearchWait is { } wait ? wait with { State = "Completed" } : null };
                using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await store.ChangeAsync(projectId, subscriptionId, current => DiscussionStatuses.Complete(current, finished, currentContext), completion.Token);
                job = finished;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Native read-only execution may finish independently. Recovery reads
                // the same ChatId/input after restart and never repeats an admission.
                throw;
            }
            catch (Exception error)
            {
                logger.LogWarning("GitLab review {RequestId} paused/failed ({FailureType}).", requestId, error.GetType().Name);
                if (error is ReviewResearchUnavailableException)
                {
                    // A single reply authorizes one recheck, not an endless retry
                    // loop against the same already-answered AInbox request.
                    await Save(job with { Status = "Unknown", Error = error.Message,
                        ResearchWait = job.ResearchWait is { State: "Resuming" } previous
                            ? previous with { Reason = error.Message, State = "RetryFailed", DeliveryError = null }
                            : new(error.Message, "PendingDelivery"), CompletedAt = null });
                    await scope.ServiceProvider.GetRequiredService<ReviewResearchDecisions>().ReconcileAsync(projectId, subscriptionId, job.Id, token);
                    return;
                }
                var preparation = job.Phase == "PreparingContext";
                var terminal = preparation || error is ReviewModelFailureException || job.Phase is "Queued" or "Ready";
                var message = error is ReviewGuardException or ReviewModelFailureException or InvalidOperationException
                    ? error.Message : error is OperationCanceledException ? "Истекло ожидание review. Проверьте исходную сессию; повторного input нет."
                    : "Связь с review-сессией не подтверждена. Проверьте исходный RequestId; новый чат/input не создавались.";
                await Save(job with { Phase = preparation ? "PreparationFailed" : terminal ? "Finished" : job.Phase, Status = terminal ? "Failed" : "Unknown", Error = message, CompletedAt = DateTimeOffset.UtcNow });
            }
            async Task Save(ReviewJob next)
            {
                // Persist recovery addresses/phases even if a caller/host just cancelled.
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await store.ChangeAsync(projectId, subscriptionId, current => ReviewService.Replace(current, next), persist.Token);
                job = next;
            }
        }
    }
}

public sealed class ReviewWorker(ReviewStore store, ReviewRunner runner, IServiceScopeFactory scopes, ILogger<ReviewWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new Dictionary<(Guid Subscription, Guid Request), Task>();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var candidates = store.All().SelectMany(subscription => (subscription.Reviews ?? [])
                    .Where(job => job.Status is "Queued" or "Running").Select(job => new { subscription.ProjectId, subscription.Id, Job = job }))
                    .OrderBy(item => item.Job.CreatedAt).ToArray();
                await using var scope = scopes.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ModuleContracts.Plugins.IPluginProjectSettings>();
                var enabled = new HashSet<Guid>();
                foreach (var subscription in store.All())
                    foreach (var waiting in (subscription.Reviews ?? []).Where(job => job.Status == "Unknown" && job.ResearchWait?.State is "PendingDelivery" or "Waiting"))
                    {
                        FileStream pendingLease;
                        try { pendingLease = store.ReviewLease(subscription.Id, waiting.Id); }
                        catch (IOException) { continue; }
                        using (pendingLease) await scope.ServiceProvider.GetRequiredService<ReviewResearchDecisions>().ReconcileAsync(subscription.ProjectId, subscription.Id, waiting.Id, stoppingToken);
                    }
                foreach (var projectId in candidates.Select(item => item.ProjectId).Distinct())
                {
                    try { if (!(await settings.DisabledAsync(projectId, stoppingToken)).Contains("gitlab-comments")) enabled.Add(projectId); }
                    catch (KeyNotFoundException) { /* A removed project must not block another project's queue. */ }
                }
                foreach (var pair in running.Where(pair => pair.Value.IsCompleted).ToArray())
                {
                    try { await pair.Value; }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                    catch (Exception error) { logger.LogWarning("Review worker ended ({FailureType}).", error.GetType().Name); }
                    running.Remove(pair.Key);
                }
                foreach (var item in candidates.Where(item => enabled.Contains(item.ProjectId) && !running.ContainsKey((item.Id, item.Job.Id))).Take(Math.Max(0, 4 - running.Count)))
                    running[(item.Id, item.Job.Id)] = runner.RunAsync(item.ProjectId, item.Id, item.Job.Id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning("GitLab review queue unavailable ({FailureType}).", error.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
        try { await Task.WhenAll(running.Values); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
