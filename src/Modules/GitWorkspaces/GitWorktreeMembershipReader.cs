using System.Threading.RateLimiting;
using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitWorktreeMembershipReader : IGitWorktreeMembershipReader, IAsyncDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<string, Lazy<Task<GitWorktreeMembershipSnapshot>>> pending = new(StringComparer.Ordinal);
    private readonly ConcurrencyLimiter limiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 1, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });
    private readonly CancellationTokenSource stopping = new();
    private Task? disposal;

    public async Task<GitWorktreeMembershipSnapshot> ReadAsync(string repositoryPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(repositoryPath) || repositoryPath.Length > 4096 || !Path.IsPathFullyQualified(repositoryPath))
            throw new ArgumentException("Укажите абсолютный корень репозитория.", nameof(repositoryPath));
        var root = GitRegistryInventory.NormalizePath(repositoryPath);
        var key = GitRegistryInventory.PathKey(root);
        Task<GitWorktreeMembershipSnapshot> operation;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposal is not null, this);
            if (!pending.TryGetValue(key, out var read))
            {
                if (pending.Count >= 17)
                    return Unavailable(root, "Очередь проверки репозиториев заполнена. Последние данные сохранены; повторите чтение позже.");
                read = new(() => ReadSharedAsync(root, key), LazyThreadSafetyMode.ExecutionAndPublication);
                pending.Add(key, read);
            }
            // The singleton tracks the shared task through its full lifetime, even if an observer
            // leaves. Async disposal cancels and awaits every queued/active read before disposal.
            operation = read.Value;
        }
        return await operation.WaitAsync(token);
    }

    private async Task<GitWorktreeMembershipSnapshot> ReadSharedAsync(string root, string key)
    {
        try
        {
            using var lease = await limiter.AcquireAsync(1, stopping.Token);
            if (!lease.IsAcquired) return Unavailable(root, "Очередь проверки репозиториев заполнена. Повторите чтение позже.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var token = deadline.Token;
            Plain(root, directory: true);
            var (repository, common) = await GitRegistryInventory.ResolveAsync(root, token);
            Plain(common, directory: true);
            var identity = RepositoryIdentity(repository);
            if (!Same(identity.Common, common)) throw new InvalidDataException("Корень репозитория изменился во время проверки.");
            var trees = await GitRegistryInventory.ReadWorktreesAsync(repository, token);
            if (trees.Count == 0 || trees.Select(tree => tree.Key).Distinct(StringComparer.Ordinal).Count() != trees.Count)
                throw new InvalidDataException("Git вернул пустой или неоднозначный список регистраций.");
            var supplied = trees.SingleOrDefault(tree => Same(tree.Name, repository));
            if (supplied is null || !supplied.Exists || supplied.Prunable)
                throw new InvalidDataException("Корень репозитория не совпадает с текущей регистрацией.");
            if (!supplied.IsMainWorktree) _ = LinkedIdentity(repository, common);
            var rows = new List<GitWorktreeMembership>(trees.Count);
            foreach (var tree in trees)
            {
                token.ThrowIfCancellationRequested();
                if (tree.IsMainWorktree)
                {
                    rows.Add(new(tree.Name, "MainWorktree", "Основная копия не является linked worktree."));
                    continue;
                }
                try
                {
                    if (!tree.Exists || tree.Prunable) throw new InvalidDataException("Зарегистрированный каталог отсутствует или регистрация устарела.");
                    var first = LinkedIdentity(tree.Name, common);
                    if (first != LinkedIdentity(tree.Name, common)) throw new InvalidDataException("Служебные ссылки worktree изменились во время проверки.");
                    rows.Add(new(tree.Name, "Ready", null));
                }
                catch (Exception error) when (MetadataError(error))
                {
                    rows.Add(new(tree.Name, "Unavailable", "Принадлежность каталога не подтверждена. Проверьте путь и служебные ссылки Git; затем повторите чтение."));
                }
            }
            token.ThrowIfCancellationRequested();
            if (identity != RepositoryIdentity(repository)) throw new InvalidDataException("Корень репозитория изменился во время проверки.");
            return new(repository, "Ready", null, DateTimeOffset.UtcNow, rows);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        { return Unavailable(root, "Проверка регистраций Git не завершилась вовремя. Последние данные сохранены; повторите чтение."); }
        catch (Exception error) when (MetadataError(error) || error is System.ComponentModel.Win32Exception)
        { return Unavailable(root, "Не удалось подтвердить регистрации Git. Проверьте каталог и доступ к Git; повторите чтение."); }
        finally
        {
            lock (sync) pending.Remove(key);
        }
    }

    private static GitIdentity RepositoryIdentity(string root)
    {
        Plain(root, directory: true);
        var marker = Path.Combine(root, ".git");
        var directory = Directory.Exists(marker) ? marker : GitDirectory(root);
        Plain(directory, directory: true);
        var commonFile = Path.Combine(directory, "commondir");
        var common = File.Exists(commonFile) ? Pointer(commonFile, directory) : directory;
        Plain(common, directory: true);
        return new(GitRegistryInventory.PathKey(directory), GitRegistryInventory.PathKey(common), "");
    }

    private static GitIdentity LinkedIdentity(string root, string common)
    {
        Plain(root, directory: true);
        var directory = GitDirectory(root);
        var registrations = Path.Combine(common, "worktrees");
        if (!Same(Path.GetDirectoryName(directory)!, registrations)) throw new InvalidDataException("Gitdir не принадлежит реестру репозитория.");
        Plain(directory, directory: true);
        var actualCommon = Pointer(Path.Combine(directory, "commondir"), directory);
        var backlink = Pointer(Path.Combine(directory, "gitdir"), directory);
        if (!Same(common, actualCommon) || !Same(backlink, Path.Combine(root, ".git")))
            throw new InvalidDataException("Двусторонняя связь worktree с репозиторием не подтверждена.");
        return new(GitRegistryInventory.PathKey(directory), GitRegistryInventory.PathKey(actualCommon), GitRegistryInventory.PathKey(backlink));
    }

    private static string GitDirectory(string root)
    {
        var text = Metadata(Path.Combine(root, ".git"));
        if (!text.StartsWith("gitdir: ", StringComparison.Ordinal)) throw new InvalidDataException("Неизвестный формат .git.");
        return Resolve(text[8..], root);
    }

    private static string Pointer(string file, string parent) => Resolve(Metadata(file), parent);
    private static string Resolve(string text, string parent)
    {
        if (text.Length == 0 || text.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new InvalidDataException("Неоднозначная служебная ссылка Git.");
        return GitRegistryInventory.NormalizePath(Path.GetFullPath(text, parent));
    }

    private static string Metadata(string path)
    {
        Plain(path, directory: false);
        // Fixed-size read, including files that grow after the initial attributes check.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var buffer = new char[8193];
        var length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length == buffer.Length) throw new InvalidDataException("Служебная ссылка Git превышает лимит.");
        return new string(buffer, 0, length).TrimEnd('\r', '\n');
    }

    private static void Plain(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.Directory) != directory) throw new InvalidDataException("Неверный тип служебного пути Git.");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Ссылки и junction не подтверждаются как worktree.");
    }

    private static bool Same(string left, string right) => GitRegistryInventory.PathKey(GitRegistryInventory.NormalizePath(left)) == GitRegistryInventory.PathKey(GitRegistryInventory.NormalizePath(right));
    private static bool MetadataError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException;
    private static GitWorktreeMembershipSnapshot Unavailable(string root, string message) => new(root, "Unavailable", message, null, Array.Empty<GitWorktreeMembership>());
    private sealed record GitIdentity(string Directory, string Common, string Backlink);

    public ValueTask DisposeAsync()
    {
        lock (sync) return new(disposal ??= StopAsync());
    }

    private async Task StopAsync()
    {
        stopping.Cancel();
        var reads = pending.Values.Select(read => read.Value).ToArray();
        try { await Task.WhenAll(reads); }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        finally { limiter.Dispose(); stopping.Dispose(); }
    }
}
