using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

internal sealed record ArchivedEntry(string Path, string Name, bool Directory, bool Link, long Length, long Created, long Modified, int Attributes, string? Hash, string? LinkTarget = null);
internal sealed record UnavailableSnapshot(string Directory, string Admin, string Identity, string Token, IReadOnlyList<ArchivedEntry> Entries, IReadOnlyList<string> Warnings);

internal static class UnavailableWorktree
{
    internal static bool Contains(string parent, string child)
    {
        var prefix = PluginGit.Address(parent); if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        return PluginGit.Same(parent, child) || PluginGit.Address(child).StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
    internal static void DemandLocation(string directory, string root, string common, string dataRoot)
    {
        // A linked worktree may live below the main working directory, but never
        // inside shared Git metadata or the durable queue/archive storage.
        if (Contains(directory, root) || Contains(directory, common) || Contains(common, directory) ||
            Contains(directory, dataRoot) || Contains(dataRoot, directory))
            throw new InvalidOperationException("Нельзя удалять основной репозиторий, его родителя, общую служебную область Git или хранилище архивов.");
    }
    internal static void Plain(string path)
    {
        for (string? current = PluginGit.Address(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Адрес проходит через symlink/junction; цели ссылок не удаляются."); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    internal static async Task<(string Admin, string Identity)> Guard(string root, string common, Remove request, string dataRoot, CancellationToken token)
    {
        root = PluginGit.Address(root); common = PluginGit.Address(common); dataRoot = PluginGit.Address(dataRoot);
        if (!(request.ArchiveUnavailable || request.ArchiveWorktree || request.ArchiveOnly || request.Permanent) || request.CleanupMissing || request.IncludeIgnored) throw new ArgumentException("Нужен отдельный режим работы с копией, без cleanupMissing/includeIgnored.");
        var directory = PluginGit.Address(request.Directory); Plain(directory); Plain(common); Plain(dataRoot);
        if (PluginGit.Same(directory, Path.GetPathRoot(directory)!)) throw new InvalidOperationException("Корень диска удалять нельзя.");
        var drive = new DriveInfo(Path.GetPathRoot(directory)!);
        if (!drive.IsReady || drive.DriveType == DriveType.Network) throw new InvalidOperationException("Диск недоступен или сетевой. Восстановите доступ; удаление не выполняется.");
        if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0) throw new InvalidOperationException("Адрес больше не является папкой worktree.");
        DemandLocation(directory, root, common, dataRoot);
        var inventory = await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token);
        var records = inventory.Split("\0\0", StringSplitOptions.RemoveEmptyEntries).Select(record => record.Split('\0', StringSplitOptions.RemoveEmptyEntries)).ToArray();
        var index = Array.FindIndex(records, fields => fields.Length > 0 && fields[0].StartsWith("worktree ") && PluginGit.Same(fields[0][9..], directory));
        if (index <= 0) throw new InvalidOperationException("Нужна зарегистрированная дополнительная копия этого репозитория; основную/чужую папку удалять нельзя.");
        for (var otherIndex = 0; otherIndex < records.Length; otherIndex++)
        {
            if (otherIndex == index) continue;
            var other = records[otherIndex][0][9..];
            // Git lists the main worktree first. Only that ancestor is allowed;
            // containing another worktree, or nesting under a linked one, is not.
            if (Contains(directory, other) || otherIndex != 0 && Contains(other, directory))
                throw new InvalidOperationException("Путь пересекается с другой рабочей копией: " + other);
        }
        var row = records[index];
        if (row.Any(field => field == "locked" || field.StartsWith("locked "))) throw new InvalidOperationException("Worktree заблокирован Git. Сначала явно снимите блокировку вне удаления.");
        var head = row.FirstOrDefault(field => field.StartsWith("HEAD "))?[5..];
        var branch = row.FirstOrDefault(field => field.StartsWith("branch refs/heads/"))?[18..];
        if (head is null || head.All(c => c == '0') || head != request.ExpectedHead || branch != request.ExpectedBranch) throw new InvalidOperationException("HEAD/ветка регистрации изменились. Требуется новое подтверждение выбранной копии.");
        if (branch is not null && await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + branch], token) != head) throw new InvalidOperationException("Ветка изменилась или не сохранена; сначала сохраните историю.");
        if (branch is null && string.IsNullOrWhiteSpace(await PluginGit.Required(root, ["for-each-ref", "--contains=" + head, "--format=%(refname)", "refs/heads/"], token))) throw new InvalidOperationException("Detached HEAD не сохранён в локальной ветке. Сначала сохраните его историю.");
        var registrations = Path.Combine(common, "worktrees"); Plain(registrations);
        var admins = System.IO.Directory.EnumerateDirectories(registrations).Take(2001).ToArray();
        if (admins.Length > 2000) throw new InvalidOperationException("Слишком много регистраций; неполный каталог не используется.");
        var matches = new List<string>();
        foreach (var admin in admins)
        {
            Plain(admin); var backlink = Path.Combine(admin, "gitdir"); Plain(backlink);
            if (!File.Exists(backlink)) continue;
            if (new FileInfo(backlink).Length > 65536) throw new InvalidOperationException("Служебный путь Git слишком велик.");
            var path = (await File.ReadAllTextAsync(backlink, token)).Trim();
            if (Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase) && PluginGit.Same(Path.GetDirectoryName(path)!, directory)) matches.Add(admin);
        }
        if (matches.Count != 1) throw new InvalidOperationException("Не найдена единственная регистрация выбранной копии; восстановите Git-регистрацию.");
        var selected = PluginGit.Address(matches[0]);
        var commonPointer = Path.Combine(selected, "commondir"); Plain(commonPointer);
        if (new FileInfo(commonPointer).Length > 65536 || !PluginGit.Same(Path.GetFullPath((await File.ReadAllTextAsync(commonPointer, token)).Trim(), selected), common)) throw new InvalidOperationException("Служебная регистрация указывает на другой общий репозиторий.");
        var gitFile = Path.Combine(directory, ".git");
        try
        {
            var attributes = File.GetAttributes(gitFile);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new InvalidOperationException("В папке находится другой репозиторий или ссылка .git. Он не удаляется.");
            if (new FileInfo(gitFile).Length > 65536) throw new InvalidOperationException("Указатель .git не подтверждён.");
            var pointer = (await File.ReadAllTextAsync(gitFile, token)).Trim();
            if (!pointer.StartsWith("gitdir: ", StringComparison.Ordinal) || !PluginGit.Same(Path.GetFullPath(pointer[8..], directory), selected)) throw new InvalidOperationException("Папка указывает на другой Git repository; удаление запрещено.");
        }
        catch (FileNotFoundException) { } // A missing gitfile is precisely the supported unavailable case.
        var identity = PluginGit.Digest(directory + "\0" + System.IO.Directory.GetCreationTimeUtc(directory).Ticks + "\0" + selected + "\0" + System.IO.Directory.GetCreationTimeUtc(selected).Ticks + "\0" + await File.ReadAllTextAsync(Path.Combine(selected, "gitdir"), token));
        return (selected, identity);
    }
    internal static async Task<UnavailableSnapshot> Capture(string root, string common, Remove request, string dataRoot, CancellationToken token)
    {
        var guard = await Guard(root, common, request, dataRoot, token);
        var entries = new List<ArchivedEntry>(); var warnings = new List<string>(); long bytes = 0;
        async Task Walk(string directory, string prefix, bool metadata)
        {
            token.ThrowIfCancellationRequested();
            if (prefix.Count(c => c == '/') > 256) { Warn(prefix + ": слишком глубокая вложенность; поддерево не осмотрено и не будет удаляться рекурсивно."); return; }
            if (entries.Count >= 100000) { Warn("Лимит 100000 записей: оставшаяся часть не осмотрена и не будет удаляться рекурсивно."); return; }
            string[] children;
            try { children = System.IO.Directory.EnumerateFileSystemEntries(directory).Take(100001).ToArray(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Warn(prefix + ": " + error.Message); return; }
            foreach (var child in children)
            {
                token.ThrowIfCancellationRequested();
                if (entries.Count >= 100000) { Warn("Лимит записей: часть содержимого не осмотрена."); return; }
                var name = prefix + "/" + Path.GetFileName(child);
                try
                {
                    var attributes = File.GetAttributes(child); var isDirectory = (attributes & FileAttributes.Directory) != 0; var link = (attributes & FileAttributes.ReparsePoint) != 0;
                    if (!metadata && Path.GetFileName(child).Equals(".git", StringComparison.OrdinalIgnoreCase) && !PluginGit.Same(child, Path.Combine(request.Directory, ".git"))) throw new InvalidOperationException("Внутри worktree обнаружен вложенный Git repository: " + name + ". Он не удаляется.");
                    if (metadata && link) throw new InvalidOperationException("В служебных файлах Git обнаружена недопустимая ссылка: " + name + ". Цель ссылки не затрагивается; восстановите Git metadata вручную и повторите проверку.");
                    if (metadata && Path.GetFileName(child).EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Обнаружен Git-lock: " + name + ". Дождитесь завершения Git и нажмите «Повторить». Если index.lock остался после сбоя, используйте «Проверить Git-lock»; сам файл не доказывает активность или устаревание.");
                    var metadataName = metadata ? name["git-metadata/".Length..] : "";
                    if (metadata && (!isDirectory && (metadataName.Equals("refs", StringComparison.OrdinalIgnoreCase) || metadataName.StartsWith("refs/", StringComparison.OrdinalIgnoreCase)) ||
                        isDirectory && (metadataName.StartsWith("rebase-", StringComparison.OrdinalIgnoreCase) || metadataName.Equals("sequencer", StringComparison.OrdinalIgnoreCase)) ||
                        metadataName.ToUpperInvariant() is "MERGE_HEAD" or "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "REBASE_HEAD" or "BISECT_LOG" or "BISECT_START"))
                        throw new InvalidOperationException("Есть приватные refs или незавершённая Git-операция. Сначала сохраните её историю в локальной ветке и завершите/отмените операцию: " + name);
                    string? hash = null, linkTarget = null; long length = 0;
                    if (link)
                    {
                        linkTarget = (isDirectory ? (FileSystemInfo)new DirectoryInfo(child) : new FileInfo(child)).LinkTarget;
                        if (linkTarget is { Length: > 65536 }) throw new IOException("Адрес ссылки слишком велик: " + name);
                        if (request.Permanent) Warn(name + ": удаляется только сама ссылка, её цель не читается и не удаляется.");
                        else if (string.IsNullOrWhiteSpace(linkTarget)) Warn(name + ": адрес ссылки не сохранён полностью; её цель не читается и не удаляется.");
                        else if (!request.ArchiveWorktree && !request.ArchiveOnly) Warn(name + ": ссылка сохранена только в описании, её цель не читается и не удаляется.");
                    }
                    else if (!isDirectory && !request.Permanent)
                    {
                        length = new FileInfo(child).Length;
                        try
                        {
                            if (length > 20L * 1024 * 1024 * 1024 - bytes) throw new IOException("Лимит архивации 20 ГиБ; файл не сохранён.");
                            await using var stream = new FileStream(child, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token)); bytes += length;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Warn(name + ": " + error.Message); }
                    }
                    entries.Add(new(child, name, isDirectory, link, length, File.GetCreationTimeUtc(child).Ticks, File.GetLastWriteTimeUtc(child).Ticks, (int)attributes, hash, linkTarget));
                    if (isDirectory && !link) await Walk(child, name, metadata);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Warn(name + ": " + error.Message); }
            }
        }
        void Warn(string message) { if (warnings.Count < 100) warnings.Add(message.Length <= 2000 ? message : message[..2000] + "…"); else if (warnings.Count == 100) warnings.Add("Есть дополнительные ошибки; неосмотренные поддеревья не удаляются рекурсивно."); }
        await Walk(request.Directory, "files", false); await Walk(guard.Admin, "git-metadata", true);
        var ordered = entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(Encoding.UTF8.GetBytes(guard.Identity));
        foreach (var entry in ordered) digest.AppendData(JsonSerializer.SerializeToUtf8Bytes(entry, WorktreeJson.General));
        foreach (var warning in warnings) digest.AppendData(Encoding.UTF8.GetBytes(warning));
        return new(request.Directory, guard.Admin, guard.Identity, Convert.ToHexString(digest.GetHashAndReset()), ordered, warnings);
    }
}
