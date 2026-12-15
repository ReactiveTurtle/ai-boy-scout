namespace GitWorkspaces;

internal sealed record ObservedGitResource(string Kind, string Name, string Key, bool Exists, string? Head,
    string? Branch, bool IsMainWorktree = false, bool Locked = false, bool Prunable = false);

internal sealed record GitRegistryInventory(string RepositoryPath, string RepositoryKey,
    DateTimeOffset ObservedAt, IReadOnlyList<ObservedGitResource> Resources)
{
    internal const int MaxResources = 2000;
    internal static string PathKey(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    internal static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static string ResourceKey(string kind, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 4096) throw new ArgumentException("Укажите имя ветки или абсолютный путь worktree.");
        return kind switch
        {
            "Branch" => name,
            "Worktree" when Path.IsPathFullyQualified(name) => PathKey(NormalizePath(name)),
            _ => throw new ArgumentException("Kind должен быть Branch или Worktree; путь worktree — абсолютным."),
        };
    }

    internal static async Task<GitRegistryInventory> ReadAsync(string repositoryPath, CancellationToken token)
    {
        var (root, commonKey) = await ResolveAsync(repositoryPath, token);
        return await ReadResolvedAsync(root, commonKey, token);
    }

    internal static async Task<(string Root, string CommonKey)> ResolveAsync(string repositoryPath, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(repositoryPath) || !Path.IsPathFullyQualified(repositoryPath) || !Directory.Exists(repositoryPath))
            throw new ArgumentException("Основной каталог репозитория недоступен или задан не абсолютным путём.");
        var root = NormalizePath(await Required(repositoryPath, ["rev-parse", "--show-toplevel"], token));
        if (PathKey(root) != PathKey(NormalizePath(repositoryPath)))
            throw new ArgumentException("Укажите корневой каталог рабочей копии репозитория, не вложенный каталог.");
        var common = NormalizePath(await Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        return (root, PathKey(common));
    }

    internal static async Task<GitRegistryInventory> ReadResolvedAsync(string root, string commonKey, CancellationToken token)
    {
        var branches = await Required(root, ["for-each-ref", "--format=%(refname)%00%(objectname)", "refs/heads/"], token);
        var resources = new List<ObservedGitResource>();
        foreach (var line in branches.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\0');
            if (fields.Length != 2 || !fields[0].StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidOperationException("Git вернул неподдерживаемый список веток.");
            var name = fields[0][11..];
            resources.Add(new("Branch", name, name, true, fields[1], name));
        }
        resources.AddRange(await ReadWorktreesAsync(root, token));
        if (resources.Count > MaxResources) throw new InvalidOperationException($"Больше {MaxResources} Git-объектов. Неполный реестр не показывается.");
        return new(root, commonKey, DateTimeOffset.UtcNow, resources);
    }

    internal static async Task<IReadOnlyList<ObservedGitResource>> ReadWorktreesAsync(string root, CancellationToken token)
    {
        var worktrees = await Required(root, ["worktree", "list", "--porcelain", "-z"], token);
        var resources = new List<ObservedGitResource>();
        var ordinal = 0;
        foreach (var record in worktrees.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || !fields[0].StartsWith("worktree ", StringComparison.Ordinal))
                throw new InvalidOperationException("Git вернул неподдерживаемый список worktree.");
            var path = NormalizePath(fields[0][9..]);
            var head = fields.FirstOrDefault(field => field.StartsWith("HEAD ", StringComparison.Ordinal))?[5..];
            var branch = fields.FirstOrDefault(field => field.StartsWith("branch refs/heads/", StringComparison.Ordinal))?[18..];
            resources.Add(new("Worktree", path, PathKey(path), Directory.Exists(path), head, branch,
                ordinal++ == 0, fields.Any(field => field == "locked" || field.StartsWith("locked ", StringComparison.Ordinal)),
                fields.Any(field => field == "prunable" || field.StartsWith("prunable ", StringComparison.Ordinal))));
        }
        if (resources.Count > MaxResources) throw new InvalidOperationException($"Больше {MaxResources} Git-объектов. Неполный реестр не показывается.");
        return resources;
    }

    internal async Task VerifyWorktreeAsync(string path, CancellationToken token)
    {
        var actualRoot = NormalizePath(await Required(path, ["rev-parse", "--show-toplevel"], token));
        var common = NormalizePath(await Required(path, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        if (PathKey(actualRoot) != PathKey(path) || PathKey(common) != RepositoryKey)
            throw new InvalidOperationException("Путь больше не является worktree указанного репозитория.");
    }

    private static async Task<string> Required(string directory, string[] arguments, CancellationToken token)
    {
        var result = await GitStatusReader.GitAsync(directory, arguments, token);
        if (result.ExitCode != 0) throw new InvalidOperationException("Git-реестр недоступен. Проверьте каталог и установленный Git.");
        return result.Output;
    }
}
