using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatchPreviewRequest(Guid RequestId, string Directory, string ExpectedWorktreeRevision, string ExpectedBinding,
    string Model, string? Variant, string Mode);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatchControlRequest(string Action);
public sealed record ReviewBatchItem(ReviewRequest Request, string State = "Queued", string? Error = null);
public sealed record ReviewBatch(Guid Id, BatchPreviewRequest Request, string WorktreeToken, DateTimeOffset CreatedAt, string State,
    IReadOnlyList<ReviewBatchItem> Items, int Total, int Skipped, string? Error = null);

public sealed class ReviewBatches(ReviewStore store, WorktreeConnections worktrees, ReviewService reviews)
{
    public async Task<ReviewBatch> PreviewAsync(Guid projectId, Guid id, BatchPreviewRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.Mode is not ("All" or "WithoutCurrent")) throw new ArgumentException("Выберите состав прогона и исходный RequestId.");
        var value = store.Read(projectId, id);
        if ((value.Batches ?? []).SingleOrDefault(b => b.Id == request.RequestId) is { } old)
            return old.Request == request ? old : throw new InvalidOperationException("RequestId связан с другим составом прогона.");
        await reviews.DemandEnabled(projectId, token);
        await worktrees.DemandCurrentAsync(projectId, id, request.Directory, request.ExpectedWorktreeRevision, token);
        var view = await worktrees.ReadAsync(projectId, request.Directory, token);
        var subscription = view.Subscription ?? throw new InvalidOperationException("Собственный MR не подключён.");
        if (!view.IsCurrent || subscription.Id != id || subscription.ReviewBinding != request.ExpectedBinding || !Fresh(value)) throw new InvalidOperationException("Обновите MR и привязку перед просмотром состава.");
        var items = new List<ReviewBatchItem>();
        foreach (var discussion in subscription.Snapshot!.Discussions)
        {
            var jobs = subscription.Reviews.Where(j => j.DiscussionId == discussion.Id).ToArray(); var latest = jobs.LastOrDefault();
            if (jobs.Any(j => j.Status is "Queued" or "Running" or "Unknown")) continue;
            if (request.Mode == "WithoutCurrent" && latest is { IsCurrent: true, Recommendation: not null } && latest.Status is "Answered" or "Blocked" or "NeedsClarification" && latest.CodeContext?.IsCurrent != false) continue;
            var review = new ReviewRequest(Guid.NewGuid(), discussion.Id, discussion.Version, request.ExpectedBinding, request.Model, request.Variant, request.Directory, request.ExpectedWorktreeRevision);
            ReviewIdentity.Validate(review); items.Add(new(review));
        }
        var error = items.Count + (value.Reviews ?? []).Count > 100 ? "Не хватает места в лимите 100 сохранённых разборов MR. Попробуйте «Без актуального разбора»; история не удаляется и платный запуск не начат." : null;
        var batch = new ReviewBatch(request.RequestId, request, view.Token, DateTimeOffset.UtcNow, "Preview", items, subscription.Snapshot.Discussions.Count,
            subscription.Snapshot.Discussions.Count - items.Count, error);
        var stored = await store.ChangeAsync(projectId, id, current =>
        {
            if ((current.Batches ?? []).SingleOrDefault(b => b.Id == request.RequestId) is { } replay)
                return replay.Request == request ? current : throw new InvalidOperationException("RequestId связан с другим составом прогона.");
            if ((current.Batches ?? []).Count >= 100) throw new InvalidOperationException("Лимит сохранённых прогонов достигнут; история сохранена.");
            if (current.History.LastOrDefault() is not { } snapshot || ReviewIdentity.Binding(snapshot) != request.ExpectedBinding) throw new InvalidOperationException("MR изменился во время подготовки состава.");
            return current with { Batches = [.. current.Batches ?? [], batch] };
        }, token);
        return Find(stored, request.RequestId);
    }
    public async Task<ReviewBatch> ControlAsync(Guid projectId, Guid id, Guid batchId, BatchControlRequest request, CancellationToken token)
    {
        await reviews.DemandEnabled(projectId, token);
        var batch = Find(store.Read(projectId, id), batchId);
        await worktrees.DemandCurrentAsync(projectId, id, batch.Request.Directory, batch.Request.ExpectedWorktreeRevision, token);
        var view = await worktrees.ReadAsync(projectId, batch.Request.Directory, token);
        var result = await store.ChangeAsync(projectId, id, current => Update(current, batchId, saved =>
        {
            if (request.Action == "start")
            {
                if (saved.State != "Preview") return saved;
                if (saved.Error is not null || saved.Items.Count == 0) throw new InvalidOperationException(saved.Error ?? "В составе нет обсуждений для запуска.");
                if (!Fresh(current) || view.Token != saved.WorktreeToken || current.History.LastOrDefault() is not { } snapshot || ReviewIdentity.Binding(snapshot) != saved.Request.ExpectedBinding)
                    throw new InvalidOperationException("Код или MR изменился после preview. Подготовьте новый состав; ИИ не запущен.");
                if ((current.Batches ?? []).Any(b => b.Id != batchId && b.State is "Queued" or "Running")) throw new InvalidOperationException("Для MR уже идёт прогон. Продолжите исходный или остановите оставшуюся очередь.");
                return saved with { State = "Queued" };
            }
            if (request.Action == "stop") return saved.State is "Preview" or "Queued" or "Running" ? saved with { State = "Stopped", Items = saved.Items.Select(i => i.State == "Queued" ? i with { State = "Skipped", Error = "Остановлено человеком до запуска." } : i).ToArray() } : saved;
            throw new ArgumentException("Неизвестное действие прогона.");
        }), token);
        return Find(result, batchId);
    }
    public async Task TickAsync(Guid projectId, Guid id, Guid batchId, CancellationToken token)
    {
        using var lease = store.ReviewLease(id, batchId);
        await reviews.DemandEnabled(projectId, token);
        var current = store.Read(projectId, id); var batch = Find(current, batchId);
        if (batch.State is not ("Queued" or "Running" or "Stopped")) return;
        var pending = batch.Items.FirstOrDefault(i => i.State is "Queued" or "Submitting" or "Admitted");
        if (pending is null) { await Patch(b => b with { State = "Completed" }); return; }
        var job = (current.Reviews ?? []).SingleOrDefault(j => j.Id == pending.Request.RequestId);
        if (job is not null)
        {
            var itemState = ReviewIdentity.Active(job) ? "Admitted" : job.Status is "Answered" or "NeedsClarification" or "Blocked" ? "Completed" : "Failed";
            await Item(itemState, job.Error);
            return;
        }
        if (batch.State == "Stopped") { await Item("Skipped", "Остановлено до регистрации review."); return; }
        try
        {
            await worktrees.DemandCurrentAsync(projectId, id, batch.Request.Directory, batch.Request.ExpectedWorktreeRevision, token);
            var view = await worktrees.ReadAsync(projectId, batch.Request.Directory, token);
            if (view.Token != batch.WorktreeToken || view.Subscription?.ReviewBinding != batch.Request.ExpectedBinding) throw new InvalidOperationException("Код, MR или привязка изменились. Оставшаяся очередь не запускается; подготовьте новый состав.");
            if ((current.Reviews ?? []).Any(j => j.Request.DiscussionId == pending.Request.DiscussionId && j.CreatedAt >= batch.CreatedAt))
            { await Item("Skipped", "Для обсуждения уже запущен отдельный разбор после preview."); return; }
            await Item("Submitting"); // One in-flight intent. Stop affects only the rest.
            if (Find(store.Read(projectId, id), batchId).Items.Single(i => i.Request.RequestId == pending.Request.RequestId).State != "Submitting") return;
            await reviews.SubmitAsync(projectId, id, pending.Request, token);
            await Item("Admitted");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var admitted = (store.Read(projectId, id).Reviews ?? []).Any(j => j.Id == pending.Request.RequestId);
            if (admitted) await Item("Admitted");
            else await Item("Failed", error is InvalidOperationException or ArgumentException ? error.Message : "Запуск не подтверждён; проверьте исходный RequestId. Автоматического второго input нет.");
        }
        async Task Patch(Func<ReviewBatch, ReviewBatch> change) => _ = await store.ChangeAsync(projectId, id, value => Update(value, batchId, change), token);
        async Task Item(string state, string? error = null) => await Patch(b => b.State == "Stopped" && state == "Submitting" ? b : b with { State = b.State == "Stopped" ? b.State : "Running",
            Items = b.Items.Select(i => i.Request.RequestId == pending.Request.RequestId ? i with { State = state, Error = error } : i).ToArray() });
    }
    private static bool Fresh(Subscription value) => value.Error is null && value.SynchronizedAt is { } at && DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(5);
    private static ReviewBatch Find(Subscription value, Guid id) => (value.Batches ?? []).SingleOrDefault(b => b.Id == id) ?? throw new KeyNotFoundException();
    private static Subscription Update(Subscription value, Guid id, Func<ReviewBatch, ReviewBatch> change) => value with { Batches = (value.Batches ?? []).Select(b => b.Id == id ? change(b) : b).ToArray() };
}

public sealed class ReviewBatchWorker(ReviewStore store, IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
                foreach (var value in store.All().Where(v => (v.Batches ?? []).Any(Active)))
                {
                    if (!scope.ServiceProvider.GetRequiredService<IPluginProjectScope>().Allows("gitlab-comments", value.ProjectId) || (await settings.DisabledAsync(value.ProjectId, stoppingToken)).Contains("gitlab-comments")) continue;
                    foreach (var batch in (value.Batches ?? []).Where(Active).Take(1))
                        try { await scope.ServiceProvider.GetRequiredService<ReviewBatches>().TickAsync(value.ProjectId, value.Id, batch.Id, stoppingToken); }
                        catch (Exception error) when (error is not OutOfMemoryException && !stoppingToken.IsCancellationRequested) { /* Original durable queue remains visible, no new IDs. */ }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    private static bool Active(ReviewBatch batch) => batch.State is "Queued" or "Running" || batch.State == "Stopped" && batch.Items.Any(i => i.State is "Submitting" or "Admitted");
}
