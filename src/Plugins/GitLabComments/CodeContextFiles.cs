using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

internal static class CodeContextFiles
{
    public static async Task<CodeText> Tree(string directory, string path, string sha, CancellationToken token)
    {
        if (!CodeText.SafePath(path) || !CodeText.Sha(sha)) return CodeText.Unknown(path, sha, "Нет безопасного исходного пути или полного SHA.");
        var result = await PluginGit.Run(directory, ["--no-lazy-fetch", "--no-replace-objects", "ls-tree", "-z", "--full-tree", sha, "--", path], token);
        if (result.Code != 0) return CodeText.Unknown(path, sha, "Исходный commit отсутствует локально; fetch не выполнялся.");
        return await Entry(directory, path, sha, result.Output, false, token);
    }
    public static async Task<CodeText> Index(string directory, string path, CancellationToken token)
    {
        var result = await PluginGit.Run(directory, ["ls-files", "--stage", "-z", "--", path], token);
        if (result.Code != 0) return CodeText.Unknown(path, "index", "Индекс не прочитан.");
        return await Entry(directory, path, "index", result.Output, true, token);
    }
    private static async Task<CodeText> Entry(string directory, string path, string revision, string output, bool index, CancellationToken token)
    {
        if (output.Length == 0) return new("Missing", path, revision, null, "Файл отсутствует на этой стороне Git.");
        var rows = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length != 1 || rows[0].Split('\t', 2) is not [var header, var name] || name != path ||
            header.Split(' ') is not ["100644" or "100755", var second, var third])
            return CodeText.Unknown(path, revision, "Это не обычный файл либо путь неоднозначен/конфликтует.");
        var hash = index ? second : third;
        if ((index ? third != "0" : second != "blob") || !CodeText.Sha(hash))
            return CodeText.Unknown(path, revision, "Конфликт, symlink или не обычный Git blob.");
        var size = await PluginGit.Run(directory, ["--no-lazy-fetch", "--no-replace-objects", "cat-file", "-s", hash], token);
        if (size.Code != 0 || !long.TryParse(size.Output.Trim(), out var length) || length > CodeText.MaxBytes)
            return CodeText.Unknown(path, revision, "Git blob недоступен либо превышает 256 КиБ.");
        var blob = await PluginGit.Run(directory, ["--no-lazy-fetch", "--no-replace-objects", "cat-file", "blob", hash], token);
        return blob.Code == 0 ? CodeText.Ready(path, revision, blob.Output) : CodeText.Unknown(path, revision, "Git blob не прочитан.");
    }
    public static async Task<CodeText> Working(string directory, string path, bool tracked, CancellationToken token)
    {
        if (!tracked || !CodeText.SafePath(path)) return CodeText.Unknown(path, "working", "Исходный tracked file не подтверждён; произвольный локальный файл не читается.");
        var full = Path.GetFullPath(Path.Combine(directory, path));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return CodeText.Unknown(path, "working", "Путь вне worktree.");
        PluginGit.DemandPlain(full);
        if (Directory.Exists(full)) return CodeText.Unknown(path, "working", "Вместо файла найден каталог.");
        if (!File.Exists(full)) return new("Missing", path, "working", null, "Tracked file отсутствует в рабочей копии.");
        if (new FileInfo(full).Length > CodeText.MaxBytes) return CodeText.Unknown(path, "working", "Локальный файл превышает 256 КиБ.");
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[CodeText.MaxBytes + 1]; var count = 0;
        while (count < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(count), token); if (read == 0) break; count += read;
        }
        PluginGit.DemandPlain(full);
        return count > CodeText.MaxBytes ? CodeText.Unknown(path, "working", "Файл вырос сверх лимита.")
            : CodeText.Ready(path, "working", CodeText.Utf8.GetString(bytes, 0, count));
    }
}
