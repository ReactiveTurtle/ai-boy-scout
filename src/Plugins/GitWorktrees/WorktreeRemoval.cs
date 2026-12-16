using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using System.Text.Json.Nodes;

namespace TodoGraph.GitWorktreesPlugin;

public sealed class RemovalRepositoryBusyException(string message) : InvalidOperationException(message);

public sealed class WorktreeRemoval(IPluginProjectContext projects, IGitWorktreeSummaryReader reader, IPluginWorktreeMutations mutations)
{
    // Pin the incarnation as well as HEAD/branch: reusing the path is not consent
    // to delete a replacement created while this request was waiting.
    public static async Task<string> Identity(string directory, CancellationToken token)
    {
        PluginGit.DemandPlain(directory);
        var file = Path.Combine(directory, ".git"); PluginGit.DemandPlain(file);
        var git = await PluginGit.Required(directory, ["rev-parse", "--absolute-git-dir"], token);
        PluginGit.DemandPlain(git);
        return PluginGit.Digest(PluginGit.Address(git) + "\0" + await File.ReadAllTextAsync(file, token) + "\0" +
            File.GetCreationTimeUtc(file).Ticks + "\0" + Directory.GetCreationTimeUtc(git).Ticks);
    }

    public async Task<PluginReceipt> ExecuteAsync(Guid projectId, Remove request, CancellationToken token,
        string? expectedRepository = null, string? expectedIdentity = null)
    {
        var root = await projects.RepositoryAsync(projectId, token);
        if (expectedRepository is not null && !PluginGit.Same(root, expectedRepository)) throw new InvalidOperationException("Репозиторий проекта изменился после постановки в очередь.");
        // Reconciliation is read-only and must still work after successful removal:
        // an absent registration cannot require replay merely to read its original receipt.
        var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        var data = PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N"));
        if (MutationJournal.Read(data, request.RequestId) is not null)
            return await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException("Прежнее удаление не повторяется при сверке."), token, WorktreeJson.Options);
        PluginReceipt? result = null; var entered = false;
        try
        {
            await mutations.ExecuteAsync(new(projectId, request.RequestId, root, request.Directory), async ct =>
            { entered = true; result = await ExecuteGuardedAsync(projectId, request, ct, root, expectedIdentity); }, token);
        }
        catch (Exception error) when (result is not null && error is not OutOfMemoryException and not StackOverflowException)
        { return new(request.RequestId, "Unknown", "Выполнение callback завершилось, но cleanup защиты не подтверждён. Проверьте прежнюю квитанцию, не повторяйте удаление: " + error.Message); }
        catch (UnauthorizedAccessException error) when (!entered)
        { throw new InvalidOperationException("Удаление не началось: " + error.Message); }
        catch (InvalidOperationException error) when (error.Message.StartsWith("В репозитории уже выполняется", StringComparison.Ordinal))
        { throw new RemovalRepositoryBusyException(error.Message); }
        return result ?? throw new InvalidOperationException("Host не подтвердил выполнение callback удаления.");
    }

    private async Task<PluginReceipt> ExecuteGuardedAsync(Guid projectId, Remove request, CancellationToken token,
        string expectedRepository, string? expectedIdentity)
    {
        if (request.ArchiveUnavailable || request.ArchiveWorktree || request.ArchiveOnly || request.Permanent || request.Replaces is not null || request.ReplaceArchives is not null) throw new ArgumentException("Этот режим доступен только через адресную серверную очередь.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(90)); token = deadline.Token;
        var root = await projects.RepositoryAsync(projectId, token);
        if (expectedRepository is not null && !PluginGit.Same(root, expectedRepository)) throw new InvalidOperationException("Репозиторий проекта изменился после постановки в очередь.");
        var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        // Host owns the same repository lease through this actual callback and cleanup.
        {
            var data = PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N"));
            if (MutationJournal.Read(data, request.RequestId) is not null) return await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, WorktreeJson.Options);
            if (request.CleanupMissing)
            {
                var missingState = await MissingRegistration.Capture(root, common, request, token);
                if (expectedIdentity is not null && missingState.Identity != expectedIdentity) throw new InvalidOperationException("Регистрация изменилась после постановки в очередь.");
                await projects.DemandIdleAsync(projectId, request.Directory, token);
                return await MutationJournal.Execute(data, request.RequestId, request, async ct =>
                {
                    await projects.DemandIdleAsync(projectId, request.Directory, ct);
                    var latest = await MissingRegistration.Capture(root, common, request, ct);
                    if (latest.Identity != missingState.Identity) throw new InvalidOperationException("Метаданные регистрации изменились; очистка отменена.");
                    var archivePath = await MissingRegistration.Archive(data, request.RequestId, latest, ct);
                    var verified = await MissingRegistration.Capture(root, common, request, ct);
                    if (verified.Identity != latest.Identity) throw new InvalidOperationException("После архивации регистрация изменилась; она не удаляется.");
                    MissingRegistration.DemandAbsent(request.Directory);
                    await PluginGit.Required(root, ["worktree", "remove", "--", request.Directory], ct);
                    MissingRegistration.DemandAbsent(request.Directory);
                    if ((await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], ct)).Split('\0').Any(field => field.StartsWith("worktree ") && PluginGit.Same(field[9..], request.Directory))) throw new InvalidOperationException("Git не подтвердил очистку регистрации.");
                    if (request.ExpectedBranch is not null && await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + request.ExpectedBranch], ct) != request.ExpectedHead) throw new InvalidOperationException("Сохранность ветки не подтверждена.");
                    return new JsonObject { ["directory"] = request.Directory, ["registrationRemoved"] = true, ["archivePath"] = archivePath, ["branchPreserved"] = true, ["historyPreserved"] = true };
                }, token, WorktreeJson.Options);
            }
            var snapshot = await reader.ReadAsync(root, token); var row = snapshot.Worktrees.SingleOrDefault(row => PluginGit.Same(row.Path, request.Directory));
            if (row is null || row.IsMainWorktree || row.Locked || row.Prunable || !row.Exists || row.Summary.State != "Ready" || row.Summary.IsDirty != false)
                throw new InvalidOperationException("Удаление доступно только для дополнительного, чистого, доступного и незаблокированного worktree.");
            if (row.Head != request.ExpectedHead || row.Branch != request.ExpectedBranch) throw new InvalidOperationException("Ветка/HEAD изменились после подтверждения. Обновите список.");
            await projects.DemandIdleAsync(projectId, row.Path, token); PluginGit.DemandPlain(row.Path);
            if (!request.IncludeIgnored && await PluginGit.HasOutput(row.Path, ["ls-files", "--others", "--ignored", "--exclude-standard", "-z"], token))
                throw new InvalidOperationException("В папке есть игнорируемые файлы. Для удаления вместе с ними отметьте «Включая игнорируемые файлы» и подтвердите новый запрос. Эти файлы не сохранятся в Git.");
            var state = await PluginGit.Observe(projects, reader, projectId, row.Path, token);
            if (expectedIdentity is not null && await Identity(row.Path, token) != expectedIdentity) throw new InvalidOperationException("Worktree был пересоздан после постановки в очередь. Удаление отменено.");
            return await MutationJournal.Execute(data, request.RequestId, request, async ct =>
            {
                await projects.DemandIdleAsync(projectId, row.Path, ct);
                var latest = await PluginGit.Observe(projects, reader, projectId, row.Path, ct);
                if (latest.Token != state.Token) throw new InvalidOperationException("Worktree изменился до удаления.");
                if (expectedIdentity is not null && await Identity(row.Path, ct) != expectedIdentity) throw new InvalidOperationException("Worktree был пересоздан до удаления.");
                if (!request.IncludeIgnored && await PluginGit.HasOutput(row.Path, ["ls-files", "--others", "--ignored", "--exclude-standard", "-z"], ct)) throw new InvalidOperationException("Перед удалением появились игнорируемые файлы; удаление отменено.");
                await PluginGit.Required(root, ["worktree", "remove", "--", row.Path], ct); // Never force, prune, delete branch or Directory.Delete.
                if (Directory.Exists(row.Path) || (await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], ct)).Split('\0').Any(x => x.StartsWith("worktree ") && PluginGit.Same(x[9..], row.Path))) throw new InvalidOperationException("Удаление не подтверждено.");
                if (row.Branch is not null && await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + row.Branch], ct) != row.Head) throw new InvalidOperationException("Сохранность ветки не подтверждена.");
                return new JsonObject { ["directory"] = row.Path, ["branchPreserved"] = true, ["historyPreserved"] = true };
            }, token, WorktreeJson.Options);
        }
    }
}
