using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed class RemovalQueue(RemovalQueueStore store, IPluginProjectContext projects, IGitWorktreeSummaryReader reader)
{
    public async Task<QueuedRemoval> Enqueue(Guid projectId, Remove request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
        if (request.ArchiveOnly || request.ReplaceArchives is not null) throw new ArgumentException("Создание ZIP без удаления выполняется отдельной командой архивирования.");
        if (request.CleanupFailedAttempts && (!request.Permanent || request.Replaces is null)) throw new ArgumentException("Очистка неудачного ZIP требует явного удаления без архива с исходной операцией.");
        if (request.DeleteBranch && (request.ExpectedBranch is null || !request.Permanent && !request.ArchiveWorktree || request.CleanupMissing))
            throw new ArgumentException("Удаление локальной ветки — отдельный выбор для Archive/Permanent именованной копии.");
        if (request.ArchiveWorktree && (request.ArchiveUnavailable || request.CleanupMissing || request.IncludeIgnored || request.Permanent || request.Replaces is not null))
            throw new ArgumentException("Архивирование worktree — отдельный режим, без постоянного удаления и очистки регистрации.");
        if (request.Permanent && (request.ArchiveUnavailable || request.CleanupMissing || request.IncludeIgnored) || request.Replaces is not null && !request.Permanent)
            throw new ArgumentException("Удаление навсегда — отдельное подтверждение без режимов архивации.");
        if (request.Replaces is { } sourceId && request.ExpectedHead is null)
        {
            var source = store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == sourceId) ?? throw new KeyNotFoundException();
            request = request with { ExpectedHead = source.Request.ExpectedHead };
        }
        QueuedRemoval Replay(QueuedRemoval previous) => previous.ProjectId == projectId && previous.Request == request ? previous : throw new InvalidOperationException("RequestId уже использован с другими аргументами.");
        if (store.Read().SingleOrDefault(job => job.Request.RequestId == request.RequestId) is { } existing) return Replay(existing);
        var root = await projects.RepositoryAsync(projectId, token);
        // Admission needs fresh facts about this selected worktree, not a status
        // walk of every sibling. Destructive execution repeats the existing guards.
        var row = await reader.ReadWorktreeAsync(root, request.Directory, token);
        if (row is null || row.IsMainWorktree || row.Locked || request.ArchiveUnavailable && (!row.Exists || row.Summary.State == "Ready") || !request.Permanent && !request.ArchiveUnavailable && !request.CleanupMissing && (row.Prunable || !row.Exists || row.Summary.State != "Ready"))
            throw new InvalidOperationException("В очередь можно добавить только доступный дополнительный незаблокированный worktree.");
        if (row.Head != request.ExpectedHead || row.Branch != request.ExpectedBranch) throw new InvalidOperationException("Ветка/HEAD изменились. Обновите список перед подтверждением.");
        var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        var identity = request.Permanent
            ? row.Exists ? (await UnavailableWorktree.Guard(root, common, request, store.DataDirectory, token)).Identity
                : (await MissingRegistration.Capture(root, common, request with { Permanent = false, CleanupMissing = true }, token)).Identity
            : request.ArchiveUnavailable || request.ArchiveWorktree ? (await UnavailableWorktree.Guard(root, common, request, store.DataDirectory, token)).Identity : request.CleanupMissing ? (await MissingRegistration.Capture(root, common, request, token)).Identity : await WorktreeRemoval.Identity(row.Path, token);
        if (MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N")), request.RequestId) is not null)
            throw new InvalidOperationException("RequestId уже использован для другой операции; проверьте исходную квитанцию.");
        return await store.Change(jobs =>
        {
            if (jobs.SelectMany(job => job.Archive?.Archives ?? []).SelectMany(file => file.Commands ?? []).Any(command => command.RequestId == request.RequestId))
                throw new InvalidOperationException("RequestId уже использован для действия с архивом.");
            if (jobs.SingleOrDefault(job => job.Request.RequestId == request.RequestId) is { } previous) return Replay(previous);
            QueuedRemoval? replaced = null;
            if (request.Replaces is { } replacedId)
            {
                replaced = jobs.SingleOrDefault(job => job.Request.RequestId == replacedId && job.ProjectId == projectId) ?? throw new KeyNotFoundException();
                if (!PluginGit.Same(replaced.Repository, root) || !PluginGit.Same(replaced.Request.Directory, row.Path) || replaced.Request.ExpectedHead != request.ExpectedHead || replaced.Request.ExpectedBranch != request.ExpectedBranch)
                    throw new InvalidOperationException("Прежнее удаление относится к другой копии или ветке. Обновите список.");
                if (replaced.State is not ("AwaitingDecision" or "AwaitingDelivery" or "Deferred" or "Failed") || replaced.ProcessStops?.Any(ProcessStops.Pending) == true)
                    throw new InvalidOperationException("Прежняя операция изменилась. Сначала проверьте её исход или завершите запрос остановки процесса.");
                if (request.CleanupFailedAttempts && (!replaced.Request.ArchiveWorktree || replaced.Archive is not { DeletionStarted: false }))
                    throw new InvalidOperationException("Очистка неудачного ZIP не относится к этой исходной операции.");
            }
            if (jobs.Any(job => job != replaced && job.State is "Waiting" or "Running" or "AwaitingDecision" or "AwaitingDelivery" or "Deferred" && PluginGit.Same(job.Request.Directory, row.Path))) throw new InvalidOperationException("Этот worktree уже ожидает удаления, решения пользователя или отложен. Откройте исходную операцию в очереди.");
            if (jobs.Any(job => job.State == "Unknown" && PluginGit.Same(job.Request.Directory, row.Path))) throw new InvalidOperationException("Исход прежнего удаления неизвестен. Сначала проверьте Git и закройте ожидание в очереди; новый запрос не создан.");
            if (jobs.Any(job => PluginGit.Same(job.Request.Directory, row.Path) && ArchiveCommands.HasPending(job)))
                throw new InvalidOperationException("Для этого пути выполняется действие с архивом или его исход не подтверждён. Сначала проверьте исходную операцию.");
            if (jobs.Count >= 1000) throw new InvalidOperationException("Достигнут лимит истории очереди (1000 операций); требуется архивация.");
            var created = new QueuedRemoval(projectId, PluginGit.Address(root), PluginGit.Address(common), request, identity, DateTimeOffset.UtcNow, Archive: request.ArchiveUnavailable || request.ArchiveWorktree || request.Permanent
                ? new([], FailedAttemptsToDiscard: request.CleanupFailedAttempts ? ArchivedRemoval.FailedAttempts(replaced!.Archive!) : null) : null, RecoveryOf: replaced?.Request.RequestId);
            if (replaced is not null) jobs[jobs.IndexOf(replaced)] = replaced with { State = "Canceled", Message = "Заменено новым подтверждённым удалением навсегда. Прежние квитанции и архивы сохранены." };
            jobs.Add(created); return created;
        }, token);
    }
    public Task<QueuedRemoval> Cancel(Guid projectId, Guid id, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(job => job.ProjectId == projectId && job.Request.RequestId == id);
        if (index < 0) throw new KeyNotFoundException();
        var job = jobs[index];
        if (ProcessStops.Executing(job)) throw new InvalidOperationException("Началась остановка процесса. Сначала проверьте её результат; отмена не может отозвать уже начатое OS-действие.");
        if (job.State == "Canceled") return job;
        if (job.State is not ("Waiting" or "AwaitingDecision" or "AwaitingDelivery" or "Deferred")) throw new InvalidOperationException("Удаление уже началось или завершено. Из очереди можно убрать только ожидающую операцию.");
        return jobs[index] = job with { State = "Canceled", Message = job.Request.Permanent ? (job.Archive?.DeletionStarted == true ? "Дальнейшее удаление отменено. Уже удалённые файлы автоматически не возвращаются." : "Удаление отменено. Файлы не удалялись.") : job.Archive is null ? "Убрано из очереди пользователем. Worktree не удалялся." : job.Archive.DeletionStarted ? "Дальнейшее удаление отменено. Уже удалённые файлы автоматически не возвращаются; архивы и остатки сохранены." : "Удаление отменено до удаления файлов. Архивы сохранены." };
    }, token);
    public Task<QueuedRemoval> Acknowledge(Guid projectId, Guid id, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(job => job.ProjectId == projectId && job.Request.RequestId == id);
        if (index < 0) throw new KeyNotFoundException();
        var job = jobs[index];
        if (job.State == "Acknowledged") return job;
        if (job.State != "Unknown") throw new InvalidOperationException("Закрыть после ручной проверки можно только неизвестный исход.");
        if (job.Recovery is { State: "Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" }) throw new InvalidOperationException("Уже выполняется системная проверка. Ответьте на её адресное обращение в блоке удаления.");
        return jobs[index] = job with { State = "Acknowledged", Message = "Пользователь подтвердил ручную проверку исхода. Это не подтверждение удаления; Git-действия не повторялись. " + job.Message };
    }, token);
}

public sealed class RemovalQueueWorker(RemovalQueueStore store, IServiceScopeFactory scopes, ILogger<RemovalQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A live file handle, not the presence of a lock file, owns this worker.
        // It also prevents a second host from recovering another live host's claim.
        while (!stoppingToken.IsCancellationRequested)
        {
            FileStream? lease = null;
            try { lease = store.Lease("worker.lock"); }
            catch (IOException) { }
            if (lease is not null)
            {
                using (lease)
                {
                    try
                    {
                        await Recover(stoppingToken);
                        while (!stoppingToken.IsCancellationRequested)
                        {
                            try { await ProcessNext(stoppingToken); }
                            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                            catch (Exception error) { logger.LogWarning(error, "Очередь удаления worktree временно недоступна."); }
                            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception error) { logger.LogWarning(error, "Восстановление очереди удаления не подтверждено; выполнение остановлено."); }
                }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    private async Task Recover(CancellationToken token)
    {
        await using var archiveScope = scopes.CreateAsyncScope();
        await archiveScope.ServiceProvider.GetRequiredService<ArchiveCommands>().Recover(token);
        foreach (var job in store.Read().Where(job => job.State == "Running"))
        {
            if (job.Request.ArchiveUnavailable || job.Request.ArchiveWorktree || job.Request.ArchiveOnly || job.Request.Permanent)
            {
                await using var scope = scopes.CreateAsyncScope();
                var recovered = await scope.ServiceProvider.GetRequiredService<ArchivedRemoval>().Recover(job, token);
                await store.SetState(job.Request.RequestId, "Running", recovered.State, recovered.Message, token); continue;
            }
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N")), job.Request.RequestId);
            var state = receipt?.State == "Completed" ? "Completed" : "Unknown";
            await store.SetState(job.Request.RequestId, "Running", state, state == "Completed" ? null : "Предыдущее удаление прервано. Проверьте Git и исходную квитанцию; автоматического повтора не будет.", token, ArchiveFor(job));
        }
    }
    private async Task ProcessNext(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
        await scope.ServiceProvider.GetRequiredService<ArchiveRetention>().Sweep(token);
        await scope.ServiceProvider.GetRequiredService<RemovalRecovery>().Synchronize(token);
        await scope.ServiceProvider.GetRequiredService<ArchivedRemoval>().Synchronize(token);
        await scope.ServiceProvider.GetRequiredService<ProcessStops>().Sweep(token);
        await scope.ServiceProvider.GetRequiredService<ArchiveCommands>().ProcessNext(token);
        foreach (var job in store.Read().Where(job => job.State == "Waiting"))
        {
            try { if ((await settings.DisabledAsync(job.ProjectId, token)).Contains("git-worktrees")) continue; }
            catch (KeyNotFoundException)
            { await store.SetState(job.Request.RequestId, "Waiting", "Failed", "Проект больше недоступен; удаление не выполнялось.", token); continue; }
            var claimed = await store.Change(jobs =>
            {
                var index = jobs.FindIndex(item => item.Request.RequestId == job.Request.RequestId && item.State == "Waiting");
                if (index < 0 || jobs[index].ProcessStops?.Any(ProcessStops.Pending) == true) return false;
                jobs[index] = jobs[index] with { State = "Running", Message = null }; return true;
            }, token);
            if (!claimed) continue; // Cancellation won the atomic claim race.
            string state; string? message;
            try
            {
                if (job.Request.ArchiveUnavailable || job.Request.ArchiveWorktree || job.Request.ArchiveOnly || job.Request.Permanent)
                {
                    var result = await scope.ServiceProvider.GetRequiredService<ArchivedRemoval>().Run(job, token); state = result.State; message = result.Message;
                }
                else
                {
                    var receipt = await scope.ServiceProvider.GetRequiredService<WorktreeRemoval>().ExecuteAsync(job.ProjectId, job.Request, token, job.Repository, job.Identity);
                    state = receipt.State == "Completed" ? "Completed" : "Unknown"; message = receipt.Message;
                }
            }
            catch (OperationCanceledException) when ((job.Request.ArchiveUnavailable || job.Request.ArchiveWorktree || job.Request.ArchiveOnly || job.Request.Permanent) && token.IsCancellationRequested) { return; } // Recovery distinguishes pre-delete checks from armed mutation.
            catch (RemovalRepositoryBusyException error) { state = "Waiting"; message = error.Message; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException)
            { state = "Failed"; message = error.Message; }
            catch (Exception error) { state = "Unknown"; message = "Исход не подтверждён; автоматического повтора не будет. " + error.Message; }
            // Persist even during shutdown. A failed final write leaves Running,
            // which startup recovers conservatively instead of replaying Git.
            await store.SetState(job.Request.RequestId, "Running", state, message, CancellationToken.None, ArchiveFor(job));
            return;
        }
    }
    private static string? ArchiveFor(QueuedRemoval job)
    {
        if (!job.Request.CleanupMissing) return null;
        var path = MissingRegistration.ArchivePath(PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N")), job.Request.RequestId);
        return File.Exists(path) ? path : null;
    }
}
