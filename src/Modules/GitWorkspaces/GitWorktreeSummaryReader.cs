using System.Collections.Concurrent;
using System.Globalization;
using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed class GitWorktreeSummaryReader : IGitWorktreeSummaryReader
{
    private readonly ConcurrentDictionary<string, Lazy<Task<GitWorktreeListing>>> active = new(StringComparer.Ordinal);

    public async Task<GitWorktreeListEntry> ReadWorktreeAsync(string repositoryPath, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("Нужен абсолютный корень worktree.");
        var key = GitRegistryInventory.PathKey(GitRegistryInventory.NormalizePath(directory));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var inventory = await GitRegistryInventory.ReadAsync(repositoryPath, deadline.Token);
        var tree = inventory.Resources.SingleOrDefault(row => row.Kind == "Worktree" && row.Key == key)
            ?? throw new ArgumentException("Путь не зарегистрирован в репозитории.");
        var branches = await ReadBranches(inventory.RepositoryPath, deadline.Token);
        var result = await ReadOne(inventory, tree, branches, deadline.Token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<GitWorktreeListing> ReadAsync(string repositoryPath, CancellationToken token)
    {
        var root = GitRegistryInventory.NormalizePath(repositoryPath);
        var key = GitRegistryInventory.PathKey(root);
        var read = active.GetOrAdd(key, _ => new(() => Start(root, key), LazyThreadSafetyMode.ExecutionAndPublication));
        return await read.Value.WaitAsync(token); // A departing observer must not cancel another observer's shared read.
    }

    private Task<GitWorktreeListing> Start(string root, string key)
    {
        var task = ReadCoreAsync(root);
        _ = task.ContinueWith(completed => { _ = completed.Exception; active.TryRemove(key, out _); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private static async Task<GitWorktreeListing> ReadCoreAsync(string repository)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var inventory = await GitRegistryInventory.ReadAsync(repository, deadline.Token);
        var branches = await ReadBranches(inventory.RepositoryPath, deadline.Token);
        var trees = inventory.Resources.Where(row => row.Kind == "Worktree").ToArray();
        var results = new ConcurrentDictionary<string, GitWorktreeListEntry>(StringComparer.Ordinal);
        try
        {
            await Parallel.ForEachAsync(trees, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = deadline.Token }, async (tree, ct) =>
                results[tree.Key] = await ReadOne(inventory, tree, branches, ct));
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* Keep completed observations; remaining rows are explicitly unknown. */ }
        return new(inventory.RepositoryPath, DateTimeOffset.UtcNow, trees.Select(tree => results.GetValueOrDefault(tree.Key) ??
            Entry(tree, Unknown("Unavailable", "Проверка не завершилась вовремя. Обновите список.", null))).ToArray());
    }

    private static async Task<Dictionary<string, BranchInfo>> ReadBranches(string repository, CancellationToken token)
    {
        var metadata = await GitStatusReader.GitAsync(repository,
            ["for-each-ref", "--format=%(refname)%00%(upstream)%00%(objectname)%00%(committerdate:iso-strict)", "refs/heads/"], token);
        if (metadata.ExitCode != 0) throw new InvalidOperationException("Не удалось прочитать сведения о ветках.");
        return metadata.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0'))
            .ToDictionary(fields => fields.Length == 4 ? fields[0][11..] : throw new InvalidDataException("Некорректные сведения о ветках."),
                fields => new BranchInfo(fields[1], fields[2], ParseDate(fields[3])), StringComparer.Ordinal);
    }

    private static async Task<GitWorktreeListEntry> ReadOne(GitRegistryInventory inventory, ObservedGitResource tree,
        IReadOnlyDictionary<string, BranchInfo> branches, CancellationToken token)
    {
        if (!Directory.Exists(tree.Name)) return Entry(tree with { Exists = false }, Unknown("MissingDirectory", "Директория отсутствует или недоступна.", false));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        bool? accessible = null;
        try
        {
            var ct = deadline.Token;
            await VerifyWorktreeAsync(inventory, tree.Name, ct); accessible = true;
            var status = await GitStatusReader.GitAsync(tree.Name,
                ["-c", "core.longpaths=true", "status", "--porcelain=v2", "--branch", "--ahead-behind", "-z", "--untracked-files=all", "--ignore-submodules=none", "--renames"], ct);
            // Git may exit successfully after skipping inaccessible directories.
            // Never turn a partial observation into an authoritative clean/count.
            if (status.ExitCode != 0) throw new InvalidOperationException("Git status недоступен.");
            var (headers, count, conflicts) = ParseStatus(status.Output, status.Error);
            var rawHead = headers.GetValueOrDefault("branch.oid") ?? throw new InvalidDataException("HEAD отсутствует в status.");
            var head = rawHead == "(initial)" ? null : rawHead;
            var branch = headers.GetValueOrDefault("branch.head") is { } label && label != "(detached)" ? label : null;
            if (head != Head(tree.Head) || branch != tree.Branch)
                return Entry(tree, Unknown("ChangedDuringRead", "Ветка или HEAD изменились во время чтения. Обновите список.", true));
            var info = branch is null ? null : branches.GetValueOrDefault(branch);
            var upstream = info?.Upstream is { Length: > 0 } configured ? ShortRef(configured) : headers.GetValueOrDefault("branch.upstream");
            long? ahead = null, behind = null;
            if (headers.TryGetValue("branch.ab", out var ab))
            {
                var (a, b) = ParseCounts(ab);
                if (upstream is not null) { ahead = a; behind = b; }
            }
            var upstreamState = head is null ? "Unborn" : branch is null ? "Detached" : upstream is null ? "None" : ahead is null ? "Missing" : "Ready";
            DateTimeOffset? lastCommit = null;
            if (head is not null)
            {
                if (info?.Head == head) lastCommit = info.Date;
                else
                {
                    var date = await GitStatusReader.GitAsync(tree.Name, ["show", "--no-show-signature", "-s", "--format=%cI", head, "--"], ct);
                    if (date.ExitCode == 0) lastCommit = ParseDate(date.Output);
                }
            }
            return Entry(tree, new("Ready", null, true, count > 0, count, conflicts, upstream, upstreamState, ahead, behind, lastCommit, DateTimeOffset.UtcNow));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Entry(tree, Unknown("Unavailable", error is OperationCanceledException ? "Проверка Git не завершилась вовремя."
                : "Не удалось прочитать Git-состояние. Проверьте доступ и обновите список.", accessible));
        }
    }

    private static async Task VerifyWorktreeAsync(GitRegistryInventory inventory, string path, CancellationToken token)
    {
        // Read both independent identity fields in one Git process, still before status.
        var identity = await GitStatusReader.GitAsync(path,
            ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir"], token);
        if (identity.ExitCode != 0) throw new InvalidOperationException("Git-реестр недоступен. Проверьте каталог и установленный Git.");
        var fields = identity.Output.Split('\n');
        if (fields.Length != 2)
        {
            // Paths may contain newlines. Never guess where one identity ends and the next begins.
            await inventory.VerifyWorktreeAsync(path, token);
            return;
        }
        var root = GitRegistryInventory.NormalizePath(fields[0].TrimEnd('\r'));
        var common = GitRegistryInventory.NormalizePath(fields[1].TrimEnd('\r'));
        if (GitRegistryInventory.PathKey(root) != GitRegistryInventory.PathKey(path) || GitRegistryInventory.PathKey(common) != inventory.RepositoryKey)
            throw new InvalidOperationException("Путь больше не является worktree указанного репозитория.");
    }

    private static (Dictionary<string, string> Headers, int Count, bool Conflicts) ParseStatus(string output, string error)
    {
        if (!string.IsNullOrWhiteSpace(error)) throw new InvalidDataException("Git status сообщил о возможном неполном чтении.");
        var headers = new Dictionary<string, string>(StringComparer.Ordinal); var count = 0; var conflicts = false;
        var records = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            if (record.StartsWith("# ", StringComparison.Ordinal))
            {
                var separator = record.IndexOf(' ', 2); if (separator < 0 || !headers.TryAdd(record[2..separator], record[(separator + 1)..])) throw new InvalidDataException("Некорректный заголовок status.");
                continue;
            }
            if (record.StartsWith("1 ", StringComparison.Ordinal) || record.StartsWith("? ", StringComparison.Ordinal) || record.StartsWith("u ", StringComparison.Ordinal))
            { count++; conflicts |= record[0] == 'u'; }
            else if (record.StartsWith("2 ", StringComparison.Ordinal))
            { count++; if (++i >= records.Length) throw new InvalidDataException("Неполное переименование в status."); }
            else throw new InvalidDataException("Неизвестный формат status.");
        }
        return (headers, count, conflicts);
    }
    private static (long Ahead, long Behind) ParseCounts(string value)
    {
        var counts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (counts.Length != 2 || !counts[0].StartsWith('+') || !counts[1].StartsWith('-') ||
            !long.TryParse(counts[0][1..], NumberStyles.None, CultureInfo.InvariantCulture, out var ahead) ||
            !long.TryParse(counts[1][1..], NumberStyles.None, CultureInfo.InvariantCulture, out var behind)) throw new InvalidDataException("Некорректные upstream counters.");
        return (ahead, behind);
    }

    private static string? Head(string? value) => string.IsNullOrEmpty(value) || value.All(character => character == '0') ? null : value;
    private static DateTimeOffset? ParseDate(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    private static string ShortRef(string value) => value.StartsWith("refs/remotes/", StringComparison.Ordinal) ? value[13..] : value.StartsWith("refs/heads/", StringComparison.Ordinal) ? value[11..] : value;
    private static GitWorktreeSummary Unknown(string state, string message, bool? accessible) => new(state, message, accessible, null, null, null, null, "Unknown", null, null, null, DateTimeOffset.UtcNow);
    private static GitWorktreeListEntry Entry(ObservedGitResource tree, GitWorktreeSummary summary) => new(tree.Name, tree.Exists, Head(tree.Head), tree.Branch, tree.IsMainWorktree, tree.Locked, tree.Prunable, summary);
    private sealed record BranchInfo(string Upstream, string Head, DateTimeOffset? Date);
}
