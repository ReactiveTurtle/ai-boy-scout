using ModuleContracts.GitWorkspaces;

namespace GitWorkspaces;

internal sealed record GitWorkspaceCreationPlan(string Branch, string DirectoryName, string StartCommit,
    string ContainerPath, string WorktreePath, string WorktreeKey)
{
    internal static GitWorkspaceCreationPlan From(string root, CreateGitWorkspace request)
    {
        if (request.RequestId == Guid.Empty) throw new ArgumentException("Нужен непустой RequestId; не меняйте его при повторе.");
        if (string.IsNullOrWhiteSpace(request.Branch) || request.Branch.Length > 200 || request.Branch == "HEAD" ||
            request.Branch.StartsWith('-') || request.Branch.StartsWith("refs/", StringComparison.Ordinal))
            throw new ArgumentException("Укажите короткое имя новой локальной ветки, не HEAD/ref/опцию Git.");
        var name = request.DirectoryName;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name != name.Trim() || name.EndsWith('.') ||
            name is "." or ".." || name.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character)))
            throw new ArgumentException("Имя каталога должно быть одним безопасным сегментом до 100 символов, без пути и конечных точек/пробелов.");
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]))
            throw new ArgumentException("Зарезервированное имя устройства нельзя использовать для worktree.");
        if (request.StartCommit is null || request.StartCommit.Length is not (40 or 64) || !request.StartCommit.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Нужен полный SHA commit (40 или 64 hex-символа), не ref/сокращение/HEAD.");
        var parent = Path.GetDirectoryName(root) ?? throw new ArgumentException("Нельзя вычислить соседний корень worktree для этого репозитория.");
        var container = Path.Combine(parent, Path.GetFileName(root) + "-worktrees");
        var path = GitRegistryInventory.NormalizePath(Path.Combine(container, name));
        return new(request.Branch, name, request.StartCommit.ToLowerInvariant(), container, path, GitRegistryInventory.PathKey(path));
    }

    internal static void DemandPlainAncestors(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Создание через symlink/junction/reparse-point отключено. Существующие данные не менялись.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal void DemandUnusedPath()
    {
        DemandPlainAncestors(WorktreePath);
        try { _ = File.GetAttributes(WorktreePath); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new InvalidOperationException("Путь worktree уже существует. Перезапись/присвоение существующего каталога запрещены.");
    }
}
