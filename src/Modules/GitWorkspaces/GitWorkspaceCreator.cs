using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.GitWorkspaces;
using GitWorkspaces.Persistence;

namespace GitWorkspaces;

internal sealed partial class GitWorkspaceCreator(GitRegistryDbContext db) : IGitWorkspaceCreator
{
    private const string UncertainMessage = "Результат создания не подтверждён. Проверьте Git и каталог вручную; автоматический повтор/удаление не выполняются. Сохраняйте исходный RequestId.";

    public Task<GitWorkspaceCreation> CreateAsync(string repositoryPath, string consumerReference, CreateGitWorkspace request, CancellationToken token) =>
        WithStorageErrors(() => CreateCore(repositoryPath, consumerReference, request, token));

    private async Task<GitWorkspaceCreation> CreateCore(string repositoryPath, string consumerReference, CreateGitWorkspace request, CancellationToken token)
    {
        ValidateConsumer(consumerReference);
        using var deadline = Deadline(token);
        var ct = deadline.Token;
        var (root, commonKey) = await GitRegistryInventory.ResolveAsync(repositoryPath, ct);
        var plan = GitWorkspaceCreationPlan.From(root, request);
        GitWorkspaceCreationPlan.DemandPlainAncestors(root);
        GitWorkspaceCreationPlan.DemandPlainAncestors(commonKey);
        // The shared Git common directory coordinates independent module hosts/databases as well.
        // This lock contains no provenance and is not permission to modify existing resources.
        using var lease = TryLease(Path.Combine(commonKey, "todograph-workspace-create.lock"));
        var previous = await Find(commonKey, consumerReference, request.RequestId, ct);
        if (previous is not null)
        {
            DemandSame(previous, plan);
            if (lease is not null && previous.State == "Unconfirmed") return await MarkUncertain(previous.Id);
            return View(previous);
        }
        if (lease is null) throw new InvalidOperationException("Не удалось получить блокировку создания в репозитории. Новая Git-операция не запускалась; используйте исходный RequestId.");

        // With the lease free, no previous module caller can still own its intent. An orphaned
        // Git child may still exist after host crash, so neither its resources nor its consumer are retried.
        await db.Creations.Where(item => item.RepositoryKey == commonKey && item.State == "Unconfirmed")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, "Uncertain").SetProperty(item => item.Message, UncertainMessage), ct);
        if (await db.Creations.AnyAsync(item => item.RepositoryKey == commonKey && item.State == "Uncertain" &&
            (item.ConsumerReference == consumerReference || item.Branch == plan.Branch || item.WorktreeKey == plan.WorktreeKey), ct))
            throw new InvalidOperationException("Есть неподтверждённое создание для этого потребителя/имени/пути. Сначала нужна ручная проверка исходной операции, не новый RequestId.");
        await Preflight(root, commonKey, plan, ct);
        var operation = new StoredGitCreation { Id = Guid.NewGuid(), RepositoryKey = commonKey, ConsumerReference = consumerReference,
            RequestId = request.RequestId, Branch = plan.Branch, DirectoryName = plan.DirectoryName, WorktreePath = plan.WorktreePath,
            WorktreeKey = plan.WorktreeKey, StartCommit = plan.StartCommit, State = "Unconfirmed", RecordedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.Creations.Add(operation);
        await db.SaveChangesAsync(ct); // Durable intent BEFORE any Git mutation or destination mkdir.
        try
        {
            plan.DemandUnusedPath();
            Directory.CreateDirectory(plan.ContainerPath);
            GitWorkspaceCreationPlan.DemandPlainAncestors(plan.ContainerPath);
            var result = await Git(root,
                ["-c", "core.hooksPath=/dev/null", "-c", "branch.autoSetupMerge=false", "-c", "branch.autoSetupRebase=never",
                    "-c", "submodule.recurse=false", "worktree", "add", "--quiet", "--no-track", "--no-guess-remote", "--checkout",
                    "-b", plan.Branch, "--", plan.WorktreePath, plan.StartCommit], ct);
            if (result.ExitCode != 0) return await MarkUncertain(operation.Id);
            await Verify(root, commonKey, plan, ct);
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                operation.State = "Completed";
                operation.ConfirmedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await Evidence(operation, "Branch", plan.Branch, plan.Branch, ct);
                await Evidence(operation, "Worktree", plan.WorktreeKey, plan.WorktreePath, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            return View(operation);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception or DbUpdateException or SqliteException)
        {
            // No rollback of Git, auto-stash, reset, force removal or guessed adoption. Even a
            // successful native command is not Completed until its confirmation is durable.
            var receipt = await MarkUncertain(operation.Id);
            token.ThrowIfCancellationRequested();
            return receipt;
        }
    }

    public Task<GitWorkspaceCreation?> ReadAsync(string repositoryPath, string consumerReference, Guid requestId, CancellationToken token) =>
        WithStorageErrors(async () =>
        {
            ValidateConsumer(consumerReference);
            if (requestId == Guid.Empty) throw new ArgumentException("Нужен непустой RequestId.");
            using var deadline = Deadline(token);
            var (_, key) = await GitRegistryInventory.ResolveAsync(repositoryPath, deadline.Token);
            var stored = await Find(key, consumerReference, requestId, deadline.Token);
            return stored is null ? null : View(stored);
        });

    public Task<GitWorkspaceCreationHistory> HistoryAsync(string repositoryPath, string consumerReference, long after, CancellationToken token) =>
        WithStorageErrors(async () =>
        {
            ValidateConsumer(consumerReference);
            if (after < 0) throw new ArgumentException("after должен быть >= 0.");
            using var deadline = Deadline(token);
            var (_, key) = await GitRegistryInventory.ResolveAsync(repositoryPath, deadline.Token);
            var rows = await db.Creations.AsNoTracking().Where(item => item.RepositoryKey == key && item.ConsumerReference == consumerReference && item.Sequence > after)
                .OrderBy(item => item.Sequence).Take(51).ToArrayAsync(deadline.Token);
            return new GitWorkspaceCreationHistory(rows.Take(50).Select(View).ToArray(), rows.Length > 50 ? rows[49].Sequence : null);
        });

    private Task<StoredGitCreation?> Find(string key, string consumer, Guid requestId, CancellationToken token) =>
        db.Creations.AsNoTracking().SingleOrDefaultAsync(item => item.RepositoryKey == key && item.ConsumerReference == consumer && item.RequestId == requestId, token);

    private static void DemandSame(StoredGitCreation stored, GitWorkspaceCreationPlan plan)
    {
        if (stored.Branch != plan.Branch || stored.WorktreeKey != plan.WorktreeKey || stored.StartCommit != plan.StartCommit)
            throw new InvalidOperationException("RequestId уже использован с другими аргументами. Исходная квитанция сохранена.");
    }

    private static async Task Preflight(string root, string commonKey, GitWorkspaceCreationPlan plan, CancellationToken token)
    {
        if ((await Git(root, ["check-ref-format", "refs/heads/" + plan.Branch], token)).ExitCode != 0)
            throw new ArgumentException("Недопустимое имя новой ветки.");
        if (await Required(root, ["cat-file", "-t", plan.StartCommit], token) != "commit")
            throw new ArgumentException("StartCommit должен указывать на существующий commit этого репозитория, не tag/tree/blob.");
        var reference = await Git(root, ["show-ref", "--verify", "--quiet", "refs/heads/" + plan.Branch], token);
        if (reference.ExitCode == 0) throw new InvalidOperationException("Ветка уже существует. API не присваивает и не перезаписывает её.");
        if (reference.ExitCode != 1) throw new InvalidOperationException("Не удалось проверить отсутствие ветки.");
        foreach (var property in new[] { "remote", "merge", "rebase" })
        {
            var config = await Git(root, ["config", "--get", "branch." + plan.Branch + "." + property], token);
            if (config.ExitCode == 0) throw new InvalidOperationException("Для этого имени уже есть настройки tracking/rebase. API их не меняет; выберите другое имя.");
            if (config.ExitCode != 1) throw new InvalidOperationException("Не удалось проверить настройки новой ветки.");
        }
        plan.DemandUnusedPath();
        var inventory = await GitRegistryInventory.ReadResolvedAsync(root, commonKey, token);
        if (inventory.Resources.Any(item => item.Kind == "Worktree" && plan.WorktreeKey.StartsWith(
            item.Key.EndsWith(Path.DirectorySeparatorChar) ? item.Key : item.Key + Path.DirectorySeparatorChar,
            StringComparison.Ordinal)))
            throw new InvalidOperationException("Новый worktree не должен находиться внутри существующей рабочей копии этого репозитория.");
        if (inventory.Resources.Any(item => item.Kind == "Worktree" && item.Key == plan.WorktreeKey))
            throw new InvalidOperationException("Путь уже зарегистрирован как worktree, даже если каталог отсутствует. Автоматический prune не выполняется.");
    }

    private static async Task Verify(string root, string commonKey, GitWorkspaceCreationPlan plan, CancellationToken token)
    {
        var inventory = await GitRegistryInventory.ReadResolvedAsync(root, commonKey, token);
        var worktree = inventory.Resources.SingleOrDefault(item => item.Kind == "Worktree" && item.Key == plan.WorktreeKey);
        if (worktree is null || !worktree.Exists || worktree.Branch != plan.Branch || worktree.Head != plan.StartCommit || worktree.Prunable)
            throw new InvalidOperationException("Созданный worktree не прошёл проверку.");
        await inventory.VerifyWorktreeAsync(plan.WorktreePath, token);
        if (await Required(root, ["rev-parse", "--verify", "refs/heads/" + plan.Branch], token) != plan.StartCommit ||
            await Required(plan.WorktreePath, ["rev-parse", "--verify", "HEAD"], token) != plan.StartCommit ||
            await Required(plan.WorktreePath, ["symbolic-ref", "--short", "HEAD"], token) != plan.Branch)
            throw new InvalidOperationException("Ветка/HEAD изменились до подтверждения создания.");
        var upstream = await Git(plan.WorktreePath, ["rev-parse", "--verify", "--symbolic-full-name", "@{u}"], token);
        if (upstream.ExitCode == 0 || upstream.ExitCode is not (1 or 128)) throw new InvalidOperationException("Отсутствие upstream не подтверждено.");
        if (await Required(plan.WorktreePath, ["status", "--porcelain=v1", "-z", "--untracked-files=normal", "--ignore-submodules=none"], token) != "")
            throw new InvalidOperationException("Новая рабочая копия не чистая после checkout. Успех не подтверждён.");
    }

    private async Task Evidence(StoredGitCreation operation, string kind, string key, string name, CancellationToken token)
    {
        var evidence = await db.CreationEvidence.SingleOrDefaultAsync(item => item.RepositoryKey == operation.RepositoryKey && item.Kind == kind && item.ResourceKey == key, token);
        if (evidence is null) db.CreationEvidence.Add(new() { RepositoryKey = operation.RepositoryKey, Kind = kind, ResourceKey = key, Name = name, OperationId = operation.Id });
        else { evidence.Name = name; evidence.OperationId = operation.Id; }
    }

    private async Task<GitWorkspaceCreation> MarkUncertain(Guid id)
    {
        db.ChangeTracker.Clear();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await db.Creations.Where(item => item.Id == id && item.State == "Unconfirmed")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, "Uncertain").SetProperty(item => item.Message, UncertainMessage), budget.Token);
        return View(await db.Creations.AsNoTracking().SingleAsync(item => item.Id == id, budget.Token));
    }

    private static FileStream? TryLease(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    private static async Task<string> Required(string root, string[] arguments, CancellationToken token)
    {
        var result = await Git(root, arguments, token);
        if (result.ExitCode != 0) throw new InvalidOperationException("Git не подтвердил требуемое состояние. Проверьте репозиторий и полный SHA.");
        return result.Output;
    }

    private static Task<GitStatusReader.GitResult> Git(string root, string[] arguments, CancellationToken token) =>
        GitStatusReader.GitAsync(root, ["--no-replace-objects", "-c", "core.longpaths=true", .. arguments], token);

    private static GitWorkspaceCreation View(StoredGitCreation item) => new(item.Id, item.RequestId, item.State, item.Message,
        item.Branch, item.WorktreePath, item.StartCommit, DateTimeOffset.FromUnixTimeMilliseconds(item.RecordedAt),
        item.ConfirmedAt is { } confirmed ? DateTimeOffset.FromUnixTimeMilliseconds(confirmed) : null);

    private static async Task<T> WithStorageErrors<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception error) when (error is DbUpdateException or SqliteException)
        { throw new GitCreationUnavailableException("Хранилище квитанций недоступно. Git мог выполниться; не создавайте заново, сохраните исходный RequestId и проверьте квитанцию/репозиторий.", error); }
    }

    private static void ValidateConsumer(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 200) throw new ArgumentException("Нужна заданная авторизующим адаптером ссылка потребителя до 200 символов.");
    }
    private static CancellationTokenSource Deadline(CancellationToken token)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        return deadline;
    }
}
