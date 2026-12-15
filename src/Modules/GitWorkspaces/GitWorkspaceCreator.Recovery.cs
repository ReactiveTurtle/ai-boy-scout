using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using GitWorkspaces.Persistence;

namespace GitWorkspaces;

internal sealed partial class GitWorkspaceCreator
{
    private sealed record RecoveryIntent(Guid RequestId, GitWorkspaceCreation Previous, DateTimeOffset StartedAt);
    private static readonly JsonSerializerOptions RecoveryJson = new(JsonSerializerDefaults.Web);
    private static string RecoveryFile(StoredGitCreation operation) => Path.Combine(operation.RepositoryKey,
        "todograph-workspace-create-recoveries", operation.Id.ToString("N") + ".json");

    private static RecoveryIntent? ReadRecovery(StoredGitCreation operation)
    {
        var file = RecoveryFile(operation); GitWorkspaceCreationPlan.DemandPlainAncestors(file);
        if (!File.Exists(file)) return null;
        if (new FileInfo(file).Length > 65536) throw new IOException("Запись восстановления больше 64 КиБ; повтор запрещён.");
        var intent = JsonSerializer.Deserialize<RecoveryIntent>(File.ReadAllText(file), RecoveryJson) ?? throw new IOException("Запись восстановления пуста.");
        if (intent.RequestId == Guid.Empty || intent.Previous.OperationId != operation.Id || intent.Previous.RequestId != operation.RequestId)
            throw new IOException("Запись восстановления не относится к исходному созданию; повтор запрещён.");
        return intent;
    }

    public Task<GitWorkspaceRecoveryStatus> InspectRecoveryAsync(string repositoryPath, string consumerReference, Guid requestId, CancellationToken token) =>
        WithStorageErrors(async () =>
        {
            ValidateConsumer(consumerReference);
            if (requestId == Guid.Empty) throw new ArgumentException("Нужен исходный RequestId.");
            using var deadline = Deadline(token); var ct = deadline.Token;
            var (root, common) = await GitRegistryInventory.ResolveAsync(repositoryPath, ct);
            var operation = await Find(common, consumerReference, requestId, ct) ?? throw new KeyNotFoundException();
            RecoveryIntent? recovery;
            try { recovery = ReadRecovery(operation); }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            { return new GitWorkspaceRecoveryStatus(View(operation), false, "Не удалось проверить прежнее восстановление: " + error.Message, null); }
            if (operation.State == "Completed") return new(View(operation), false, "Исходное создание уже подтверждено квитанцией.", recovery?.RequestId);
            if (recovery is not null) return new(View(operation), false, "Восстановление уже запускалось. Исход не подтверждён; новый запуск запрещён. Сохраните RequestId восстановления.", recovery.RequestId);
            if (operation.State != "Uncertain") return new(View(operation), false, "Исходная операция ещё не получила окончательное состояние; восстановление не запускается.", null);
            try
            {
                var plan = GitWorkspaceCreationPlan.From(root, new(requestId, operation.Branch, operation.DirectoryName, operation.StartCommit));
                DemandSame(operation, plan); await PreflightRecovery(root, common, plan, ct);
                return new(View(operation), true, "Можно завершить исходное создание: ветка не изменилась, каталог отсутствует и не зарегистрирован.", null);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            { return new(View(operation), false, error.Message, null); }
        });

    public Task<GitWorkspaceCreation> RecoverAsync(string repositoryPath, string consumerReference, Guid requestId, Guid recoveryRequestId, CancellationToken token) =>
        WithStorageErrors(async () =>
        {
            ValidateConsumer(consumerReference);
            if (requestId == Guid.Empty || recoveryRequestId == Guid.Empty || requestId == recoveryRequestId) throw new ArgumentException("Нужны исходный RequestId и отдельный RequestId восстановления.");
            using var deadline = Deadline(token); var ct = deadline.Token;
            var (root, common) = await GitRegistryInventory.ResolveAsync(repositoryPath, ct);
            GitWorkspaceCreationPlan.DemandPlainAncestors(root); GitWorkspaceCreationPlan.DemandPlainAncestors(common);
            using var lease = TryLease(Path.Combine(common, "todograph-workspace-create.lock"));
            if (lease is null) throw new InvalidOperationException("В репозитории уже выполняется создание; восстановление не запускалось.");
            var operation = await Find(common, consumerReference, requestId, ct) ?? throw new KeyNotFoundException();
            var previousRecovery = ReadRecovery(operation);
            if (previousRecovery is not null)
            {
                if (previousRecovery.RequestId != recoveryRequestId) throw new InvalidOperationException("Восстановление уже имеет другой RequestId; новый не запускается.");
                return View(operation); // Historical confirmation or uncertain intent: NEVER replay native Git.
            }
            if (operation.State == "Completed") return View(operation);
            if (operation.State != "Uncertain") throw new InvalidOperationException("Восстановление доступно только для проверенного неподтверждённого исхода.");
            var plan = GitWorkspaceCreationPlan.From(root, new(requestId, operation.Branch, operation.DirectoryName, operation.StartCommit));
            DemandSame(operation, plan); await PreflightRecovery(root, common, plan, ct);
            var audit = RecoveryFile(operation); Directory.CreateDirectory(Path.GetDirectoryName(audit)!); GitWorkspaceCreationPlan.DemandPlainAncestors(audit);
            await using (var stream = new FileStream(audit, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                await JsonSerializer.SerializeAsync(stream, new RecoveryIntent(recoveryRequestId, View(operation), DateTimeOffset.UtcNow), RecoveryJson, CancellationToken.None);
                await stream.FlushAsync(CancellationToken.None); stream.Flush(true);
            }
            // Preserve the original outcome in the immutable audit BEFORE native Git.
            // The original operation identity/RecordedAt are retained; no new branch is created.
            db.Creations.Attach(operation); operation.State = "Unconfirmed";
            operation.Message = "Явное восстановление исходного создания; RequestId восстановления: " + recoveryRequestId;
            await db.SaveChangesAsync(ct);
            try
            {
                plan.DemandUnusedPath(); Directory.CreateDirectory(plan.ContainerPath); GitWorkspaceCreationPlan.DemandPlainAncestors(plan.ContainerPath);
                var result = await Git(root, ["-c", "core.hooksPath=/dev/null", "-c", "submodule.recurse=false", "worktree", "add", "--quiet", "--no-guess-remote", "--checkout", "--", plan.WorktreePath, plan.Branch], ct);
                if (result.ExitCode != 0) return await MarkUncertain(operation.Id);
                await Verify(root, common, plan, ct);
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                operation.State = "Completed"; operation.ConfirmedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                operation.Message = "Исходное создание завершено явным восстановлением. Предыдущий исход сохранён; RequestId восстановления: " + recoveryRequestId;
                await Evidence(operation, "Branch", plan.Branch, plan.Branch, ct);
                await Evidence(operation, "Worktree", plan.WorktreeKey, plan.WorktreePath, ct);
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); return View(operation);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or DbUpdateException or SqliteException)
            {
                var result = await MarkUncertain(operation.Id); token.ThrowIfCancellationRequested(); return result;
            }
        });

    private static async Task PreflightRecovery(string root, string common, GitWorkspaceCreationPlan plan, CancellationToken token)
    {
        GitWorkspaceCreationPlan.DemandPlainAncestors(root); GitWorkspaceCreationPlan.DemandPlainAncestors(common); plan.DemandUnusedPath();
        var inventory = await GitRegistryInventory.ReadResolvedAsync(root, common, token);
        if (inventory.Resources.Any(item => item.Kind == "Worktree" && (item.Key == plan.WorktreeKey || item.Branch == plan.Branch)))
            throw new InvalidOperationException("Путь зарегистрирован или ветка уже занята в другой копии; восстановление запрещено.");
        if (inventory.Resources.Any(item => item.Kind == "Worktree" && plan.WorktreeKey.StartsWith(item.Key.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new InvalidOperationException("Папка восстановления не должна быть вложена в существующий worktree.");
        if (await Required(root, ["rev-parse", "--verify", "refs/heads/" + plan.Branch], token) != plan.StartCommit)
            throw new InvalidOperationException("Исходная ветка изменилась. Её SHA не будет перезаписан.");
        foreach (var property in new[] { "remote", "merge", "rebase" })
        {
            var result = await Git(root, ["config", "--get", "branch." + plan.Branch + "." + property], token);
            if (result.ExitCode != 1) throw new InvalidOperationException("Отсутствие tracking/rebase исходной ветки не подтверждено; настройки не меняются.");
        }
    }
}
