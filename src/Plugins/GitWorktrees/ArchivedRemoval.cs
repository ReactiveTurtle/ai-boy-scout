using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using System.Text.Json.Nodes;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record ArchivedRemovalProgress(IReadOnlyList<WorktreeArchive> Archives, string? ApprovedSnapshot = null,
    Guid? DecisionId = null, long? InboxId = null, string? DecisionKind = null, string? DecisionMessage = null,
    string? DeliveryError = null, string? Choice = null, Guid? MutationId = null, bool DeletionStarted = false,
    IReadOnlyList<Guid>? FailedAttemptsToDiscard = null, Guid? VerifiedReplacementId = null, bool? DeleteBranchOnCompletion = null,
    JsonObject? MutationPayload = null, bool LocalRetry = false, IReadOnlyList<Guid>? RetryCommands = null,
    IReadOnlyList<Guid>? PreviousMutations = null, long? InboxCancellationPending = null, string? InboxCleanupError = null,
    IReadOnlyList<RemovalDecisionHistory>? PreviousDecisions = null, bool LocalDecision = false);
public sealed record RemovalDecisionHistory(Guid DecisionId, long? InboxId, string? Kind, string? Message);
public sealed record ArchiveRemovalResult(string State, string? Message);
internal sealed record ArchiveDeleteResult(bool Removed, IReadOnlyList<string> Remaining, bool BranchDeleted = false);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record RemovalDecision(Guid RequestId, Guid DecisionId, string OptionId, bool CleanupFailedAttempts = false, bool? DeleteBranch = null);
public sealed record ResumeArchivedRemoval(Guid RequestId, bool CleanupFailedAttempts = false, bool? DeleteBranch = null);

public sealed partial class ArchivedRemoval(RemovalQueueStore store, ArchiveSettings settings, IPluginProjectContext projects, IServiceProvider services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    internal string Data(QueuedRemoval job) => PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N"));
    private QueuedRemoval Current(Guid id) => store.Read().SingleOrDefault(job => job.Request.RequestId == id) ?? throw new KeyNotFoundException();
    private async Task DemandCurrent(QueuedRemoval job, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) || (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees")) throw new InvalidOperationException("Плагин недоступен или выключен для этого проекта. Настройка не обходится; включите его явно перед продолжением либо отмените намерение.");
        var root = await projects.RepositoryAsync(job.ProjectId, token);
        if (!PluginGit.Same(root, job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common)) throw new InvalidOperationException("Репозиторий проекта изменился; прежнее согласие не относится к новому адресу.");
    }
    private Task Update(Guid id, Func<QueuedRemoval, QueuedRemoval> change, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(job => job.Request.RequestId == id); if (index < 0) throw new KeyNotFoundException();
        jobs[index] = change(jobs[index]); return true;
    }, token);
    private async Task<ArchiveRemovalResult> Pause(QueuedRemoval job, string kind, string message, CancellationToken token)
    {
        var local = !job.Request.ArchiveOnly && (kind == "partial" || kind == "repair" && job.Archive is { MutationId: null });
        await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with {
            PreviousDecisions = RememberDecision(current.Archive!), LocalRetry = local, LocalDecision = !job.Request.ArchiveOnly,
            DecisionId = Guid.NewGuid(), InboxId = null, DecisionKind = kind, DecisionMessage = message, DeliveryError = null, Choice = null, ApprovedSnapshot = null } }, token);
        return new(local ? "Deferred" : !job.Request.ArchiveOnly ? "AwaitingDecision" : "AwaitingDelivery", message);
    }
    private static IReadOnlyList<RemovalDecisionHistory>? RememberDecision(ArchivedRemovalProgress progress) => progress.DecisionId is not { } id ||
        progress.PreviousDecisions?.Any(item => item.DecisionId == id) == true ? progress.PreviousDecisions :
        [.. progress.PreviousDecisions ?? [], new(id, progress.InboxId, progress.DecisionKind, progress.DecisionMessage)];
    internal static bool BeforeDeletionRepair(QueuedRemoval job) => !job.Request.ArchiveOnly &&
        job.Archive is { MutationId: null, DecisionKind: "repair", Choice: null };
    internal static bool CanRetryPermanent(QueuedRemoval job) =>
        job.Archive is { } archive &&
        job.State is "AwaitingDecision" or "AwaitingDelivery" or "Deferred" &&
        (BeforeDeletionRepair(job) || job.Archive is { DeletionStarted: true, DecisionKind: "partial", MutationId: not null, Choice: null }) &&
        job.ProcessStops?.Any(ProcessStops.Pending) != true;

    private async Task<ArchiveRemovalResult> PausePermanentRetry(QueuedRemoval job, string message, CancellationToken token)
    {
        await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with {
            LocalRetry = true, DecisionKind = "partial", DecisionMessage = message, Choice = null, ApprovedSnapshot = null } }, token);
        return new("Deferred", message);
    }
    public async Task<QueuedRemoval> RetryPermanent(Guid projectId, Guid id, Guid commandId, CancellationToken token)
    {
        if (commandId == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
        var job = Current(id);
        if (job.ProjectId != projectId) throw new KeyNotFoundException();
        if (job.Archive?.RetryCommands?.Contains(commandId) == true) return job;
        if (!CanRetryPermanent(job)) throw new InvalidOperationException("Повтор доступен до начала удаления либо после подтверждённого частичного удаления, без ожидающей остановки процесса. Unknown сначала требует проверки.");
        if (job.Archive!.RetryCommands?.Count >= 100) throw new InvalidOperationException("Сохранено 100 повторов. Сначала сохраните/разберите историю, новый повтор не принят.");
        await DemandCurrent(job, token);
        await projects.DemandIdleAsync(projectId, job.Request.Directory, token);
        var beforeDeletion = BeforeDeletionRepair(job);
        var mutation = job.Archive.MutationId;
        if (beforeDeletion && MutationJournal.Read(Data(job), job.Request.RequestId) is not null)
            throw new InvalidOperationException("Найдена исходная квитанция мутации. Сначала проверьте её исход; повтор не принят.");
        if (!beforeDeletion)
        {
        var receipt = MutationJournal.Read(Data(job), mutation!.Value);
        if (job.Archive.MutationPayload is { } payload && receipt is not null)
            receipt = await MutationJournal.Execute(Data(job), mutation.Value, payload, _ => throw new InvalidOperationException("Исходная квитанция исчезла; прежнее удаление не повторяется."), token, WorktreeJson.Options);
        else if (DeleteBranchRequested(job)) throw new InvalidOperationException("Не подтверждены точные исходные аргументы удаления ветки; автоматического повтора нет.");
        if (receipt?.State != "Completed" || receipt.RequestId != mutation) throw new InvalidOperationException("Исход удаления не подтверждён. Повтор не поставлен в очередь.");
        var result = JsonSerializer.SerializeToElement(receipt.Result, Json);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("removed", out var removed) || removed.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !result.TryGetProperty("remaining", out var remaining) || remaining.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Квитанция не содержит подтверждённого результата удаления. Повтор не принят.");
        var outcome = result.Deserialize<ArchiveDeleteResult>(Json)!;
        if (outcome.Removed || outcome.BranchDeleted) throw new InvalidOperationException("Прежнее удаление уже завершено; повтор не требуется.");
        }
        var identity = Directory.Exists(job.Request.Directory)
            ? (await UnavailableWorktree.Guard(job.Repository, job.Common, job.Request, store.DataDirectory, token)).Identity
            : job.Request.Permanent ? (await MissingRegistration.Capture(job.Repository, job.Common, job.Request with { Permanent = false, CleanupMissing = true }, token)).Identity
                : throw new InvalidOperationException("Папка недоступна. Восстановите доступ или подтвердите отдельную очистку регистрации.");
        if (identity != job.Identity) throw new InvalidOperationException("Папка/регистрация пересозданы; прежнее согласие не разрешает их удаление.");
        return await store.Change(jobs =>
        {
            var index = jobs.FindIndex(item => item.ProjectId == projectId && item.Request.RequestId == id);
            if (index < 0) throw new KeyNotFoundException();
            var current = jobs[index];
            if (current.Archive?.RetryCommands?.Contains(commandId) == true) return current;
            if (!CanRetryPermanent(current) || current.Archive!.MutationId != mutation || current.Archive.DecisionId != job.Archive.DecisionId)
                throw new InvalidOperationException("Операция изменилась во время проверки. Повтор не принят.");
            return jobs[index] = current with { State = "Waiting", Message = "Повтор добавлен в очередь; перед удалением снова проверим адрес, Git и данные.", RecoverySnapshot = null,
                Archive = current.Archive with { LocalRetry = false, DecisionKind = null, Choice = null, ApprovedSnapshot = null, MutationId = null, MutationPayload = null,
                    RetryCommands = [.. current.Archive.RetryCommands ?? [], commandId], PreviousMutations = mutation is { } knownMutation ? [.. current.Archive.PreviousMutations ?? [], knownMutation] : current.Archive.PreviousMutations,
                    PreviousDecisions = RememberDecision(current.Archive),
                    LocalDecision = true } };
        }, token);
    }
    public async Task<ArchiveRemovalResult> Run(QueuedRemoval job, CancellationToken token)
    {
        if (job.Request.ArchiveOnly) return await RunBackup(job, token);
        ArchiveRemovalResult? result = null; var entered = false;
        try
        {
            await services.GetRequiredService<IPluginWorktreeMutations>().ExecuteAsync(
                new(job.ProjectId, job.Request.RequestId, job.Repository, job.Request.Directory), async ct =>
                { entered = true; result = await RunGuarded(job, ct); }, token);
            return result ?? throw new InvalidOperationException("Host не подтвердил выполнение callback удаления.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or OperationCanceledException)
        {
            if (entered) return new("Unknown", "Исход защищённой операции требует проверки по прежней квитанции; повтор не выполнялся. " + error.Message);
            if (error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal)) return new("Waiting", error.Message);
            return await Pause(Current(job.Request.RequestId), "repair", "Удаление не началось: " + error.Message, CancellationToken.None);
        }
    }

    private async Task<ArchiveRemovalResult> RunGuarded(QueuedRemoval job, CancellationToken token)
    {
        if (job.Request.Permanent) return await RunPermanent(job, token);
        var armed = false; var outerToken = token;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(30)); token = deadline.Token;
            await DemandCurrent(job, token);
            var root = await projects.RepositoryAsync(job.ProjectId, token);
            if (!PluginGit.Same(root, job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common)) throw new InvalidOperationException("Репозиторий проекта изменился; прежнее согласие не относится к новому адресу.");
            // Host mutation admission owns the repository lease and canonical owner guard.
            await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, token);
            var snapshot = await UnavailableWorktree.Capture(root, job.Common, job.Request, store.DataDirectory, token);
            if (snapshot.Identity != job.Identity) throw new InvalidOperationException("Папка или регистрация пересозданы; прежнее согласие не разрешает их удаление. Отмените запрос и выберите нужную копию заново.");
            if (job.RecoverySnapshot is not null && snapshot.Token != job.RecoverySnapshot)
                return await Pause(job, "repair", "Остатки изменились после согласия на продолжение. Удаление не выполнялось; проверьте новый состав и подтвердите повторную архивацию либо отмените.", token);
            job = Current(job.Request.RequestId); var progress = job.Archive!;
            var deleteBranch = DeleteBranchRequested(job);
            if (deleteBranch) await DemandBranchDeletion(job, true, token);
            var archive = progress.Archives.LastOrDefault();
            if (progress.ApprovedSnapshot is not null && snapshot.Token != progress.ApprovedSnapshot)
                return await Pause(job, "repair", "После предупреждения содержимое изменилось. Ответ не применён: повторите архивацию или отмените операцию.", token);
            if (archive is null || archive.SnapshotToken != snapshot.Token || !archive.Complete && progress.ApprovedSnapshot is null || deleteBranch && archive.History is null)
            {
                if (progress.Archives.Count >= 20) return await Pause(job, "repair", "Сохранено 20 попыток архивации. Архивы не удалены; отмените операцию и разберите их перед новым адресным запросом.", token);
                archive = await WorktreeArchives.Create(store, job, snapshot, settings.Read().ArchiveRetentionDays, token, deleteBranch);
                await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { Archives = [.. current.Archive!.Archives, archive] } }, token);
            }
            var verified = await WorktreeArchives.Verify(archive, snapshot, token);
            if (deleteBranch && (archive.History is not { } savedHistory || savedHistory.Head != job.Request.ExpectedHead || savedHistory.Branch != job.Request.ExpectedBranch)) verified = false;
            if (!verified && archive.Complete)
            {
                archive = archive with { Complete = false, Warnings = [.. archive.Warnings, "Повторная проверка ZIP не пройдена. Архив не подтверждён."] };
                await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { Archives = current.Archive!.Archives.Select(file => file.Id == archive.Id ? archive : file).ToArray() } }, token);
            }
            if (deleteBranch && (!archive.Complete || !verified))
                return await Pause(job, "repair", "Файлы и история ветки не сохранены в проверенном архиве. Удаление копии и ветки не выполнялось.", token);
            if ((!archive.Complete || !verified) && progress.ApprovedSnapshot is null)
                return await Pause(job, "incomplete", "Не все данные удалось сохранить в проверенном архиве. Удаление ещё не выполнялось. Разрешить потерю незаархивированных данных только этой копии?", token);
            await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, token);
            var latest = await UnavailableWorktree.Capture(root, job.Common, job.Request, store.DataDirectory, token);
            if (latest.Token != snapshot.Token || latest.Identity != job.Identity) return await Pause(job, "repair", "Копия изменилась во время архивации. Файлы не удалялись; повторите проверку и архивацию.", token);
            var mutationId = Guid.NewGuid();
            var payload = new JsonObject { ["request"] = WorktreeJson.Node(job.Request), ["snapshot"] = latest.Token, ["id"] = archive.Id, ["allowIncomplete"] = progress.ApprovedSnapshot is not null };
            if (progress.DeleteBranchOnCompletion is not null) payload["deleteBranch"] = deleteBranch;
            await DemandCurrent(job, token);
            await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { MutationId = mutationId, DeletionStarted = true,
                MutationPayload = deleteBranch || progress.DeleteBranchOnCompletion is not null ? payload : null,
                VerifiedReplacementId = current.Archive.VerifiedReplacementId ?? (current.Request.ArchiveWorktree && archive.Complete && verified && current.Archive.FailedAttemptsToDiscard?.Count > 0 ? archive.Id : null) } }, token);
            armed = true; // A lost response from this point is not permission to repeat deletion.
            var receipt = await MutationJournal.Execute(Data(job), mutationId, payload, async ct =>
            {
                await DemandCurrent(job, ct);
                await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, ct);
                if (deleteBranch) await DemandBranchDeletion(job, true, ct);
                var guard = await UnavailableWorktree.Guard(root, job.Common, job.Request, store.DataDirectory, ct);
                if (guard.Identity != job.Identity) throw new InvalidOperationException("Адрес изменился перед удалением.");
                return await DeleteRequestedBranch(job, await DeleteFiles(root, job.Request, latest, ct), ct);
            }, token, WorktreeJson.Options);
            if (receipt.State != "Completed") return new("Unknown", receipt.Message);
            var outcome = JsonSerializer.SerializeToElement(receipt.Result, Json).Deserialize<ArchiveDeleteResult>(Json)!;
            return outcome.Removed ? new("Completed", deleteBranch ? "Worktree заархивирован. Локальная ветка удалена; история сохранена в ZIP." : job.Request.ArchiveWorktree ? "Worktree заархивирован. Рабочая папка и регистрация Git удалены; ветка и история сохранены." : "Копия удалена. Ветка и история сохранены; архивы доступны в подробностях.") : await Pause(Current(job.Request.RequestId), "partial", "Удалено частично. Оставшиеся файлы не трогались повторно:\n" + string.Join("\n", outcome.Remaining), token);
        }
        catch (OperationCanceledException) when (outerToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        { return armed ? new("Unknown", "Истекло время удаления. Исход требуется проверить, автоматического повтора нет.") : await Pause(Current(job.Request.RequestId), "repair", "Истекло время проверки/архивации. Исходные файлы не удалялись; повторите после восстановления доступа либо отмените.", CancellationToken.None); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or KeyNotFoundException)
        {
            if (armed) return new("Unknown", "Исход удаления не подтверждён. Автоматического повтора нет: " + error.Message);
            if (error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal)) return new("Waiting", error.Message);
            return await Pause(Current(job.Request.RequestId), "repair", "Удаление не выполнялось. Исправьте причину и повторите проверку либо отложите/отмените: " + error.Message, CancellationToken.None);
        }
    }
    // Both paths use the same examined-entry deletion, never a recursive delete or
    // git --force. Permanent consent skips ZIP creation, not ownership/Git guards.
    private static async Task<ArchiveDeleteResult> DeleteFiles(string root, Remove request, UnavailableSnapshot snapshot, CancellationToken token)
    {
        var rootCreated = Directory.GetCreationTimeUtc(request.Directory).Ticks;
        var remaining = request.Permanent ? snapshot.Warnings.Take(100).ToList() : new List<string>();
        foreach (var entry in snapshot.Entries.Where(entry => entry.Name.StartsWith("files/", StringComparison.Ordinal)).OrderByDescending(entry => entry.Name.Count(c => c == '/')).ThenBy(entry => entry.Directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await RemovalFileRetry.Run(async () => {
                UnavailableWorktree.Plain(Path.GetDirectoryName(entry.Path)!);
                var attributes = File.GetAttributes(entry.Path);
                if (((attributes & FileAttributes.ReparsePoint) != 0) != entry.Link || ((attributes & FileAttributes.Directory) != 0) != entry.Directory || File.GetCreationTimeUtc(entry.Path).Ticks != entry.Created) throw new InvalidOperationException("Запись была заменена до удаления: " + entry.Name);
                if (entry.Link && entry.LinkTarget is not null && (entry.Directory ? (FileSystemInfo)new DirectoryInfo(entry.Path) : new FileInfo(entry.Path)).LinkTarget != entry.LinkTarget)
                    throw new InvalidOperationException("Адрес ссылки изменился до удаления: " + entry.Name);
                if (!entry.Link && !entry.Directory && entry.Hash is not null)
                {
                    await using var input = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
                    if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != entry.Hash) throw new InvalidOperationException("Файл изменился до удаления: " + entry.Name);
                }
                if (entry.Directory) Directory.Delete(entry.Path, false); else File.Delete(entry.Path);
                }, token);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { if (remaining.Count < 100) remaining.Add(entry.Name + ": " + error.Message); }
        }
        try { await RemovalFileRetry.Run(() => {
            UnavailableWorktree.Plain(request.Directory);
            if (Directory.GetCreationTimeUtc(request.Directory).Ticks != rootCreated) throw new InvalidOperationException("Корень worktree изменился до удаления.");
            Directory.Delete(request.Directory, false); return Task.CompletedTask;
        }, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { if (remaining.Count < 100) remaining.Add("Папка осталась: " + error.Message); }
        var removed = !Directory.Exists(request.Directory);
        if (removed) await RemoveRegistration(root, request, token);
        if (request.ExpectedBranch is not null && await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + request.ExpectedBranch], token) != request.ExpectedHead) throw new InvalidOperationException("Сохранность ветки не подтверждена.");
        return new(removed, remaining);
    }
    private static async Task RemoveRegistration(string root, Remove request, CancellationToken token)
    {
        MissingRegistration.DemandAbsent(request.Directory);
        await PluginGit.Required(root, ["worktree", "remove", "--", request.Directory], token);
        if ((await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token)).Split('\0').Any(field => field.StartsWith("worktree ") && PluginGit.Same(field[9..], request.Directory))) throw new InvalidOperationException("Удаление регистрации Git не подтверждено.");
    }
    private async Task<ArchiveRemovalResult> RunPermanent(QueuedRemoval job, CancellationToken outerToken)
    {
        var armed = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(outerToken); deadline.CancelAfter(TimeSpan.FromMinutes(30)); var token = deadline.Token;
            await DemandCurrent(job, token);
            // Same host-owned lease as normal/archive/missing execution; never reacquire it.
            if (DeleteBranchRequested(job)) await DemandBranchDeletion(job, true, token);
            await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, token);
            // DemandAbsent distinguishes a genuinely missing folder from inaccessible
            // storage. A failed Exists check alone never authorizes registration removal.
            var missing = !Directory.Exists(job.Request.Directory);
            UnavailableSnapshot? snapshot = null; MissingRegistrationSnapshot? absent = null;
            var inspectMissing = job.Request with { Permanent = false, CleanupMissing = true };
            if (missing) { MissingRegistration.DemandAbsent(job.Request.Directory); absent = await MissingRegistration.Capture(job.Repository, job.Common, inspectMissing, token); }
            else snapshot = await UnavailableWorktree.Capture(job.Repository, job.Common, job.Request, store.DataDirectory, token);
            if ((snapshot?.Identity ?? absent!.Identity) != job.Identity) throw new InvalidOperationException("Папка или регистрация пересозданы. Обновите список и подтвердите удаление выбранной копии заново.");
            if (job.RecoverySnapshot is not null && snapshot?.Token != job.RecoverySnapshot) throw new InvalidOperationException("Остатки изменились после проверки. Требуется новое подтверждение.");
            var mutationId = Guid.NewGuid();
            var payload = new JsonObject { ["request"] = WorktreeJson.Node(job.Request), ["snapshot"] = snapshot?.Token ?? absent!.Identity };
            await DemandCurrent(job, token);
            await Update(job.Request.RequestId, current => current with { Archive = current.Archive! with { MutationId = mutationId, DeletionStarted = true,
                MutationPayload = payload, LocalRetry = false } }, token);
            armed = true;
            var receipt = await MutationJournal.Execute(Data(job), mutationId, payload, async ct =>
            {
                await DemandCurrent(job, ct);
                await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, ct);
                if (DeleteBranchRequested(job)) await DemandBranchDeletion(job, true, ct);
                if (snapshot is not null)
                {
                    var latest = await UnavailableWorktree.Capture(job.Repository, job.Common, job.Request, store.DataDirectory, ct);
                    if (latest.Token != snapshot.Token || latest.Identity != job.Identity) throw new InvalidOperationException("Копия изменилась перед удалением.");
                    return await DeleteRequestedBranch(job, await DeleteFiles(job.Repository, job.Request, latest, ct), ct);
                }
                var latestMissing = await MissingRegistration.Capture(job.Repository, job.Common, inspectMissing, ct);
                if (latestMissing.Identity != absent!.Identity) throw new InvalidOperationException("Регистрация изменилась перед удалением.");
                await RemoveRegistration(job.Repository, job.Request, ct);
                if (job.Request.ExpectedBranch is not null && await PluginGit.Required(job.Repository, ["rev-parse", "--verify", "refs/heads/" + job.Request.ExpectedBranch], ct) != job.Request.ExpectedHead) throw new InvalidOperationException("Сохранность ветки не подтверждена.");
                return await DeleteRequestedBranch(job, new ArchiveDeleteResult(true, []), ct);
            }, token, WorktreeJson.Options);
            if (receipt.State != "Completed") return new("Unknown", receipt.Message);
            var outcome = JsonSerializer.SerializeToElement(receipt.Result, Json).Deserialize<ArchiveDeleteResult>(Json)!;
            return outcome.Removed ? new("Completed", DeleteBranchRequested(job) ? "Копия и локальная ветка удалены без архива." : "Копия удалена навсегда. Ветка и история сохранены.")
                : await PausePermanentRetry(Current(job.Request.RequestId), "Не удалось завершить удаление. Устраните указанную причину и нажмите «Повторить».\n" + string.Join("\n", outcome.Remaining), token);
        }
        catch (OperationCanceledException) when (outerToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or OperationCanceledException)
        {
            if (armed) return new("Unknown", "Результат удаления нужно проверить. Повтор автоматически не запускается: " + error.Message);
            if (error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal)) return new("Waiting", error.Message);
            return await Pause(Current(job.Request.RequestId), "repair", "Удаление не выполнялось. " + error.Message, CancellationToken.None);
        }
    }
    public async Task<ArchiveRemovalResult> Recover(QueuedRemoval job, CancellationToken token)
    {
        if (job.Request.ArchiveOnly) return await RecoverBackup(job, token);
        if (job.Archive!.LocalRetry) return new("Deferred", job.Archive.DecisionMessage);
        if (job.Archive!.DecisionKind is not null) return new(job.Archive.InboxId is null ? "AwaitingDelivery" : "AwaitingDecision", job.Archive.DecisionMessage);
        if (job.Archive.MutationId is not { } mutation) return new("Waiting", job.Request.Permanent ? "Проверка прервана до удаления; файлы не удалялись." : "Архивация прервана до удаления; исходные файлы не удалялись.");
        var receipt = MutationJournal.Read(Data(job), mutation);
        if (job.Archive.MutationPayload is { } payload && receipt is not null)
        {
            try { receipt = await MutationJournal.Execute(Data(job), mutation, payload,
                _ => throw new InvalidOperationException("Исходная квитанция исчезла; удаление не повторяется."), token, WorktreeJson.Options); }
            catch (Exception error) when (error is InvalidOperationException or IOException or JsonException)
            { return new("Unknown", "Исходная квитанция не подтверждает выбранное удаление ветки. Автоматического повтора нет: " + error.Message); }
        }
        else if (DeleteBranchRequested(job)) return new("Unknown", "Не сохранены точные аргументы удаления ветки; автоматического повтора нет.");
        if (receipt?.State != "Completed") return new("Unknown", "Прерывание после намерения удалить. Проверьте исходную квитанцию " + mutation + "; автоматического повтора нет.");
        var outcome = JsonSerializer.SerializeToElement(receipt.Result, Json).Deserialize<ArchiveDeleteResult>(Json)!;
        if (outcome.Removed && DeleteBranchRequested(job) && !outcome.BranchDeleted) return new("Unknown", "Квитанция не подтверждает удаление выбранной ветки. Автоматического повтора нет.");
        return outcome.Removed ? new("Completed", "Удаление подтверждено сохранённой квитанцией; оно не повторялось.") : job.Request.Permanent
            ? await PausePermanentRetry(job, "Результат прошлой попытки подтверждён: удалено не полностью. Можно повторить после устранения блокировки.\n" + string.Join("\n", outcome.Remaining), token)
            : await Pause(job, "partial", "Результат прошлой попытки — удалено не полностью:\n" + string.Join("\n", outcome.Remaining), token);
    }
    private static IReadOnlyList<InboxChoiceOption> Options(QueuedRemoval job) => [
        .. (job.Archive!.DecisionKind == "incomplete" && !job.Request.ArchiveWorktree ? new[] { new InboxChoiceOption("delete-rest", "Удалить без полного архива", "Незаархивированные данные этой копии будут безвозвратно потеряны. Цели ссылок и чужие репозитории не удаляются.") } : Array.Empty<InboxChoiceOption>()),
        new("retry", job.Request.Permanent ? "Удалить навсегда" : "Повторить после исправления", job.Request.Permanent ? job.Request.DeleteBranch
            ? "Заново проверить выбранную копию и удалить её файлы и локальную ветку без архива. Неслитые коммиты могут быть потеряны. Программы автоматически не останавливаются."
            : "Заново проверить выбранную копию и удалить все её локальные файлы без архива. Ветка и история сохраняются. Программы автоматически не останавливаются." : "Снова проверить доступ, регистрацию и содержимое, создать новый архив; не обходить ограничения и не менять права автоматически."),
        new("defer", "Отложить", job.Request.Permanent ? "Не выполнять удаление до явного возобновления." : "Сохранить намерение и архивы, не выполнять удаление и не спрашивать повторно до явного возобновления."),
        new("cancel", "Отменить удаление", job.Request.Permanent ? "Не продолжать удаление этой копии. Уже удалённые файлы автоматически не возвращаются." : "Не продолжать удаление этой копии. Уже сохранённые архивы останутся.")];
    private static string Address(QueuedRemoval job) => $"worktree-removal:{job.ProjectId:N}:{job.Request.RequestId:N}:{job.Archive!.DecisionId:N}";
    private static PublishChoiceRequest Draft(QueuedRemoval job) => new(Address(job), "TodoGraph · Удаление worktree требует решения",
        $"Проект: {job.ProjectId}\nРепозиторий: {job.Repository}\nКопия: {job.Request.Directory}\nВетка: {job.Request.ExpectedBranch ?? "Detached HEAD"}\n\n{job.Archive!.DecisionMessage}\n\n" +
        string.Join("\n", job.Archive.Archives.LastOrDefault()?.Warnings ?? []) + (job.Request.DeleteBranch
            ? job.Request.Permanent ? "\n\nВыбрано удаление локальной ветки без архива: неслитые коммиты могут быть потеряны."
                : "\n\nВыбрано удаление локальной ветки только после сохранения полной истории в проверенном ZIP."
            : "\n\nВыбор действует только на эту копию и текущий снимок. Ветка/общая история не удаляются.") + " Права и Git lock автоматически не меняются. Откройте проект → Очередь удаления для решения.", null, Options(job));
    public async Task Synchronize(CancellationToken token)
    {
        // Superseded legacy requests are cleanup, not a lifecycle dependency of
        // the already admitted retry. Their late replies never create another job.
        foreach (var saved in store.Read().Where(job => job.Request.ArchiveOnly && job.Archive?.InboxCancellationPending is not null).Take(1))
        {
            using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(token); cleanup.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await DemandCurrent(saved, cleanup.Token);
                var previous = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox недоступен для закрытия прежнего обращения.");
                await previous.CancelAsync(saved.Archive!.InboxCancellationPending!.Value, cleanup.Token);
                await Update(saved.Request.RequestId, current => current.Archive?.InboxCancellationPending == saved.Archive.InboxCancellationPending
                    ? current with { Archive = current.Archive with { InboxCancellationPending = null, InboxCleanupError = null } } : current, token);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException || error is OperationCanceledException && !token.IsCancellationRequested)
            { await Update(saved.Request.RequestId, current => current with { Archive = current.Archive! with { InboxCleanupError = "Прежнее обращение ещё не закрыто: " + error.Message } }, token); }
        }
        var jobs = store.Read().Where(job => job.Archive?.DecisionKind is not null && job.State is "AwaitingDecision" or "AwaitingDelivery" or "Canceled").ToArray();
        if (jobs.Length == 0) return;
        var inbox = services.GetService<IInboxChoiceRequests>();
        foreach (var saved in jobs)
        {
            var job = Current(saved.Request.RequestId); var progress = job.Archive!;
            if (progress.LocalRetry || !job.Request.ArchiveOnly) continue; // Legacy removal decisions are history, never new delivery or implicit destructive consent.
            // An explicit retry can supersede this legacy decision while AInbox
            // is awaited. Late delivery/reply/error must not change its new attempt.
            bool SameDecision(QueuedRemoval current) => current.Archive is { LocalRetry: false } archive &&
                archive.DecisionId == progress.DecisionId && archive.DecisionKind == progress.DecisionKind && archive.MutationId == progress.MutationId;
            if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) || (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees")) continue;
            try
            {
                if (inbox is null) throw new IOException("AInbox не подключён. Запрос не доставлен; восстановите штатное подключение и нажмите «Проверить доставку».");
                // Stable externalId/text/options make publication safe after loss of the response.
                var request = await inbox.PublishAsync(Draft(job), token);
                if (request.ExternalId != Address(job) || progress.InboxId is { } known && request.Id != known) throw new IOException("AInbox вернул другое адресное обращение.");
                if (job.State == "Canceled")
                {
                    if (request.Status is "pending" or "answered") await inbox.CancelAsync(request.Id, token);
                    await Update(job.Request.RequestId, current => current.State == "Canceled" && SameDecision(current)
                        ? current with { Archive = current.Archive! with { InboxId = request.Id, DecisionKind = null, DeliveryError = null } } : current, token); continue;
                }
                await Update(job.Request.RequestId, current => current.State is "AwaitingDecision" or "AwaitingDelivery" && SameDecision(current) ? current with { State = "AwaitingDecision", Archive = current.Archive! with { InboxId = request.Id, DeliveryError = null } } : current, token);
                job = Current(job.Request.RequestId); if (job.State != "AwaitingDecision" || !SameDecision(job)) continue;
                if (request.Status == "cancelled") { await Update(job.Request.RequestId, current => current.State == "AwaitingDecision" && SameDecision(current)
                    ? current with { State = "Canceled", Archive = current.Archive! with { DecisionKind = null } } : current, token); continue; }
                var choice = job.Archive!.Choice ?? request.Reply?.OptionId;
                if (choice is null || request.Status is not ("answered" or "applied")) continue;
                if (!Options(job).Any(option => option.Id == choice) || request.Reply?.OptionId != choice) throw new IOException("Адресный ответ не соответствует вариантам этого ожидания.");
                await Update(job.Request.RequestId, current => current.State == "AwaitingDecision" && SameDecision(current) ? current with { Archive = current.Archive! with { Choice = choice } } : current, token);
                await inbox.ResolveAsync(request.Id, choice, "applied", "Выбор сохранён владельцем workflow. Это не подтверждение удаления; перед продолжением будут перепроверены адрес и данные.", token);
                await Update(job.Request.RequestId, current => current.State != "AwaitingDecision" || !SameDecision(current) ? current : current with {
                    State = choice == "cancel" ? "Canceled" : choice == "defer" ? "Deferred" : "Waiting", RecoverySnapshot = choice == "retry" ? null : current.RecoverySnapshot,
                    Message = current.Request.Permanent && choice is "defer" or "cancel" ? (choice == "defer" ? "Удаление отложено." : "Дальнейшее удаление отменено.") + " Уже удалённые файлы автоматически не возвращаются." : choice == "defer" ? "Отложено пользователем. Архивы и намерение сохранены; уже удалённые файлы автоматически не возвращаются." : choice == "cancel" ? (current.Archive!.DeletionStarted ? "Дальнейшее удаление отменено. Уже удалённые файлы автоматически не возвращаются; архивы и остатки сохранены." : "Удаление отменено до удаления файлов. Архивы сохранены.") : "Адресный выбор принят; ожидается свежая проверка.",
                    Archive = current.Archive! with { DecisionKind = null, ApprovedSnapshot = choice == "delete-rest" ? current.Archive!.Archives.LastOrDefault()?.SnapshotToken : null, MutationId = choice is "cancel" or "defer" ? current.Archive!.MutationId : null, DeliveryError = null } }, token);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                await Update(job.Request.RequestId, current => current.State is "AwaitingDecision" or "AwaitingDelivery" or "Canceled" && SameDecision(current)
                    ? current with { State = current.State == "Canceled" ? "Canceled" : "AwaitingDelivery", Archive = current.Archive! with { DeliveryError = "Доставка/сверка решения не подтверждена: " + error.Message } } : current, token);
            }
        }
    }
    public async Task Reply(Guid projectId, Guid id, RemovalDecision request, CancellationToken token)
    {
        var job = Current(id);
        if (job.ProcessStops?.Any(ProcessStops.Pending) == true) throw new InvalidOperationException("Сначала завершите или отмените запрос остановки процесса. Удаление не продолжалось.");
        if (job.ProjectId != projectId) throw new KeyNotFoundException();
        if (request.RequestId == Guid.Empty || job.Archive is not { } progress || progress.DecisionId != request.DecisionId) throw new InvalidOperationException("Ожидание изменилось. Обновите очередь.");
        if (progress.LocalDecision && !job.Request.ArchiveOnly)
        {
            if (progress.Choice == request.OptionId && progress.DecisionKind is null) return;
            if (job.State != "AwaitingDecision" || progress.DecisionKind != "incomplete" || !Options(job).Any(option => option.Id == request.OptionId) || request.CleanupFailedAttempts || request.DeleteBranch is not null)
                throw new InvalidOperationException("Решение не относится к текущему локальному ожиданию.");
            await DemandCurrent(job, token);
            await Update(id, current => current.State == "AwaitingDecision" && current.Archive?.DecisionId == request.DecisionId ? current with {
                State = request.OptionId == "cancel" ? "Canceled" : request.OptionId == "defer" ? "Deferred" : "Waiting",
                Message = "Локальный выбор сохранён; перед выполнением снова проверим адрес и данные.",
                Archive = current.Archive with { Choice = request.OptionId, DecisionKind = null,
                    PreviousDecisions = RememberDecision(current.Archive),
                    ApprovedSnapshot = request.OptionId == "delete-rest" ? current.Archive.Archives.LastOrDefault()?.SnapshotToken : null } } : current, token);
            return;
        }
        if (!job.Request.ArchiveOnly) throw new InvalidOperationException("Прежнее обращение сохранено в истории. Используйте локальный повтор или проверку результата; ответ в AInbox не отправлялся.");
        if (progress.InboxId is null) throw new InvalidOperationException("Ожидание не доставлено. Обновите очередь.");
        if (progress.Choice == request.OptionId && progress.DecisionKind is null) return;
        if (!Options(job).Any(option => option.Id == request.OptionId)) throw new InvalidOperationException("Вариант не относится к этому ожиданию.");
        if (job.State != "AwaitingDecision") throw new InvalidOperationException("Решение пока недоступно; проверьте доставку исходного запроса.");
        if (request.DeleteBranch is not null)
        {
            if (request.OptionId != "retry" || !job.Request.ArchiveWorktree || progress.DeletionStarted || job.Request.ExpectedBranch is null)
                throw new InvalidOperationException("Выбор удаления ветки доступен только до начала архивного удаления именованной копии.");
            await Update(id, current => current.State == "AwaitingDecision" && current.Archive?.DecisionId == request.DecisionId
                ? current with { Archive = current.Archive with { DeleteBranchOnCompletion = request.DeleteBranch } } : current, token);
        }
        if (request.CleanupFailedAttempts)
        {
            if (request.OptionId != "retry" || !job.Request.ArchiveWorktree || progress.DeletionStarted) throw new InvalidOperationException("Очистка неудачных попыток относится только к продолжению архивирования до удаления файлов.");
            await Update(id, current => current.State == "AwaitingDecision" && current.Archive?.DecisionId == request.DecisionId
                ? current with { Archive = current.Archive with { FailedAttemptsToDiscard = FailedAttempts(current.Archive) } } : current, token);
        }
        var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new InvalidOperationException("AInbox не подключён; ответ не отправлен.");
        var response = await inbox.ReplyAsync(progress.InboxId.Value, request.OptionId, token);
        if (response.Id != progress.InboxId || response.ExternalId != Address(job) || response.Reply?.OptionId != request.OptionId) throw new IOException("AInbox не подтвердил адресный выбор. Новый запрос не создавайте.");
    }
    internal static IReadOnlyList<Guid> FailedAttempts(ArchivedRemovalProgress progress) => (progress.FailedAttemptsToDiscard ?? [])
        .Concat(progress.Archives.Where(file => !file.Complete && file.RestoredAt is null).Select(file => file.Id)).Distinct().ToArray();
    public Task Resume(Guid projectId, Guid id, CancellationToken token, bool cleanupFailedAttempts = false, bool? deleteBranch = null) => Update(id, job =>
    {
        if (job.ProjectId != projectId) throw new KeyNotFoundException();
        if (job.State == "Waiting") return job;
        if (job.State != "Deferred" || job.Archive is null) throw new InvalidOperationException("Возобновить можно только явно отложенное удаление.");
        if (job.Archive.LocalRetry) throw new InvalidOperationException("Для известного частичного удаления используйте «Повторить»: исходная квитанция будет проверена до приёма.");
        if (cleanupFailedAttempts && (!job.Request.ArchiveWorktree || job.Archive.DeletionStarted)) throw new InvalidOperationException("Очистка неудачных попыток не относится к этой операции.");
        if (deleteBranch is not null && (!job.Request.ArchiveWorktree || job.Archive.DeletionStarted || job.Request.ExpectedBranch is null)) throw new InvalidOperationException("Выбор удаления ветки недоступен для этой операции.");
        return job with { State = "Waiting", Message = "Возобновлено пользователем; данные будут проверены заново.", Archive = job.Archive with { MutationId = null, ApprovedSnapshot = null,
            FailedAttemptsToDiscard = cleanupFailedAttempts ? FailedAttempts(job.Archive) : job.Archive.FailedAttemptsToDiscard,
            DeleteBranchOnCompletion = deleteBranch ?? job.Archive.DeleteBranchOnCompletion } };
    }, token);
}
