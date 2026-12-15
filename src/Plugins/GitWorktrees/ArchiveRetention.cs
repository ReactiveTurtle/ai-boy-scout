using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record ArchiveFileStamp(string Hash, long Length, long Created, long Modified)
{
    internal static async Task<ArchiveFileStamp> Read(string path, CancellationToken token)
    {
        UnavailableWorktree.Plain(path);
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("Архив заменён каталогом или ссылкой; такой объект не удаляется.");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var created = File.GetCreationTimeUtc(path).Ticks; var modified = File.GetLastWriteTimeUtc(path).Ticks; var length = file.Length;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        if (file.Length != length || File.GetCreationTimeUtc(path).Ticks != created || File.GetLastWriteTimeUtc(path).Ticks != modified) throw new IOException("ZIP изменился во время чтения. Очистка не выполнялась.");
        return new(hash, length, created, modified);
    }
    internal bool Matches(ArchiveFileStamp current) => Hash == current.Hash && Length == current.Length && Created == current.Created;
}
public sealed record ArchiveCleanupProgress(string State, string Reason, Guid? DecisionId = null, DateTimeOffset? FinishedAt = null,
    ArchiveFileStamp? Proposed = null, long? InboxId = null, string? DeliveryError = null, string? Choice = null, bool CancellationPending = false);
public sealed record ArchiveCleanupView(string State, string Message, DateTimeOffset? FinishedAt, Guid? DecisionId, long? InboxId, string? DeliveryError, bool CanConfirmCurrent, bool CancellationPending);

// The existing queue worker owns serialization. No directory scan, orphan adoption,
// Git action or timer that outlives the enabled plugin is introduced here.
public sealed class ArchiveRetention(RemovalQueueStore store, TimeProvider clock, IServiceProvider services)
{
    private bool Terminal(QueuedRemoval job) => ArchiveCommands.Settled(job, store.Read());
    public static ArchiveCleanupView View(QueuedRemoval job, WorktreeArchive archive, bool settled = false, bool replacementPending = false, bool replacementFailed = false)
    {
        var cleanup = archive.Cleanup;
        if (archive.Path is null) return new("NotCreated", "ZIP не создан; удалять нечего.", null, null, null, null, false, false);
        if (cleanup?.State is "Deleted" or "Missing") return new(cleanup.State, cleanup.Reason, cleanup.FinishedAt, null, null, null, false, false);
        if (ArchiveCommands.HasPending(job, archive.Id)) return new("Protected", "Архив защищён: действие с ним ожидает выполнения, выполняется или имеет неподтверждённый исход.", null, null, null, null, false, false);
        if (replacementPending) return new("Protected", "Архив сохраняется до подтверждённого создания нового ZIP.", null, null, null, null, false, false);
        if (replacementFailed) return new("Protected", "Прежний ZIP сохранён после неудачного создания нового архива. Можно создать новый архив или удалить этот ZIP отдельным действием.", null, null, null, null, false, false);
        if (job.State is not ("Completed" or "Canceled") && !settled) return new("Protected", "Архив сохраняется: операция не завершена или её исход не подтверждён. Автоочистка не выполняется.", null, null, null, null, false, false);
        return cleanup is null ? new("Scheduled", "Автоочистка после закреплённой даты хранения, когда плагин и проект доступны.", null, null, null, null, false, false) :
            new(cleanup.State, cleanup.Reason, cleanup.FinishedAt, cleanup.DecisionId, cleanup.InboxId, cleanup.DeliveryError, cleanup.Proposed is not null, cleanup.CancellationPending);
    }
    private (QueuedRemoval Job, WorktreeArchive Archive) Current(Guid projectId, Guid id, Guid archiveId)
    {
        var job = store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == id) ?? throw new KeyNotFoundException();
        return (job, job.Archive?.Archives.SingleOrDefault(archive => archive.Id == archiveId) ?? throw new KeyNotFoundException());
    }
    private Task<bool> Update(QueuedRemoval job, WorktreeArchive archive, Func<WorktreeArchive, WorktreeArchive> change, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(value => value.ProjectId == job.ProjectId && value.Request.RequestId == job.Request.RequestId);
        if (index < 0 || jobs[index].State != job.State) return false;
        var current = jobs[index].Archive?.Archives.SingleOrDefault(value => value.Id == archive.Id);
        if (current is null || ArchiveCommands.HasPending(jobs[index], archive.Id) || current.Cleanup?.DecisionId != archive.Cleanup?.DecisionId || current.Cleanup?.State != archive.Cleanup?.State) return false;
        jobs[index] = jobs[index] with { Archive = jobs[index].Archive! with { Archives = jobs[index].Archive!.Archives.Select(value => value.Id == archive.Id ? change(value) : value).ToArray() } }; return true;
    }, token);
    private string OwnedPath(QueuedRemoval job, WorktreeArchive archive)
    {
        var expected = Path.Combine(store.DataDirectory, "archives", job.ProjectId.ToString("N"), archive.Id.ToString("N") + ".zip");
        if (archive.Id == Guid.Empty || archive.Path is null || !PluginGit.Same(expected, archive.Path)) throw new IOException("Путь не совпадает с собственным ZIP этого проекта и archiveId. Чужой файл не удаляется.");
        var drive = new DriveInfo(Path.GetPathRoot(expected)!);
        if (!drive.IsReady || drive.DriveType == DriveType.Network) throw new IOException("Хранилище архивов недоступно или сетевое; отсутствие файла не подтверждено.");
        UnavailableWorktree.Plain(expected); return expected;
    }
    private async Task<bool> Enabled(Guid projectId, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", projectId)) return false;
        try { return !(await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(projectId, token)).Contains("git-worktrees"); }
        catch (KeyNotFoundException) { return false; }
    }
    private Task Pause(QueuedRemoval job, WorktreeArchive archive, string reason, CancellationToken token, ArchiveFileStamp? proposed = null) =>
        Update(job, archive, current => current with { Cleanup = new("AwaitingDelivery", reason, Guid.NewGuid(), Proposed: proposed) }, token);
    private static string Address(QueuedRemoval job, WorktreeArchive archive) => $"worktree-archive-cleanup:{job.ProjectId:N}:{job.Request.RequestId:N}:{archive.Id:N}:{archive.Cleanup!.DecisionId:N}";
    private static IReadOnlyList<InboxChoiceOption> Options(WorktreeArchive archive) => [
        .. (archive.Cleanup!.Proposed is null ? Array.Empty<InboxChoiceOption>() : new[] { new InboxChoiceOption("confirm-current", "Разрешить очистку выбранного ZIP", "Исходный отпечаток не сохранён. Удалить только этот просроченный текущий файл после повторной проверки его SHA256/инкарнации. Восстановление из него станет невозможно.") }),
        new("retry", "Повторить после исправления", "Восстановите доступ/исходный ZIP, затем повторим проверки. ACL, блокировки и защиту ссылок не обходим."),
        new("defer", "Отложить очистку", "Сохранить архив и не повторять вопрос до явного возобновления."),
        new("keep", "Оставить архив", "Отменить автоочистку этого ZIP. Никакие исходные файлы или ветки не затрагиваются.")];
    private static PublishChoiceRequest Draft(QueuedRemoval job, WorktreeArchive archive) => new(Address(job, archive), "TodoGraph · Очистка архива worktree требует решения",
        $"Проект: {job.ProjectId}\nРепозиторий: {job.Repository}\nОперация: {job.Request.RequestId}\nАрхив: {archive.Path}\nХранить до: {archive.KeepUntil:O}\n\n{archive.Cleanup!.Reason}\n\n" +
        (archive.Cleanup.Proposed is { } proposed ? $"Текущий SHA256: {proposed.Hash}\nРазмер: {proposed.Length} байт.\n" : "") +
        "Решение касается только выбранного ZIP. После удаления восстановление из него невозможно. Рабочие папки, Git-регистрации, ветки/история и другие архивы не удаляются. Решение доступно в очереди удаления → архив.", null, Options(archive));
    public async Task Sweep(CancellationToken token)
    {
        var jobs = store.Read();
        var settled = ArchiveCommands.SettledIds(jobs); var held = WorktreeBackups.HeldArchives(jobs, includeFailed: true);
        foreach (var job in jobs)
        {
            if (!settled.Contains(job.Request.RequestId) || job.Archive is null || !await Enabled(job.ProjectId, token)) continue;
            foreach (var archive in job.Archive.Archives.Where(archive => archive.Path is not null))
            {
                if (ArchiveCommands.HasPending(job, archive.Id) || held.Contains((job.Request.RequestId, archive.Id))) continue;
                if (archive.Cleanup is { State: "AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" } or { CancellationPending: true })
                { await Synchronize(job, archive, token); continue; }
                if (archive.KeepUntil > clock.GetUtcNow() || archive.Cleanup is { State: not ("Ready" or "Deleting") }) continue;
                await Expire(job, archive, token); return; // Bound IO per worker tick; normal worktree removals still get a turn.
            }
        }
    }
    private async Task Expire(QueuedRemoval job, WorktreeArchive archive, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(2)); var ct = deadline.Token;
        try
        {
            var root = await services.GetRequiredService<IPluginProjectContext>().RepositoryAsync(job.ProjectId, ct);
            if (!PluginGit.Same(root, job.Repository)) throw new IOException("Репозиторий проекта изменился. Архив сохранён до проверки принадлежности.");
            if (archive.KeepUntil <= archive.CreatedAt) throw new IOException("Дата хранения не подтверждена. Архив сохранён; исправьте запись по исходным метаданным.");
            var path = OwnedPath(job, archive);
            ArchiveFileStamp stamp;
            try { stamp = await ArchiveFileStamp.Read(path, ct); }
            catch (FileNotFoundException) { await Missing(job, archive, ct); return; }
            catch (DirectoryNotFoundException) { await Missing(job, archive, ct); return; }
            if (archive.FileStamp is null)
            { await Pause(job, archive, "У этого ZIP не сохранён исходный отпечаток для автоочистки. Автоматически удалять текущий файл нельзя. Проверьте адрес и разрешите очистку только выбранного снимка, отложите либо оставьте архив.", ct, stamp); return; }
            if (!archive.FileStamp.Matches(stamp)) throw new IOException("ZIP изменён или заменён после создания. Автоочистка остановлена; восстановите исходный архив либо оставьте текущий файл.");
            if (!await Update(job, archive, current => current with { Cleanup = (current.Cleanup ?? new("Deleting", "Очистка по закреплённому сроку.")) with { State = "Deleting" } }, ct)) return;
            (job, archive) = Current(job.ProjectId, job.Request.RequestId, archive.Id);
            var jobs = store.Read();
            if (!ArchiveCommands.Settled(job, jobs) || WorktreeBackups.Protects(jobs, job.Request.RequestId, archive.Id, includeFailed: true) || archive.Cleanup?.State != "Deleting" || archive.KeepUntil > clock.GetUtcNow() || !await Enabled(job.ProjectId, ct)) return;
            path = OwnedPath(job, archive);
            // Check the final incarnation immediately before unlink; never recursively
            // delete, follow a link or clear readonly/ACL to make an expiry succeed.
            if (File.GetCreationTimeUtc(path).Ticks != stamp.Created || File.GetLastWriteTimeUtc(path).Ticks != stamp.Modified || new FileInfo(path).Length != stamp.Length)
                throw new IOException("Файл изменился перед удалением по сроку. Он сохранён.");
            File.Delete(path);
            await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = "Deleted", Reason = "ZIP удалён автоматически после закреплённой даты хранения.", FinishedAt = clock.GetUtcNow(), DeliveryError = null } }, CancellationToken.None);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            var current = Current(job.ProjectId, job.Request.RequestId, archive.Id);
            await Pause(current.Job, current.Archive, "Очистка ZIP не подтверждена; файл автоматически не повторяем с новыми правами. " + error.Message, token);
        }
    }
    private Task Missing(QueuedRemoval job, WorktreeArchive archive, CancellationToken token) => Update(job, archive,
        current => current with { Cleanup = new("Missing", "ZIP уже отсутствует. Повторное удаление не выполнялось.", FinishedAt: clock.GetUtcNow()) }, token);
    private async Task Synchronize(QueuedRemoval job, WorktreeArchive archive, CancellationToken token)
    {
        try
        {
            var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён. Архив сохранён; восстановите подключение или отмените очистку.");
            var response = await inbox.PublishAsync(Draft(job, archive), token);
            if (response.ExternalId != Address(job, archive) || archive.Cleanup!.InboxId is { } known && known != response.Id) throw new IOException("AInbox вернул другое адресное обращение.");
            if (archive.Cleanup.CancellationPending)
            {
                if (response.Status is "pending" or "answered") await inbox.CancelAsync(response.Id, token);
                await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { CancellationPending = false, DeliveryError = null } }, token); return;
            }
            await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = response.Reply is null ? "AwaitingDecision" : "ApplyingDecision", InboxId = response.Id, DeliveryError = null } }, token);
            (job, archive) = Current(job.ProjectId, job.Request.RequestId, archive.Id);
            if (archive.Cleanup?.State is not ("AwaitingDecision" or "ApplyingDecision")) return;
            if (response.Status == "cancelled")
            { await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = "Kept" } }, token); return; }
            if (response.Status is not ("answered" or "applied") || response.Reply?.OptionId is not { } choice) return;
            if (!Options(archive).Any(option => option.Id == choice)) throw new IOException("Ответ не относится к очистке этого ZIP.");
            await inbox.ResolveAsync(response.Id, choice, "applied", "Выбор по архиву сохранён. Это не подтверждение удаления; перед ним повторяются проверки.", token);
            await Update(job, archive, current => current with {
                FileStamp = choice == "confirm-current" ? current.Cleanup!.Proposed : current.FileStamp,
                Cleanup = current.Cleanup! with { State = choice is "retry" or "confirm-current" ? "Ready" : choice == "defer" ? "Deferred" : "Kept", Choice = choice, DeliveryError = null } }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        { await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = current.Cleanup!.State == "Kept" ? "Kept" : "AwaitingDelivery", DeliveryError = "Доставка / сверка решения не подтверждена: " + error.Message } }, token); }
    }
    public async Task Reply(Guid projectId, Guid id, Guid archiveId, RemovalDecision request, CancellationToken token)
    {
        var (job, archive) = Current(projectId, id, archiveId); var cleanup = archive.Cleanup;
        if (request.RequestId == Guid.Empty || cleanup is null || cleanup.DecisionId != request.DecisionId) throw new InvalidOperationException("Ожидание очистки изменилось. Обновите архив.");
        if (cleanup.Choice == request.OptionId && cleanup.State is "Ready" or "Deleted" or "Missing" or "Deferred" or "Kept" or "ApplyingDecision") return;
        if (!Terminal(job) || cleanup.State != "AwaitingDecision" || cleanup.InboxId is null || !Options(archive).Any(option => option.Id == request.OptionId)) throw new InvalidOperationException("Решение по этому архиву пока недоступно.");
        var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён; ответ не отправлен.");
        var response = await inbox.ReplyAsync(cleanup.InboxId.Value, request.OptionId, token);
        if (response.Id != cleanup.InboxId || response.ExternalId != Address(job, archive) || response.Reply?.OptionId != request.OptionId) throw new IOException("AInbox не подтвердил адресный ответ по архиву.");
        await Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = "ApplyingDecision", Choice = request.OptionId } }, token);
    }
    public Task Cancel(Guid projectId, Guid id, Guid archiveId, CancelRecovery request, CancellationToken token)
    {
        var (job, archive) = Current(projectId, id, archiveId);
        if (request.RequestId == Guid.Empty || archive.Cleanup?.DecisionId != request.DecisionId || archive.Cleanup?.State is not ("AwaitingDelivery" or "AwaitingDecision" or "ApplyingDecision" or "Kept")) throw new InvalidOperationException("Состояние очистки изменилось. Перечитайте архив.");
        if (archive.Cleanup.State == "Kept") return Task.CompletedTask;
        return Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = "Kept", CancellationPending = true, DeliveryError = null } }, token);
    }
    public Task Resume(Guid projectId, Guid id, Guid archiveId, CancelRecovery request, CancellationToken token)
    {
        var (job, archive) = Current(projectId, id, archiveId);
        if (request.RequestId == Guid.Empty || archive.Cleanup?.DecisionId != request.DecisionId) throw new InvalidOperationException("Ожидание очистки изменилось. Перечитайте архив.");
        if (archive.Cleanup!.State is "Ready" or "Deleted" or "Missing") return Task.CompletedTask;
        if (!Terminal(job) || archive.Cleanup.State is not ("Deferred" or "Kept") || archive.Cleanup.CancellationPending) throw new InvalidOperationException("Возобновить можно только отложенную/отменённую очистку после сверки отмены обращения.");
        return Update(job, archive, current => current with { Cleanup = current.Cleanup! with { State = "Ready", DeliveryError = null } }, token);
    }
}
