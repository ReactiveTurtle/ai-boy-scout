using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using ModuleContracts.GitWorkspaces;
using GitWorkspaces.Persistence;

namespace GitWorkspaces;

internal sealed class GitWorkspaceRegistry(GitRegistryDbContext db) : IGitWorkspaceRegistry
{
    public Task<GitRegistrySnapshot> ReadAsync(string repositoryPath, string consumerReference, CancellationToken token) =>
        WithStorageErrors(() => ReadCoreAsync(repositoryPath, consumerReference, token));
    public Task<GitResourceConnection> ConnectAsync(string repositoryPath, string consumerReference, ConnectGitResource request, CancellationToken token) =>
        WithStorageErrors(() => ConnectCoreAsync(repositoryPath, consumerReference, request, token));
    public Task<GitConnectionHistory> HistoryAsync(string repositoryPath, string consumerReference, long after, CancellationToken token) =>
        WithStorageErrors(() => HistoryCoreAsync(repositoryPath, consumerReference, after, token));

    private async Task<GitRegistrySnapshot> ReadCoreAsync(string repositoryPath, string consumerReference, CancellationToken token)
    {
        ValidateConsumer(consumerReference);
        using var deadline = Deadline(token);
        var inventory = await GitRegistryInventory.ReadAsync(repositoryPath, deadline.Token);
        var connections = await db.Connections.AsNoTracking()
            .Where(item => item.RepositoryKey == inventory.RepositoryKey && item.ConsumerReference == consumerReference)
            .OrderBy(item => item.Id)
            .Take(GitRegistryInventory.MaxResources + 1).ToArrayAsync(deadline.Token);
        if (connections.Length > GitRegistryInventory.MaxResources)
            throw new InvalidOperationException("Превышен лимит подключений реестра; неполный список не показывается.");
        var saved = connections.ToDictionary(item => (item.Kind, item.ResourceKey));
        var branchKeys = inventory.Resources.Where(item => item.Kind == "Branch").Select(item => item.Key)
            .Concat(connections.Where(item => item.Kind == "Branch").Select(item => item.ResourceKey)).Distinct().ToArray();
        var worktreeKeys = inventory.Resources.Where(item => item.Kind == "Worktree").Select(item => item.Key)
            .Concat(connections.Where(item => item.Kind == "Worktree").Select(item => item.ResourceKey)).Distinct().ToArray();
        var evidence = await (from item in db.CreationEvidence.AsNoTracking()
            join operation in db.Creations.AsNoTracking() on item.OperationId equals operation.Id
            where item.RepositoryKey == inventory.RepositoryKey && operation.State == "Completed" &&
                (operation.ConsumerReference == consumerReference || item.Kind == "Branch" && branchKeys.Contains(item.ResourceKey) ||
                    item.Kind == "Worktree" && worktreeKeys.Contains(item.ResourceKey))
            orderby item.Kind, item.ResourceKey
            select new { item.Kind, item.ResourceKey, item.Name, item.OperationId, operation.StartCommit, operation.ConfirmedAt,
                Own = operation.ConsumerReference == consumerReference }).Take(GitRegistryInventory.MaxResources + 1).ToArrayAsync(deadline.Token);
        if (evidence.Length > GitRegistryInventory.MaxResources) throw new InvalidOperationException("Превышен лимит свидетельств реестра; неполный список не показывается.");
        var created = evidence.ToDictionary(item => (item.Kind, item.ResourceKey), item => new GitResourceCreationEvidence(item.OperationId,
            "GitWorkspaces", item.StartCommit, DateTimeOffset.FromUnixTimeMilliseconds(item.ConfirmedAt!.Value), item.Own));
        GitResourceCreationEvidence? Creation(string kind, string key) => created.GetValueOrDefault((kind, key));
        var resources = inventory.Resources.Select(item => new GitRegistryResource(item.Kind, item.Name, item.Exists,
            item.Head, item.Branch, item.IsMainWorktree, item.Locked, item.Prunable, Creation(item.Kind, item.Key) is null ? "Unknown" : "RecordedModuleCreation",
            saved.TryGetValue((item.Kind, item.Key), out var connection) ? View(connection) : null, Creation(item.Kind, item.Key))).ToList();
        var current = inventory.Resources.Select(item => (item.Kind, item.Key)).ToHashSet();
        resources.AddRange(connections.Where(item => !current.Contains((item.Kind, item.ResourceKey)))
            .Select(item => new GitRegistryResource(item.Kind, item.Name, false, null, null, false, false, false,
                Creation(item.Kind, item.ResourceKey) is null ? "Unknown" : "RecordedModuleCreation", View(item), Creation(item.Kind, item.ResourceKey))));
        var represented = current.Concat(saved.Keys).ToHashSet();
        resources.AddRange(evidence.Where(item => item.Own && !represented.Contains((item.Kind, item.ResourceKey)))
            .Select(item => new GitRegistryResource(item.Kind, item.Name, false, null, null, false, false, false, "RecordedModuleCreation", null,
                Creation(item.Kind, item.ResourceKey))));
        if (resources.Count > GitRegistryInventory.MaxResources)
            throw new InvalidOperationException("Превышен лимит реестра. Неполный список подключений не показывается.");
        return new(inventory.RepositoryPath, inventory.ObservedAt, resources);
    }

    private async Task<GitResourceConnection> ConnectCoreAsync(string repositoryPath, string consumerReference,
        ConnectGitResource request, CancellationToken token)
    {
        ValidateConsumer(consumerReference);
        if (request.RequestId == Guid.Empty) throw new ArgumentException("Нужен непустой RequestId; повторяйте тот же ID и аргументы при неясном результате.");
        var key = GitRegistryInventory.ResourceKey(request.Kind, request.Name);
        using var deadline = Deadline(token);
        var ct = deadline.Token;
        var (root, commonKey) = await GitRegistryInventory.ResolveAsync(repositoryPath, ct);
        // SQLite's default serializable transaction takes the writer reservation before the read.
        // Unique indexes also guard independent hosts sharing this registry database.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var previous = await db.Events.AsNoTracking().SingleOrDefaultAsync(item => item.RepositoryKey == commonKey &&
            item.ConsumerReference == consumerReference && item.RequestId == request.RequestId, ct);
        if (previous is not null)
        {
            var original = await db.Connections.AsNoTracking().SingleAsync(item => item.Id == previous.ConnectionId, ct);
            if (original.Kind != request.Kind || original.ResourceKey != key)
                throw new InvalidOperationException("Этот RequestId уже использован для другого объекта. Исходное подключение сохранено.");
            return View(original); // Receipt of a past connection, NOT a claim that the resource still exists.
        }
        var inventory = await GitRegistryInventory.ReadResolvedAsync(root, commonKey, ct);
        var resource = inventory.Resources.SingleOrDefault(item => item.Kind == request.Kind && item.Key == key);
        if (resource is null || !resource.Exists || resource.Prunable)
            throw new InvalidOperationException("Объект не существует в текущем локальном Git-реестре этого репозитория.");
        if (resource.IsMainWorktree)
            throw new InvalidOperationException("Основную рабочую копию репозитория нельзя подключить как worktree потребителя.");
        if (resource.Kind == "Worktree") await inventory.VerifyWorktreeAsync(resource.Name, ct);
        var connection = await db.Connections.SingleOrDefaultAsync(item => item.RepositoryKey == inventory.RepositoryKey &&
            item.ConsumerReference == consumerReference && item.Kind == request.Kind && item.ResourceKey == key, ct);
        if (connection is null)
        {
            connection = new() { Id = Guid.NewGuid(), RepositoryKey = inventory.RepositoryKey, ConsumerReference = consumerReference,
                Kind = resource.Kind, ResourceKey = resource.Key, Name = resource.Name, ObservedHead = resource.Head,
                ConnectedAt = inventory.ObservedAt.ToUnixTimeMilliseconds() };
            db.Connections.Add(connection);
        }
        db.Events.Add(new() { RepositoryKey = inventory.RepositoryKey, ConsumerReference = consumerReference,
            RequestId = request.RequestId, ConnectionId = connection.Id, RecordedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(connection);
    }

    private async Task<GitConnectionHistory> HistoryCoreAsync(string repositoryPath, string consumerReference, long after, CancellationToken token)
    {
        ValidateConsumer(consumerReference);
        if (after < 0) throw new ArgumentException("after должен быть >= 0.");
        using var deadline = Deadline(token);
        var (_, commonKey) = await GitRegistryInventory.ResolveAsync(repositoryPath, deadline.Token);
        var entries = await (from entry in db.Events.AsNoTracking()
            join connection in db.Connections.AsNoTracking() on entry.ConnectionId equals connection.Id
            where entry.RepositoryKey == commonKey && entry.ConsumerReference == consumerReference && entry.Sequence > after
            orderby entry.Sequence
            select new { entry.Sequence, entry.RequestId, entry.ConnectionId, connection.Kind, connection.Name, entry.RecordedAt })
            .Take(51).ToArrayAsync(deadline.Token);
        return new(entries.Take(50).Select(item => new GitConnectionEvent(item.Sequence, item.RequestId, item.ConnectionId,
            item.Kind, item.Name, DateTimeOffset.FromUnixTimeMilliseconds(item.RecordedAt))).ToArray(), entries.Length > 50 ? entries[49].Sequence : null);
    }

    private static GitResourceConnection View(StoredGitConnection item) => new(item.Id, item.Kind, item.Name,
        "Connected", "Unknown", item.ObservedHead, DateTimeOffset.FromUnixTimeMilliseconds(item.ConnectedAt));

    private static async Task<T> WithStorageErrors<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (Exception error) when (error is DbUpdateException or SqliteException)
        { throw new GitRegistryUnavailableException("Хранилище Git-реестра недоступно. Повторяйте connect с исходным RequestId; Git-объекты не изменялись.", error); }
    }

    private static void ValidateConsumer(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 200)
            throw new ArgumentException("Нужна заданная вызывающим адаптером ссылка потребителя длиной до 200 символов.");
    }

    private static CancellationTokenSource Deadline(CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }
}
