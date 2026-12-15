using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record ArchiveCommand(Guid RequestId, string Action, DateTimeOffset CreatedAt, string State = "Waiting",
    string? Message = null, bool MutationStarted = false, DateTimeOffset? FinishedAt = null,
    string? DeleteCurrentVersion = null, ArchiveFileStamp? DeletionStamp = null,
    Guid? CleanupAfterRemovalId = null, Guid? ReplacementArchiveId = null, string? ReplacementSha256 = null);
public sealed record ArchiveActionRequest(Guid RequestId, string? DeleteCurrentVersion = null);

// Admission only in HTTP; heavy work shares RemovalQueueWorker's one owner-wide
// lane, cross-process worker lease and bounded durable store. No detached tasks.
public sealed partial class ArchiveCommands(RemovalQueueStore store, IPluginProjectContext projects, IServiceProvider services, TimeProvider clock)
{
    internal static bool Pending(ArchiveCommand command) => command.State is "Waiting" or "Running" or "Unknown";
    internal static bool HasPending(QueuedRemoval job, Guid? archiveId = null) =>
        job.Archive?.Archives.Any(file => (archiveId is null || file.Id == archiveId) && file.Commands?.Any(Pending) == true) == true;
    internal static bool Settled(QueuedRemoval job, IReadOnlyList<QueuedRemoval> jobs) => job.State is "Completed" or "Canceled" ||
        job.Request.ArchiveOnly && job.State == "Failed" || job.State == "Continued" && job.Recovery is { State: "Continued", ContinuedBy: { } next } &&
        jobs.Any(value => value.Request.RequestId == next && value.RecoveryOf == job.Request.RequestId && value.ProjectId == job.ProjectId &&
            value.State == "Completed" && PluginGit.Same(value.Repository, job.Repository) && PluginGit.Same(value.Request.Directory, job.Request.Directory));
    internal static HashSet<Guid> SettledIds(IReadOnlyList<QueuedRemoval> jobs)
    {
        var completed = jobs.Where(job => job.State == "Completed").ToDictionary(job => job.Request.RequestId);
        return jobs.Where(job => job.State is "Completed" or "Canceled" || job.Request.ArchiveOnly && job.State == "Failed" ||
            job.State == "Continued" && job.Recovery is { State: "Continued", ContinuedBy: { } id } && completed.TryGetValue(id, out var next) &&
            next.RecoveryOf == job.Request.RequestId && next.ProjectId == job.ProjectId && PluginGit.Same(next.Repository, job.Repository) && PluginGit.Same(next.Request.Directory, job.Request.Directory))
            .Select(job => job.Request.RequestId).ToHashSet();
    }
    private static string Journal(QueuedRemoval job) => PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N"));
    private static JsonObject Payload(QueuedRemoval job, WorktreeArchive file, ArchiveCommand command)
    {
        var payload = new JsonObject { ["archiveId"] = file.Id, ["action"] = command.Action,
            ["sha256"] = command.DeleteCurrentVersion is null ? file.FileStamp?.Hash : command.DeletionStamp?.Hash, ["removalId"] = job.Request.RequestId };
        if (command.DeleteCurrentVersion is not null) payload["deleteCurrentVersion"] = command.DeleteCurrentVersion;
        if (command.CleanupAfterRemovalId is not null)
        {
            payload["cleanupAfterRemovalId"] = command.CleanupAfterRemovalId;
            payload["replacementArchiveId"] = command.ReplacementArchiveId;
            payload["replacementSha256"] = command.ReplacementSha256;
        }
        return payload;
    }
    private static (QueuedRemoval Job, WorktreeArchive File) Find(List<QueuedRemoval> jobs, Guid project, Guid removal, Guid archive)
    {
        var job = jobs.SingleOrDefault(value => value.ProjectId == project && value.Request.RequestId == removal) ?? throw new KeyNotFoundException();
        return (job, job.Archive?.Archives.SingleOrDefault(value => value.Id == archive) ?? throw new KeyNotFoundException());
    }
    private static void Replace(List<QueuedRemoval> jobs, QueuedRemoval job, WorktreeArchive file) =>
        jobs[jobs.IndexOf(job)] = job with { Archive = job.Archive! with { Archives = job.Archive.Archives.Select(value => value.Id == file.Id ? file : value).ToArray() } };
    internal static string? MetadataBlock(QueuedRemoval job, WorktreeArchive file, string action, bool settled = false)
    {
        if (file.Path is null) return "Архив не создан: файл ZIP не сохранён. Удалять или восстанавливать нечего.";
        if (file.Cleanup?.State == "Deleted") return "Этот архив уже удалён. Повторное удаление или восстановление невозможно.";
        if (file.Cleanup?.State == "Missing") return "Файл архива отсутствует. Удалять или восстанавливать нечего.";
        if (file.Cleanup?.State == "Deleting") return "Архив уже удаляется. Дождитесь завершения исходной операции.";
        if (!settled && job.State is not ("Completed" or "Canceled")) return "Исходная операция с worktree не завершена. Проверьте её состояние в очереди; новое действие с архивом не создано.";
        if (file.FileStamp is null && action != "delete") return "Исходная контрольная сумма ZIP не сохранена. Автоматическое разархивирование недоступно.";
        if (file.Cleanup is { CancellationPending: true } || file.Cleanup?.State is "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision")
            return "Сначала завершите или отмените текущее решение по очистке ZIP в очереди; архив сохранён.";
        if (HasPending(job, file.Id)) return "Для этого архива уже есть незавершённое действие. Проверьте исходную операцию; новый запрос не создан.";
        if (action == "restore-branch")
            return job.State == "Completed" && file.Complete && file.History is not null && ArchivedRemoval.DeleteBranchRequested(job) &&
                file.BranchRestoredAt is null && file.RestoredAt is null ? null : "Для этого архива нет доступного восстановления удалённой ветки.";
        if (action == "restore" && !file.Complete) return "Автоматическое разархивирование недоступно: успешное создание архива не подтверждено. Подробности — в операции архивирования в очереди удаления.";
        if (action == "restore" && job.State != "Completed" && !(settled && job.State == "Continued")) return "Исходная операция не завершена успешно. Восстановление недоступно.";
        return null;
    }
    private async Task Demand(QueuedRemoval job, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) ||
            (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees"))
            throw new InvalidOperationException("Плагин выключен или недоступен. Архив сохранён; включите его явно для продолжения.");
        var root = await projects.RepositoryAsync(job.ProjectId, token);
        if (!PluginGit.Same(root, job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common))
            throw new InvalidOperationException("Репозиторий проекта изменился. Верните прежний адрес проекта; архив не изменён.");
    }
    public async Task<ArchiveCommand> Enqueue(Guid project, Guid removal, Guid archive, string action, Guid requestId, CancellationToken token, string? deleteCurrentVersion = null)
    {
        if (requestId == Guid.Empty || action is not ("restore" or "restore-branch" or "delete")) throw new ArgumentException("Нужны RequestId и действие с архивом.");
        if (deleteCurrentVersion is not null && (action != "delete" || deleteCurrentVersion.Length > 100)) throw new ArgumentException("Подтверждение текущего файла относится только к удалению выбранного ZIP.");
        var saved = Find(store.Read(), project, removal, archive);
        await Demand(saved.Job, token);
        if (saved.File.Commands?.Any(command => command.RequestId == requestId) != true && MutationJournal.Read(Journal(saved.Job), requestId) is not null)
            throw new InvalidOperationException("RequestId уже использован для другой Git-операции. Проверьте её исходную квитанцию; действие с архивом не создано.");
        ArchiveAvailability? availability = null;
        if (saved.File.Commands?.Any(command => command.RequestId == requestId) != true)
            availability = (await services.GetRequiredService<ArchiveAvailabilityReader>().Read([saved.Job with { Archive = saved.Job.Archive! with { Archives = [saved.File] } }], token))[archive];
        return await store.Change(jobs =>
        {
            var (job, file) = Find(jobs, project, removal, archive);
            var previous = jobs.SelectMany(value => value.Archive?.Archives ?? []).SelectMany(value => value.Commands ?? []).SingleOrDefault(value => value.RequestId == requestId);
            if (previous is not null)
                return file.Commands?.Contains(previous) == true && previous.Action == action && previous.DeleteCurrentVersion == deleteCurrentVersion
                    ? previous : throw new InvalidOperationException("RequestId уже относится к другому архиву, действию или подтверждённому файлу.");
            if (jobs.Any(value => value.Request.RequestId == requestId)) throw new InvalidOperationException("RequestId уже использован для удаления worktree.");
            if (availability is null) throw new InvalidOperationException("Наличие ZIP не проверено. Перечитайте состояние архива.");
            if (availability.State is not ("Present" or "Unverified")) throw new InvalidOperationException(availability.Message);
            if (MetadataBlock(job, file, action, Settled(job, jobs)) is { } reason) throw new InvalidOperationException(reason);
            if (WorktreeBackups.Protects(jobs, job.Request.RequestId, file.Id)) throw new InvalidOperationException("Этот ZIP сохраняется до подтверждённого создания нового архива. Дождитесь результата или отмените архивирование.");
            if (file.FileStamp is null && action == "delete")
            {
                if (deleteCurrentVersion is null) throw new InvalidOperationException("Исходная контрольная сумма не сохранена. Подтвердите удаление выбранного найденного ZIP.");
                if (availability.DeleteCurrentVersion != deleteCurrentVersion) throw new InvalidOperationException("ZIP изменился после выбора. Перечитайте архив и подтвердите удаление заново; новый запрос не создан.");
            }
            else if (deleteCurrentVersion is not null) throw new InvalidOperationException("Состояние исходной контрольной суммы изменилось. Перечитайте архив перед действием.");
            if (HasPending(job, archive) || (action is "restore" or "restore-branch") && jobs.Any(value => PluginGit.Same(value.Request.Directory, job.Request.Directory) &&
                (HasPending(value) || value.State is "Waiting" or "Running" or "Unknown" or "AwaitingDecision" or "AwaitingDelivery" or "Deferred")))
                throw new InvalidOperationException("Для этого архива или пути уже есть незавершённое действие. Проверьте исходную операцию; новый запрос не создан.");
            if ((file.Commands?.Count ?? 0) >= 32 || jobs.SelectMany(value => value.Archive?.Archives ?? []).SelectMany(value => value.Commands ?? []).Count() >= 1000)
                throw new InvalidOperationException("Достигнут лимит истории действий с архивами. Сохраните историю перед освобождением места.");
            var command = new ArchiveCommand(requestId, action, clock.GetUtcNow(), DeleteCurrentVersion: deleteCurrentVersion);
            Replace(jobs, job, file with { Commands = [.. file.Commands ?? [], command] }); return command;
        }, token);
    }
    private Task<bool> Change(QueuedRemoval job, WorktreeArchive file, ArchiveCommand command, Func<WorktreeArchive, ArchiveCommand, (WorktreeArchive, ArchiveCommand)> change, CancellationToken token) => store.Change(jobs =>
    {
        var current = Find(jobs, job.ProjectId, job.Request.RequestId, file.Id);
        var actual = current.File.Commands?.SingleOrDefault(value => value.RequestId == command.RequestId);
        if (actual is null || actual.State != command.State || actual.MutationStarted != command.MutationStarted) return false;
        var (nextFile, next) = change(current.File, actual);
        Replace(jobs, current.Job, nextFile with { Commands = current.File.Commands!.Select(value => value.RequestId == command.RequestId ? next : value).ToArray() }); return true;
    }, token);
    private Task Finish(QueuedRemoval job, WorktreeArchive file, ArchiveCommand command, string state, string? message, CancellationToken token) =>
        Change(job, file, command, (current, actual) => (
            state != "Completed" ? current : command.Action == "restore" ? current with { RestoredAt = clock.GetUtcNow(), BranchRestoredAt = current.History is null ? current.BranchRestoredAt : clock.GetUtcNow() } :
            command.Action == "restore-branch" ? current with { BranchRestoredAt = clock.GetUtcNow() } : current with {
                Cleanup = new("Deleted", "Архив удалён.", FinishedAt: clock.GetUtcNow()) },
            actual with { State = state, Message = message, FinishedAt = clock.GetUtcNow() }), token);
    public async Task Recover(CancellationToken token)
    {
        foreach (var job in store.Read())
        foreach (var file in job.Archive?.Archives ?? [])
        foreach (var command in (file.Commands ?? []).Where(value => value.State == "Running"))
        {
            if (!command.MutationStarted)
                await Change(job, file, command, (current, actual) => (current, actual with { State = "Waiting", Message = "Проверка прервалась до изменения файлов; ожидается повторная проверка." }), token);
            else
            {
                PluginReceipt? receipt = null;
                try
                {
                    // A matching UUID alone is not evidence for this archive/action.
                    // This call checks the exact payload of an EXISTING receipt.
                    // The callback never repeats a native operation.
                    if (MutationJournal.Read(Journal(job), command.RequestId) is not null)
                        receipt = await MutationJournal.Execute(Journal(job), command.RequestId, Payload(job, file, command),
                            _ => throw new InvalidOperationException("Исходная квитанция исчезла; native действие не повторяется."), token, WorktreeJson.Options);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException) { }
                await Finish(job, file, command, receipt?.State == "Completed" ? "Completed" : "Unknown",
                    receipt?.State == "Completed" ? "Результат подтверждён исходной квитанцией, действие не повторялось." :
                    "Действие прервано после начала изменения. Архив защищён от автоочистки. Проверьте исходный RequestId и оставшийся worktree; автоматического повтора нет.", token);
            }
        }
    }
    internal string OwnedPath(QueuedRemoval job, WorktreeArchive file)
    {
        var expected = Path.Combine(store.DataDirectory, "archives", job.ProjectId.ToString("N"), file.Id.ToString("N") + ".zip");
        if (file.Id == Guid.Empty || file.Path is null || !PluginGit.Same(expected, file.Path)) throw new IOException("Адрес не совпадает с собственным архивом плагина.");
        UnavailableWorktree.Plain(expected); return expected;
    }
    public async Task ProcessNext(CancellationToken stoppingToken)
    {
        await QueueFailedAttemptCleanup(stoppingToken);
        foreach (var job in store.Read())
        foreach (var file in job.Archive?.Archives ?? [])
        {
            var command = file.Commands?.FirstOrDefault(value => value.State == "Waiting");
            if (command is null) continue;
            if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) ||
                (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, stoppingToken)).Contains("git-worktrees")) continue;
            if (!await Change(job, file, command, (current, actual) => (current, actual with { State = "Running", Message = null }), stoppingToken)) continue;
            command = command with { State = "Running", Message = null };
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken); deadline.CancelAfter(TimeSpan.FromMinutes(30)); var token = deadline.Token;
                await Demand(job, token);
                using var lease = PluginGit.Lease(job.Common);
                using var replacement = await HoldCleanupReplacement(job, file, command, token);
                if (MutationJournal.Read(Journal(job), command.RequestId) is not null)
                    throw new InvalidOperationException("RequestId уже занят другой квитанцией. Действие с архивом не выполнялось; исходную квитанцию нельзя использовать как подтверждение восстановления.");
                var path = OwnedPath(job, file);
                var stamp = await ArchiveFileStamp.Read(path, token);
                if (command.DeleteCurrentVersion is { } selected)
                {
                    if (command.Action != "delete" || file.FileStamp is not null || selected != ArchiveAvailabilityReader.Version(stamp) ||
                        command.DeletionStamp is { } savedStamp && !savedStamp.Matches(stamp))
                        throw new IOException("Выбранный ZIP изменён или заменён. Удаление не выполнялось; перечитайте архив и подтвердите выбранный файл заново.");
                    if (command.DeletionStamp is null)
                    {
                        if (!await Change(job, file, command, (current, actual) => (current, actual with { DeletionStamp = stamp }), token)) return;
                        command = command with { DeletionStamp = stamp };
                    }
                }
                else if (file.FileStamp is null || !file.FileStamp.Matches(stamp)) throw new IOException("ZIP изменён или заменён. Верните исходный архив; действие не выполнялось.");
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                // Keep the validated incarnation open through restore; no replacement
                // or retention unlink is permitted by this owner in the shared lane.
                if (new FileInfo(path).Length != stamp.Length || File.GetCreationTimeUtc(path).Ticks != stamp.Created || File.GetLastWriteTimeUtc(path).Ticks != stamp.Modified)
                    throw new IOException("ZIP изменился перед открытием. Действие остановлено.");
                if (Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input, token)) != stamp.Hash)
                    throw new IOException("Открытый ZIP не совпадает с исходным отпечатком.");
                input.Position = 0;
                ArchiveRestorePlan? plan = command.Action == "restore" ? await PrepareRestore(job, file, input, token) : null;
                ArchiveBranchHistory? branchPlan = command.Action == "restore-branch" ? await PrepareBranchRestore(job, file, input, token) : null;
                await Demand(job, token);
                if (!await Change(job, file, command, (current, actual) => (current, actual with { MutationStarted = true }), token)) return;
                command = command with { MutationStarted = true };
                var receipt = await MutationJournal.Execute(Journal(job), command.RequestId, Payload(job, file, command), async ct =>
                    {
                        await Demand(job, ct);
                        if (command.Action == "restore") await Restore(job, file, command, input, plan!, ct);
                        else if (command.Action == "restore-branch") await RestoreBranch(job, command, input, branchPlan!, ct);
                        else
                        {
                            input.Dispose();
                            if (File.GetCreationTimeUtc(path).Ticks != stamp.Created || File.GetLastWriteTimeUtc(path).Ticks != stamp.Modified || new FileInfo(path).Length != stamp.Length)
                                throw new IOException("ZIP изменился перед удалением и сохранён.");
                            UnavailableWorktree.Plain(path); File.Delete(path);
                        }
                        return new JsonObject { ["archiveId"] = file.Id, ["directory"] = job.Request.Directory, ["action"] = command.Action };
                    }, token, WorktreeJson.Options);
                await Finish(job, file, command, receipt.State == "Completed" ? "Completed" : "Unknown",
                    receipt.State == "Completed" ? command.Action == "restore" ? "Worktree восстановлен по прежнему пути. Архив хранится до своей даты удаления." :
                        command.Action == "restore-branch" ? "Локальная ветка и её коммиты восстановлены без upstream. Рабочая папка не создавалась." :
                        command.CleanupAfterRemovalId is not null ? "Предыдущий неудачный архив удалён." : "Архив удалён." : receipt.Message, CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or OperationCanceledException or System.Text.Json.JsonException)
            {
                // A repository lease conflict is not failure or a new operation.
                if (!command.MutationStarted && error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal))
                    await Change(job, file, command, (current, actual) => (current, actual with { State = "Waiting", Message = error.Message }), CancellationToken.None);
                else await Finish(job, file, command, command.MutationStarted ? "Unknown" : "Failed", error.Message, CancellationToken.None);
            }
            return; // One heavy archive action per turn, then ordinary removal gets a turn.
        }
    }
}
