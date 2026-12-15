using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record RemovalRecoveryProgress(Guid DecisionId, string State, string Message, Remove? Next = null,
    string? Identity = null, string? Snapshot = null, long? InboxId = null, string? DeliveryError = null,
    string? Choice = null, Guid? ContinuedBy = null, bool ResolutionPending = false, string? ContentSnapshot = null, bool CancellationPending = false,
    bool? DeleteBranchOnContinuation = null, int ChoiceVersion = 0, string? PermanentSnapshot = null,
    IReadOnlyList<RecoveryArchiveChoice>? DiscardArchives = null, int UpgradeVersion = 0);
public sealed record RecoveryArchiveChoice(Guid Id, string? CurrentVersion = null);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CancelRecovery(Guid RequestId, Guid DecisionId);

// Read-only reconciliation is not replay and is not a human's manual acknowledgement.
// The old request/receipt remain immutable; consent creates one linked new intent.
public sealed class RemovalRecovery(RemovalQueueStore store, IPluginProjectContext projects, IServiceProvider services)
{
    internal static bool CanDeleteBranch(QueuedRemoval job) => job.Request.ExpectedBranch is not null && job.Recovery is { ContentSnapshot: not null, Next: { CleanupMissing: false } next } &&
        (next.Permanent || next.ArchiveOnly || next.ArchiveWorktree || job.Request.ArchiveWorktree && next.ArchiveUnavailable);
    internal static bool CanDeletePermanently(QueuedRemoval job) => job.Recovery is { ChoiceVersion: >= 1, PermanentSnapshot: not null, Next.CleanupMissing: false };
    internal static bool CanArchiveOnly(QueuedRemoval job) => job.Recovery is { ChoiceVersion: 2, ContentSnapshot: not null, Next.CleanupMissing: false };
    private sealed record Inspection(string Mode, string Message, string? Identity = null, string? Snapshot = null, string? ContentSnapshot = null,
        string? PermanentSnapshot = null, IReadOnlyList<RecoveryArchiveChoice>? DiscardArchives = null);
    private QueuedRemoval Current(Guid projectId, Guid id) => store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == id) ?? throw new KeyNotFoundException();
    private Task<bool> Change(QueuedRemoval job, Func<QueuedRemoval, QueuedRemoval> change, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(value => value.ProjectId == job.ProjectId && value.Request.RequestId == job.Request.RequestId);
        if (index < 0) throw new KeyNotFoundException();
        // A delayed check/HTTP reply cannot overwrite a newer assessment/continuation.
        if (jobs[index].State != job.State || jobs[index].Recovery?.DecisionId != job.Recovery?.DecisionId || jobs[index].Recovery?.State != job.Recovery?.State) return false;
        jobs[index] = change(jobs[index]); return true;
    }, token);
    private async Task DemandEnabled(QueuedRemoval job, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) ||
            (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees"))
            throw new InvalidOperationException("Плагин выключен или недоступен для проекта. Продолжение сохранено, включите его явно.");
    }
    public Task Check(Guid projectId, Guid id, Guid checkId, CancellationToken token, int choiceVersion = 2) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(job => job.ProjectId == projectId && job.Request.RequestId == id);
        if (index < 0) throw new KeyNotFoundException();
        var job = jobs[index];
        if (checkId == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
        if (job.RecoveryChecks?.Contains(checkId) == true || job.State is "Continued" or "Reconciled") return true;
        if (job.State != "Unknown") throw new InvalidOperationException("Проверка доступна только для прежнего неизвестного удаления.");
        if (job.Recovery?.CancellationPending == true) throw new InvalidOperationException("Завершается отмена прежнего обращения AInbox. Новая проверка не начата; дождитесь подтверждения отмены.");
        if (job.RecoveryChecks?.Count >= 100) throw new InvalidOperationException("Сохранено 100 проверок этой операции. Сохраните историю перед новой проверкой; ничего не удалялось.");
        jobs[index] = job with { RecoveryChecks = [.. job.RecoveryChecks ?? [], checkId], Recovery = job.Recovery is { State: "Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "PreparingPermanent" } ? job.Recovery : NewAssessment("Проверяем оставшиеся файлы. Удаление не запускается.", choiceVersion) }; return true;
    }, token);
    private static RemovalRecoveryProgress NewAssessment(string message, int version = 2) => new(Guid.NewGuid(), "Checking", message, ChoiceVersion: version);
    public Task PreparePermanent(Guid projectId, Guid id, CancelRecovery request, CancellationToken token) => PrepareChoices(projectId, id, request, token, 1);
    public async Task PrepareChoices(Guid projectId, Guid id, CancelRecovery request, CancellationToken token, int version = 2)
    {
        var job = Current(projectId, id); await DemandEnabled(job, token);
        if (request.RequestId == Guid.Empty || job.State != "Unknown" || job.Recovery?.DecisionId != request.DecisionId)
            throw new InvalidOperationException("Проверка изменилась. Перечитайте состояние; удаление не запускалось.");
        if (job.Recovery.ChoiceVersion >= version && CanDeletePermanently(job) || job.Recovery.State == "PreparingPermanent") return;
        if (job.Recovery.State != "AwaitingDecision" || job.Recovery.Next is null || job.Recovery.ContentSnapshot is null)
            throw new InvalidOperationException("Сначала нужна подтверждённая проверка оставшихся файлов.");
        if (!await Change(job, current => current with { Recovery = current.Recovery! with { State = "PreparingPermanent", DeliveryError = null, UpgradeVersion = version } }, token))
            throw new InvalidOperationException("Состояние изменилось. Подготовка не начата.");
    }
    public Task Cancel(Guid projectId, Guid id, CancelRecovery request, CancellationToken token)
    {
        var job = Current(projectId, id);
        if (request.RequestId == Guid.Empty || job.Recovery?.DecisionId != request.DecisionId) throw new InvalidOperationException("Проверка изменилась. Обновите состояние перед отменой.");
        if (job.State != "Unknown" || job.Recovery is null) throw new InvalidOperationException("Продолжение уже создано или проверка не начиналась. Перечитайте состояние удаления.");
        if (job.Recovery.State == "Canceled") return Task.CompletedTask;
        return Change(job, current => current with { Recovery = current.Recovery! with { State = "Canceled", CancellationPending = current.Recovery!.State != "Checking", DeliveryError = null } }, token);
    }
    private async Task<Inspection> Inspect(QueuedRemoval job, CancellationToken token)
    {
        await DemandEnabled(job, token);
        var root = await projects.RepositoryAsync(job.ProjectId, token);
        if (!PluginGit.Same(root, job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common))
            throw new InvalidOperationException("Репозиторий проекта изменился. Прежняя операция не относится к новому адресу.");
        await projects.DemandIdleAsync(job.ProjectId, job.Request.Directory, token);
        var data = PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N"));
        PluginReceipt? receipt;
        try { receipt = MutationJournal.Read(data, job.Archive?.MutationId ?? job.Request.RequestId); }
        catch (JsonException error) { throw new IOException("Прежняя квитанция повреждена. Восстановите её из сохранённой копии; неизвестное удаление не повторяется.", error); }
        var receiptToken = PluginGit.Digest(JsonSerializer.Serialize(receipt, WorktreeJson.General)); // A changed receipt invalidates stale approval too.
        var directory = PluginGit.Address(job.Request.Directory); UnavailableWorktree.Plain(directory);
        UnavailableWorktree.DemandLocation(directory, root, job.Common, store.DataDirectory);
        if (job.Request.ExpectedHead is not { Length: > 0 } head) throw new InvalidOperationException("Прежний HEAD неизвестен. Выберите текущую копию заново после проверки регистрации.");
        if (job.Request.ExpectedBranch is { } branch)
        {
            if (await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + branch], token) != head)
                throw new InvalidOperationException("Ветка изменилась или отсутствует. Сначала сохраните её историю и выберите актуальную копию; старое согласие не применяется.");
        }
        else if (string.IsNullOrWhiteSpace(await PluginGit.Required(root, ["for-each-ref", "--contains=" + head, "--format=%(refname)", "refs/heads/"], token)))
            throw new InvalidOperationException("Прежний detached HEAD не подтверждён в локальной ветке. Сначала сохраните историю.");
        var fields = (await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token)).Split('\0');
        var registered = fields.Any(field => field.StartsWith("worktree ", StringComparison.Ordinal) && PluginGit.Same(field[9..], directory));
        bool exists;
        try
        {
            var attributes = File.GetAttributes(directory);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory) throw new InvalidOperationException("Адрес заменён файлом или ссылкой. Цели ссылок и чужие объекты не удаляются.");
            exists = true;
        }
        catch (FileNotFoundException) { MissingRegistration.DemandAbsent(directory); exists = false; }
        catch (DirectoryNotFoundException) { MissingRegistration.DemandAbsent(directory); exists = false; }
        if (!exists && !registered) return new("Absent", "Проверено: папка и регистрация отсутствуют, ветка и прежний HEAD сохранены. Повторное удаление не выполнялось; прежняя квитанция сохранена.");
        if (!registered) throw new InvalidOperationException("Папка осталась, но её Git-регистрация отсутствует. Восстановите регистрацию выбранной копии; произвольная папка не удаляется.");
        var archiveOnly = job.Recovery?.ChoiceVersion >= 2;
        var request = new Remove(Guid.Empty, directory, head, job.Request.ExpectedBranch, CleanupMissing: !exists,
            ArchiveUnavailable: exists && !archiveOnly && !job.Request.Permanent && !job.Request.ArchiveWorktree,
            ArchiveWorktree: exists && !archiveOnly && !job.Request.Permanent && job.Request.ArchiveWorktree,
            Permanent: exists && !archiveOnly && job.Request.Permanent, ArchiveOnly: exists && archiveOnly);
        if (!exists)
        {
            var snapshot = await MissingRegistration.Capture(root, job.Common, request, token);
            return new("Registration", job.Request.Permanent ? "Папка отсутствует. Можно завершить удаление её регистрации; ветка и история сохранятся." : "Папка достоверно отсутствует, регистрация Git осталась. Можно сохранить метаданные в архив и убрать только эту регистрацию. Ранее удалённые файлы не восстановятся.", snapshot.Identity, PluginGit.Digest(snapshot.Identity + receiptToken));
        }
        var remaining = await UnavailableWorktree.Capture(root, job.Common, request, store.DataDirectory, token);
        string? permanentSnapshot = null; List<RecoveryArchiveChoice>? discard = null;
        if (job.Recovery?.ChoiceVersion >= 1)
        {
            permanentSnapshot = request.Permanent ? remaining.Token : (await UnavailableWorktree.Capture(root, job.Common,
                request with { ArchiveOnly = false, ArchiveWorktree = false, ArchiveUnavailable = false, Permanent = true }, store.DataDirectory, token)).Token;
            discard = [];
            var commands = new ArchiveCommands(store, projects, services, TimeProvider.System);
            foreach (var file in job.Archive?.Archives ?? [])
            {
                if (file.Path is null || !archiveOnly && (file.RestoredAt is not null || file.BranchRestoredAt is not null) || file.Cleanup?.State is "Deleted" or "Missing") continue;
                if (ArchiveCommands.HasPending(job, file.Id) || file.Cleanup?.CancellationPending == true || file.Cleanup?.State is "Deleting" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision")
                    throw new InvalidOperationException("Сначала завершите действие с ZIP в очереди архивов; файлы и архивы сохранены.");
                var path = commands.OwnedPath(job, file);
                try { _ = File.GetAttributes(path); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                var info = new FileInfo(path);
                discard.Add(new(file.Id, file.FileStamp is null ? ArchiveAvailabilityReader.Version(info.Length, info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks) : null));
            }
        }
        return new("Files", archiveOnly ? "Сохраним оставшиеся файлы и изменения в новом ZIP. Worktree и ветка останутся на месте. Прежние ZIP заменятся только после проверки нового. Ранее удалённые файлы не восстановятся." : job.Request.Permanent ? "В папке остались файлы. Можно подтвердить их удаление навсегда без архива. Прежняя операция не повторяется." : "Сохраним оставшиеся файлы в ZIP и удалим рабочую копию. Ранее удалённые файлы в новый архив не попадут. Перед выполнением проверим, что состав не изменился.",
            remaining.Identity, PluginGit.Digest(remaining.Token + receiptToken), remaining.Token, permanentSnapshot, discard);
    }
    private static string Address(QueuedRemoval job) => $"worktree-removal-recovery:{job.ProjectId:N}:{job.Request.RequestId:N}:{job.Recovery!.DecisionId:N}";
    private static IReadOnlyList<InboxChoiceOption> Options(QueuedRemoval job) => [
        .. (job.Recovery!.Next is null || job.Recovery.ChoiceVersion >= 2 ? Array.Empty<InboxChoiceOption>() : new[] { new InboxChoiceOption("continue", job.Request.Permanent ? "Удалить навсегда" : job.Recovery.Next.CleanupMissing ? "Архивировать метаданные и убрать регистрацию" : "Архивировать остатки и продолжить", job.Request.Permanent ? "Удаление выбранных остатков без архива. Ветка и история сохранятся." : "Новое адресное удаление только проверенного текущего снимка. Неполный архив требует отдельного решения. Уже удалённое не восстанавливается.") }),
        .. (CanArchiveOnly(job) ? new[] { new InboxChoiceOption("archive", "Архивировать без удаления worktree", "Сохранить текущие файлы и изменения в ZIP, не удаляя worktree или ветку. Выбранные прежние ZIP удалятся только после проверки нового.") } : Array.Empty<InboxChoiceOption>()),
        .. (CanDeletePermanently(job) ? new[] { job.Recovery.ChoiceVersion >= 2
            ? new InboxChoiceOption("permanent", "Удалить worktree", "Удалить оставшиеся файлы и регистрацию worktree. Существующие архивы сохраняются. Локальная ветка сохраняется, если отдельно не выбрано её удаление в TodoGraph.")
            : new InboxChoiceOption("permanent", "Удалить без архива и удалить прежние ZIP", "Безвозвратно удалить проверенные оставшиеся файлы, затем только выбранные ZIP этой операции. При ошибке или неизвестном исходе ZIP сохраняются. Локальная ветка сохраняется, если отдельно не выбрано её удаление в TodoGraph.") } : Array.Empty<InboxChoiceOption>()),
        new("recheck", "Проверить заново", "Снова проверить квитанцию, Git и доступ после исправления причины; пока ничего не удалять."),
        new("defer", "Отложить", "Сохранить контекст и не повторять вопрос до явного возобновления."),
        new("cancel", "Не продолжать удаление", "Оставить остатки и архивы. Прежний неизвестный исход не объявляется успешным.")];
    private static PublishChoiceRequest Draft(QueuedRemoval job) => new(Address(job), "TodoGraph · Продолжение прерванного удаления",
        $"Проект: {job.ProjectId}\nРепозиторий: {job.Repository}\nКопия: {job.Request.Directory}\nВетка: {job.Request.ExpectedBranch ?? "Detached HEAD"}\nПрежняя операция: {job.Request.RequestId}\n\n{job.Recovery!.Message}\n\n" +
        (job.Recovery.ChoiceVersion == 0 ? "Прежняя mutation не повторяется. Новое согласие относится только к проверенному текущему снимку. Ветка/история и прежние архивы сохраняются; ACL/Git lock не обходятся. Решение доступно в исходном меню удаления и очереди TodoGraph." : job.Recovery.ChoiceVersion == 1
            ? $"Прежняя команда не повторяется. Продолжение архивирования сохраняет прежние ZIP. Удаление без архива после успеха удалит выбранные ZIP этой операции: {string.Join(", ", job.Recovery.DiscardArchives?.Select(file => file.Id) ?? [])}. Ветка сохраняется, если её удаление не выбрано отдельно в TodoGraph. Ограничения доступа и Git lock не обходятся."
            : $"Архивирование не удаляет worktree или ветку. После проверки нового ZIP заменятся только выбранные прежние архивы: {string.Join(", ", job.Recovery.DiscardArchives?.Select(file => file.Id) ?? [])}. Удаление worktree сохраняет ZIP. Удаление ветки — отдельный выбор только при удалении worktree. Старые команды не повторяются, права и Git lock не обходятся."), null, Options(job));
    public async Task Reply(Guid projectId, Guid id, RemovalDecision request, CancellationToken token)
    {
        var job = Current(projectId, id); var recovery = job.Recovery;
        if (request.RequestId == Guid.Empty || recovery is null || recovery.DecisionId != request.DecisionId) throw new InvalidOperationException("Проверка изменилась. Перечитайте состояние удаления.");
        if (recovery.Choice == request.OptionId && recovery.State is "Continued" or "Deferred" or "Canceled" or "ApplyingDecision")
        {
            if (request.DeleteBranch is { } selected && selected != (recovery.DeleteBranchOnContinuation ?? false)) throw new InvalidOperationException("Выбор удаления ветки уже принят для этого продолжения. Он не меняется задним числом.");
            return;
        }
        if (job.State != "Unknown" || recovery.State != "AwaitingDecision" || recovery.InboxId is null || !Options(job).Any(option => option.Id == request.OptionId)) throw new InvalidOperationException("Адресное решение ещё не доставлено или уже изменилось.");
        await DemandEnabled(job, token);
        if (request.DeleteBranch is not null)
        {
            if (request.OptionId is not ("continue" or "permanent") || !CanDeleteBranch(job)) throw new InvalidOperationException("Выбор удаления ветки доступен только для подтверждённого продолжения удаления файлов именованного worktree.");
            // Owner-local execution choice belongs to this addressed decision, not to
            // the immutable old Unknown request or its mutation receipt.
            if (!await Change(job, current => current with { Recovery = current.Recovery! with { DeleteBranchOnContinuation = request.DeleteBranch } }, token))
                throw new InvalidOperationException("Проверка изменилась. Выбор ветки не применён; перечитайте состояние.");
        }
        var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new InvalidOperationException("AInbox не подключён; решение не отправлено.");
        var reply = await inbox.ReplyAsync(recovery.InboxId.Value, request.OptionId, token);
        if (reply.Id != recovery.InboxId || reply.ExternalId != Address(job) || reply.Reply?.OptionId != request.OptionId) throw new IOException("AInbox не подтвердил адресный ответ. Новый запрос не создавайте.");
        await Change(job, current => current with { Recovery = current.Recovery! with { State = "ApplyingDecision", Choice = request.OptionId } }, token);
    }
    public async Task Synchronize(CancellationToken token)
    {
        foreach (var saved in store.Read().Where(job => job.Recovery is { ResolutionPending: true } or { CancellationPending: true } || job.State == "Unknown" && job.Recovery is { State: "Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "PreparingPermanent" }))
        {
            var job = Current(saved.ProjectId, saved.Request.RequestId);
            if (job.Recovery is not ({ ResolutionPending: true } or { CancellationPending: true }) && (job.State != "Unknown" || job.Recovery?.State is not ("Checking" or "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "PreparingPermanent"))) continue;
            if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId)) continue;
            try { if ((await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees")) continue; }
            catch (KeyNotFoundException) { continue; }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(30));
            var ct = deadline.Token;
            try
            {
                if (job.Recovery!.State == "Checking")
                {
                    Inspection inspection;
                    try { using var lease = PluginGit.Lease(job.Common); inspection = await Inspect(job, ct); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
                    { inspection = new("Repair", "Проверка не подтверждена. Удаление не выполнялось. " + error.Message); }
                    await Change(job, current => current with { State = inspection.Mode == "Absent" ? "Reconciled" : "Unknown", Recovery = current.Recovery! with {
                        State = inspection.Mode == "Absent" ? "Resolved" : "AwaitingDelivery", Message = inspection.Message, Identity = inspection.Identity, Snapshot = inspection.Snapshot, ContentSnapshot = inspection.ContentSnapshot,
                        PermanentSnapshot = inspection.PermanentSnapshot, DiscardArchives = inspection.DiscardArchives,
                         Next = inspection.Mode is "Files" or "Registration" ? new(Guid.NewGuid(), PluginGit.Address(job.Request.Directory), job.Request.ExpectedHead, job.Request.ExpectedBranch,
                             CleanupMissing: !job.Request.Permanent && inspection.Mode == "Registration",
                              ArchiveUnavailable: current.Recovery!.ChoiceVersion < 2 && !job.Request.Permanent && !job.Request.ArchiveWorktree && inspection.Mode == "Files",
                              ArchiveWorktree: current.Recovery!.ChoiceVersion < 2 && !job.Request.Permanent && job.Request.ArchiveWorktree && inspection.Mode == "Files",
                              Permanent: current.Recovery!.ChoiceVersion < 2 && job.Request.Permanent,
                              ArchiveOnly: current.Recovery!.ChoiceVersion >= 2 && inspection.Mode == "Files") : null } }, ct);
                    job = Current(job.ProjectId, job.Request.RequestId);
                    if (job.State != "Unknown" || job.Recovery?.State is not ("AwaitingDelivery" or "AwaitingDecision")) continue;
                }
                var recovery = job.Recovery!;
                var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён. Проверка сохранена; восстановите штатное подключение для решения.");
                var addressed = await inbox.PublishAsync(Draft(job), ct);
                if (addressed.ExternalId != Address(job) || recovery.InboxId is { } known && known != addressed.Id) throw new IOException("AInbox вернул другое адресное обращение.");
                if (recovery.State == "PreparingPermanent")
                {
                    if (addressed.Status is "pending" or "answered") await inbox.CancelAsync(addressed.Id, ct);
                    else if (addressed.Status != "cancelled") throw new IOException("Прежнее решение уже применено. Перечитайте исходную операцию; новый вариант не подготовлен.");
                    await Change(job, current => current with { Recovery = NewAssessment("Проверяем остатки и ZIP. Удаление не запускается.", recovery.UpgradeVersion == 0 ? 1 : recovery.UpgradeVersion) }, ct);
                    continue;
                }
                if (recovery.CancellationPending)
                {
                    if (addressed.Status is "pending" or "answered") await inbox.CancelAsync(addressed.Id, ct);
                    await Change(job, current => current with { Recovery = current.Recovery! with { CancellationPending = false, InboxId = addressed.Id, DeliveryError = null } }, ct); continue;
                }
                if (recovery.ResolutionPending)
                {
                    await inbox.ResolveAsync(addressed.Id, recovery.Choice!, "applied", recovery.Message, ct);
                    await Change(job, current => current with { Recovery = current.Recovery! with { ResolutionPending = false, DeliveryError = null } }, ct); continue;
                }
                await Change(job, current => current with { Recovery = current.Recovery! with { State = addressed.Reply is null ? "AwaitingDecision" : "ApplyingDecision", InboxId = addressed.Id, DeliveryError = null } }, ct);
                job = Current(job.ProjectId, job.Request.RequestId); recovery = job.Recovery!;
                if (job.State != "Unknown" || recovery.State is not ("AwaitingDecision" or "ApplyingDecision")) continue;
                if (addressed.Status == "cancelled")
                { await Change(job, current => current with { Recovery = current.Recovery! with { State = "Canceled", DeliveryError = null } }, ct); continue; }
                if (addressed.Status == "rejected")
                { await Change(job, current => current with { Recovery = NewAssessment("Прежнее согласие не применено. Проверяем изменённое состояние заново.") }, ct); continue; }
                var choice = addressed.Reply?.OptionId;
                if (choice is null || addressed.Status is not ("answered" or "applied")) continue;
                if (!Options(job).Any(option => option.Id == choice)) throw new IOException("Ответ не относится к текущей проверке.");
                if (choice is "continue" or "permanent" or "archive")
                {
                      var next = recovery.Next ?? throw new InvalidOperationException("Для текущей проверки продолжение не разрешено.");
                      if (choice == "archive") next = next with { ArchiveUnavailable = false, ArchiveWorktree = false, ArchiveOnly = true, Permanent = false, CleanupMissing = false,
                          DeleteBranch = false, ReplaceArchives = recovery.DiscardArchives?.Select(file => new BackupArchiveReference(job.Request.RequestId, file.Id, file.CurrentVersion)).ToArray() };
                      if (choice == "permanent") next = next with { ArchiveUnavailable = false, ArchiveWorktree = false, ArchiveOnly = false, ReplaceArchives = null, CleanupMissing = false,
                          Permanent = true, Replaces = recovery.ChoiceVersion == 1 ? job.Request.RequestId : null, CleanupFailedAttempts = recovery.ChoiceVersion == 1 };
                     // A legacy assessment may predate ArchiveWorktree. Fresh Inspect
                     // below must still match its addressed snapshot; changed link
                     // semantics require a new assessment, never silently wider consent.
                     if (choice == "continue" && job.Request.ArchiveWorktree && next.ArchiveUnavailable) next = next with { ArchiveUnavailable = false, ArchiveWorktree = true };
                     if (choice != "archive" && recovery.DeleteBranchOnContinuation is { } selected)
                     {
                         if (!CanDeleteBranch(job)) throw new InvalidOperationException("Удаление ветки больше не относится к этому продолжению. Проверьте состояние заново.");
                         next = next with { DeleteBranch = selected };
                     }
                    using var lease = PluginGit.Lease(job.Common);
                    Inspection fresh;
                    try { fresh = await Inspect(job, ct); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
                    { fresh = new("Repair", "Перед продолжением проверка перестала подтверждаться: " + error.Message); }
                    if (fresh.Snapshot != recovery.Snapshot || fresh.Identity != recovery.Identity || fresh.Mode != (next.CleanupMissing || job.Request.Permanent && recovery.ContentSnapshot is null ? "Registration" : "Files") ||
                        choice is "permanent" or "archive" && (fresh.PermanentSnapshot != recovery.PermanentSnapshot || !(fresh.DiscardArchives ?? []).SequenceEqual(recovery.DiscardArchives ?? [])))
                    {
                        await inbox.ResolveAsync(addressed.Id, choice, "rejected", "Состояние изменилось после проверки; прежнее согласие не применено. Проверьте снова.", ct);
                        await Change(job, current => current with { Recovery = NewAssessment("Состояние изменилось. Проверяем заново; файлы не удалялись.") }, ct); continue;
                    }
                    await DemandEnabled(job, ct);
                    await store.Change(jobs =>
                    {
                        var index = jobs.FindIndex(value => value.ProjectId == job.ProjectId && value.Request.RequestId == job.Request.RequestId);
                        if (index < 0 || jobs[index].State != "Unknown" || jobs[index].Recovery?.DecisionId != recovery.DecisionId || jobs[index].Recovery?.State != "ApplyingDecision") return false;
                        if (jobs.Any(value => value.Request.RequestId != job.Request.RequestId && PluginGit.Same(value.Request.Directory, job.Request.Directory) && value.State is "Unknown" or "Waiting" or "Running" or "Deferred" or "AwaitingDelivery" or "AwaitingDecision")) throw new InvalidOperationException("Для этого пути есть другая незавершённая операция. Она не будет скрыта или повторена.");
                        if (jobs.Count >= 1000) throw new InvalidOperationException("Достигнут лимит истории очереди. Продолжение не создано; сохраните историю перед освобождением места.");
                        jobs.Add(new(job.ProjectId, job.Repository, job.Common, next, recovery.Identity!, DateTimeOffset.UtcNow,
                              Message: "Новое подтверждённое продолжение прерванного удаления. Прежняя mutation не повторяется.",
                              Archive: next.ArchiveUnavailable || next.ArchiveWorktree || next.ArchiveOnly || next.Permanent ? new([], FailedAttemptsToDiscard: choice == "permanent" && recovery.ChoiceVersion == 1 ? recovery.DiscardArchives?.Select(file => file.Id).ToArray() : null) : null,
                              RecoveryOf: job.Request.RequestId, RecoverySnapshot: choice == "permanent" ? recovery.PermanentSnapshot : recovery.ContentSnapshot));
                        jobs[index] = jobs[index] with { State = "Continued", Recovery = recovery with { State = "Continued", Choice = choice, ContinuedBy = next.RequestId, ResolutionPending = true } }; return true;
                    }, ct);
                }
                else
                {
                    await inbox.ResolveAsync(addressed.Id, choice, "applied", "Выбор сохранён; удаление не запускалось.", ct);
                    await Change(job, current => current with { Recovery = choice == "recheck" ? NewAssessment("Повторяем системную проверку после решения пользователя.") : current.Recovery! with { State = choice == "defer" ? "Deferred" : "Canceled", Choice = choice, DeliveryError = null } }, ct);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
            {
                await Change(job, current => current with { Recovery = current.Recovery! with {
                    State = current.Recovery!.State is "Continued" or "Resolved" or "Canceled" or "PreparingPermanent" ? current.Recovery.State : "AwaitingDelivery",
                    DeliveryError = "Проверка / доставка решения не подтверждена: " + error.Message } }, token);
            }
        }
    }
}
