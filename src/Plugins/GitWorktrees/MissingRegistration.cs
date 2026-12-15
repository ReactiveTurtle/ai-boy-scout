using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

internal sealed record MissingRegistrationSnapshot(string AdminDirectory, string Identity, IReadOnlyDictionary<string, byte[]> Files);

internal static class MissingRegistration
{
    // Read-only UI evidence, never authority to remove. The mutation repeats DemandAbsent.
    internal static bool AbsenceConfirmed(string directory)
    {
        try { DemandAbsent(directory); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return false; }
    }
    internal static void DemandAbsent(string directory)
    {
        directory = PluginGit.Address(directory);
        if (directory.StartsWith("\\\\", StringComparison.Ordinal)) throw new InvalidOperationException("Для сетевого пути отсутствие папки не подтверждено; регистрацию нужно проверить вручную.");
        var root = Path.GetPathRoot(directory)!;
        var drive = new DriveInfo(root);
        if (!drive.IsReady || drive.DriveType == DriveType.Network) throw new InvalidOperationException("Диск недоступен или сетевой. Это не подтверждение удаления папки.");
        // Exists() is false for inaccessible/dangling links as well: inspect the
        // ancestors themselves before treating a not-found leaf as absence.
        for (string? current = directory; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Отсутствующий путь проходит через symlink/junction. Сначала восстановите доступ; регистрация сохранена.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        try { _ = File.GetAttributes(directory); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Нет доступа к пути. Нельзя считать папку отсутствующей и убирать регистрацию."); }
        throw new InvalidOperationException("По пути уже есть файл или папка. Очистка регистрации не будет удалять их.");
    }

    internal static async Task<MissingRegistrationSnapshot> Capture(string root, string common, Remove request, CancellationToken token)
    {
        if (!request.CleanupMissing || request.IncludeIgnored) throw new ArgumentException("Укажите только явную очистку отсутствующей регистрации, без удаления игнорируемых файлов.");
        DemandAbsent(request.Directory);
        var inventory = await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token);
        var records = inventory.Split("\0\0", StringSplitOptions.RemoveEmptyEntries).Select(record => record.Split('\0', StringSplitOptions.RemoveEmptyEntries)).ToArray();
        var index = Array.FindIndex(records, fields => fields.Length > 0 && fields[0].StartsWith("worktree ") && PluginGit.Same(fields[0][9..], request.Directory));
        if (index <= 0) throw new InvalidOperationException("Нужна существующая дополнительная регистрация worktree; основную убирать нельзя.");
        var row = records[index];
        if (row.Any(field => field == "locked" || field.StartsWith("locked "))) throw new InvalidOperationException("Регистрация заблокирована Git worktree lock. Блокировка не снимается автоматически.");
        var head = row.FirstOrDefault(field => field.StartsWith("HEAD "))?[5..];
        var branch = row.FirstOrDefault(field => field.StartsWith("branch refs/heads/"))?[18..];
        if (head != request.ExpectedHead || branch != request.ExpectedBranch || head is null || head.All(character => character == '0')) throw new InvalidOperationException("HEAD/ветка регистрации изменились или не подтверждены; обновите список.");
        if (branch is not null && await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + branch], token) != head)
            throw new InvalidOperationException("Локальная ветка регистрации отсутствует или изменилась. Сначала сохраните её историю; регистрация оставлена.");
        if (branch is null && string.IsNullOrWhiteSpace(await PluginGit.Required(root, ["for-each-ref", "--contains=" + head, "--format=%(refname)", "refs/heads/"], token)))
            throw new InvalidOperationException("Detached HEAD не сохранён в локальной ветке. Сначала сохраните его историю; регистрация оставлена.");

        var registered = Path.Combine(PluginGit.Address(common), "worktrees"); PluginGit.DemandPlain(registered);
        var matches = new List<string>();
        var admins = Directory.EnumerateDirectories(registered).Take(2001).ToArray();
        if (admins.Length > 2000) throw new InvalidOperationException("Слишком много регистраций; неполный список не используется.");
        foreach (var admin in admins)
        {
            PluginGit.DemandPlain(admin);
            var backlink = Path.Combine(admin, "gitdir"); PluginGit.DemandPlain(backlink);
            if (!File.Exists(backlink)) continue;
            if (new FileInfo(backlink).Length > 65536) throw new InvalidOperationException("Служебный путь Git слишком велик; запись не очищается.");
            var path = (await File.ReadAllTextAsync(backlink, token)).Trim();
            if (Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase) && PluginGit.Same(Path.GetDirectoryName(path)!, request.Directory)) matches.Add(admin);
        }
        if (matches.Count != 1) throw new InvalidOperationException("Не найдена единственная служебная запись нужного worktree. Автоматическая очистка запрещена.");
        var selected = matches[0];
        var staged = await PluginGit.Run(root, ["--git-dir=" + selected, "--work-tree=" + request.Directory, "diff-index", "--cached", "--quiet", head, "--"], token);
        if (staged.Code != 0) throw new InvalidOperationException("Индекс отсутствующего worktree содержит изменения или не читается. Сначала восстановите доступ к копии; регистрация сохранена.");
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal); var directories = new Stack<string>(); directories.Push(selected);
        long bytes = 0; var entries = 0;
        while (directories.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 4096) throw new InvalidOperationException("Слишком много служебных файлов worktree; очистка не выполняется.");
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Служебные файлы содержат symlink/junction; очистка запрещена.");
                var relative = Path.GetRelativePath(selected, entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (relative.StartsWith("rebase-", StringComparison.OrdinalIgnoreCase) || relative.Equals("sequencer", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("В метаданных есть незавершённая Git-операция; регистрация оставлена.");
                    directories.Push(entry); continue;
                }
                if (relative.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("refs/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("refs\\", StringComparison.OrdinalIgnoreCase) || relative.ToUpperInvariant() is "MERGE_HEAD" or "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "REBASE_HEAD" or "BISECT_LOG" or "BISECT_START") throw new InvalidOperationException("Метаданные заняты или содержат незавершённую Git-операцию; регистрация оставлена.");
                if (new FileInfo(entry).Length > 64 * 1024 * 1024 - bytes) throw new InvalidOperationException("Метаданные больше 64 МиБ; неполный архив не используется.");
                var content = await File.ReadAllBytesAsync(entry, token); bytes += content.Length;
                if (bytes > 64 * 1024 * 1024) throw new InvalidOperationException("Метаданные изменились и превысили лимит; очистка остановлена.");
                files.Add(relative.Replace('\\', '/'), content);
            }
        }
        var identity = new StringBuilder(PluginGit.Address(selected)).Append('\0').Append(Directory.GetCreationTimeUtc(selected).Ticks);
        foreach (var file in files) identity.Append('\0').Append(file.Key).Append('\0').Append(Convert.ToHexString(SHA256.HashData(file.Value)));
        return new(selected, PluginGit.Digest(identity.ToString()), files);
    }

    internal static string ArchivePath(string data, Guid requestId) => Path.Combine(data, "registration-backups", requestId.ToString("N") + ".zip");
    internal static async Task<string> Archive(string data, Guid requestId, MissingRegistrationSnapshot snapshot, CancellationToken token)
    {
        var file = ArchivePath(data, requestId); PluginGit.DemandPlain(file); Directory.CreateDirectory(Path.GetDirectoryName(file)!); PluginGit.DemandPlain(file);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                    foreach (var value in snapshot.Files)
                    { await using var entry = archive.CreateEntry(value.Key, CompressionLevel.Fastest).Open(); await entry.WriteAsync(value.Value, token); }
                stream.Flush(true);
            }
            File.Move(temporary, file); return file;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
