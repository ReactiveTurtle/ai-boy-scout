using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

internal sealed record ArchiveRestorePlan(IReadOnlyList<ArchivedEntry> Entries, WorktreeArchives.StagedPatch Patch, ArchiveBranchHistory? History = null);

public sealed partial class ArchiveCommands
{
    private async Task DemandDestination(QueuedRemoval job, CancellationToken token, ArchiveBranchHistory? history = null)
    {
        var target = PluginGit.Address(job.Request.Directory);
        UnavailableWorktree.Plain(target);
        UnavailableWorktree.DemandLocation(target, job.Repository, job.Common, store.DataDirectory);
        MissingRegistration.DemandAbsent(target);
        var inventory = (await PluginGit.Required(job.Repository, ["worktree", "list", "--porcelain", "-z"], token)).Split("\0\0", StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < inventory.Length; index++)
        {
            var fields = inventory[index].Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var path = fields.Single(value => value.StartsWith("worktree ", StringComparison.Ordinal))[9..];
            if (UnavailableWorktree.Contains(target, path) || index != 0 && UnavailableWorktree.Contains(path, target))
                throw new InvalidOperationException("Прежний путь занят или пересекается с другой рабочей копией. Освободите именно этот адрес; существующие файлы не перезаписываются.");
            if (job.Request.ExpectedBranch is { } branch && fields.Contains("branch refs/heads/" + branch))
                throw new InvalidOperationException("Ветка уже используется другим worktree. Сначала освободите её; другой worktree не изменяется.");
        }
        var head = job.Request.ExpectedHead;
        if (head is null || head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit)) throw new InvalidOperationException("В архиве не подтверждён исходный HEAD.");
        if (job.Request.ExpectedBranch is { } name)
        {
            if (name.StartsWith('-') || (await PluginGit.Run(job.Repository, ["check-ref-format", "refs/heads/" + name], token)).Code != 0)
                throw new InvalidOperationException("Имя исходной ветки не подтверждено.");
            if (await ArchiveBranches.BranchExists(job.Repository, name, token))
            {
                if (await PluginGit.Required(job.Repository, ["rev-parse", "--verify", "refs/heads/" + name], token) != head)
                    throw new InvalidOperationException("Исходная ветка изменилась. Восстановление не сбрасывает ветку.");
            }
            else if (history is null || history.Head != head || history.Branch != name || await ArchiveBranches.HasBranchConfig(job.Repository, name, token))
                throw new InvalidOperationException("Ветка отсутствует и не может быть безопасно создана из этого архива. Проверьте историю и локальные настройки ветки.");
        }
        else if (string.IsNullOrWhiteSpace(await PluginGit.Required(job.Repository, ["for-each-ref", "--contains=" + head, "--format=%(refname)", "refs/heads/"], token)))
            throw new InvalidOperationException("Исходный detached HEAD больше не подтверждён в локальной ветке. Сначала сохраните историю; архив не изменён.");
        await projects.DemandIdleAsync(job.ProjectId, target, token);
    }
    private static string RelativeFile(ArchivedEntry entry)
    {
        if (!entry.Name.StartsWith("files/", StringComparison.Ordinal)) throw new IOException("Неизвестный раздел архива.");
        var name = entry.Name[6..];
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains(':') || Path.IsPathRooted(name) ||
            name.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                part.EndsWith(' ') || part.EndsWith('.') || part.Any(char.IsControl)))
            throw new IOException("Архив содержит небезопасный путь. Восстановление не выполняется: " + entry.Name);
        return name;
    }
    private static async Task VerifyBytes(ZipArchiveEntry entry, string hash, long length, CancellationToken token)
    {
        if (entry.Length != length || hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) throw new IOException("Размер или отпечаток записи ZIP не подтверждён.");
        await using var input = entry.Open();
        if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(input, token)), hash, StringComparison.OrdinalIgnoreCase)) throw new IOException("Содержимое ZIP не прошло проверку SHA256: " + entry.FullName);
    }
    private async Task<ArchiveRestorePlan> PrepareRestore(QueuedRemoval job, WorktreeArchive file, FileStream input, CancellationToken token)
    {
        await DemandDestination(job, token, file.History);
        if (!file.Complete) throw new InvalidOperationException("Нужен проверенный полный архив.");
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 100010) throw new IOException("Слишком много записей ZIP; неполный план восстановления не используется.");
        var names = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var entry in zip.Entries) if (!names.Add(entry.FullName.TrimEnd('/'))) throw new IOException("ZIP содержит повторяющиеся пути.");
        var manifestEntry = zip.GetEntry("manifest.json") ?? throw new IOException("В архиве нет manifest.json.");
        if (manifestEntry.Length > 32 * 1024 * 1024) throw new IOException("Описание архива слишком велико.");
        await using var source = manifestEntry.Open();
        using var manifest = await JsonDocument.ParseAsync(source, cancellationToken: token); var value = manifest.RootElement;
        if (value.GetProperty("projectId").GetGuid() != job.ProjectId || !PluginGit.Same(value.GetProperty("directory").GetString()!, job.Request.Directory) ||
            value.GetProperty("expectedHead").GetString() != job.Request.ExpectedHead || value.GetProperty("expectedBranch").GetString() != job.Request.ExpectedBranch ||
            value.GetProperty("token").GetString() != file.SnapshotToken || value.GetProperty("warnings").GetArrayLength() != 0)
            throw new IOException("Архив не относится к исходному проекту/worktree или не является полным.");
        var entries = value.GetProperty("entries").Deserialize<ArchivedEntry[]>(WorktreeJson.Options) ?? throw new IOException("В архиве нет списка файлов.");
        var patch = value.GetProperty("stagedPatch").Deserialize<WorktreeArchives.StagedPatch>(WorktreeJson.Options) ?? throw new IOException("В архиве нет проверенного staged patch.");
        var history = await VerifyHistory(job, file, value, zip, token);
        if (entries.Length > 100000 || patch.Length < 0 || patch.Length > 20L * 1024 * 1024 * 1024) throw new IOException("Лимиты архива превышены.");
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long length = patch.Length + (history?.Length ?? 0);
        if (length > ArchiveBranches.Limit) throw new IOException("История и staged patch превышают лимит архива.");
        foreach (var entry in entries.Where(item => item.Name.StartsWith("files/", StringComparison.Ordinal)))
        {
            token.ThrowIfCancellationRequested();
            // Never restore the old .git pointer, hooks/config/private refs or old
            // admin directory. Git creates a fresh registration for this exact path.
            if (entry.Name.Equals("files/.git", StringComparison.OrdinalIgnoreCase)) continue;
            var relative = RelativeFile(entry);
            if (!paths.Add(relative) || entry.Link != ((entry.Attributes & (int)FileAttributes.ReparsePoint) != 0)) throw new IOException("ZIP содержит повтор или неподдерживаемый тип файла.");
            if (entry.Link)
            {
                if (string.IsNullOrWhiteSpace(entry.LinkTarget) || entry.LinkTarget.Length > 65536 || entry.LinkTarget.Any(char.IsControl) ||
                    entry.LinkTarget.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) || entry.LinkTarget.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Адрес ссылки не подтверждён: " + relative);
                continue; // Only the literal descriptor exists in ZIP; no target IO.
            }
            var archived = zip.GetEntry(entry.Name + (entry.Directory ? "/" : "")) ?? throw new IOException("Запись отсутствует в ZIP: " + entry.Name);
            if (entry.Directory) continue;
            if (entry.Hash is null || entry.Length < 0 || entry.Length > 20L * 1024 * 1024 * 1024 - length) throw new IOException("Файл не сохранён полностью или превышен лимит20ГиБ.");
            length += entry.Length;
            await VerifyBytes(archived, entry.Hash, entry.Length, token);
        }
        var linkPaths = entries.Where(entry => entry.Link && entry.Name.StartsWith("files/", StringComparison.Ordinal)).Select(RelativeFile).ToArray();
        if (entries.Any(entry => entry.Name.StartsWith("files/", StringComparison.Ordinal) && !entry.Name.Equals("files/.git", StringComparison.OrdinalIgnoreCase) && linkPaths.Any(link =>
            RelativeFile(entry).StartsWith(link + "/", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
            throw new IOException("Архив содержит вложенную запись внутри ссылки. Цели ссылок не восстанавливаются.");
        await VerifyBytes(zip.GetEntry("git-staged.patch") ?? throw new IOException("Нет staged patch."), patch.Hash, patch.Length, token);
        return new(entries, patch, history);
    }
    private async Task Restore(QueuedRemoval job, WorktreeArchive file, ArchiveCommand command, FileStream input, ArchiveRestorePlan plan, CancellationToken token)
    {
        // All ZIP bytes were checked before the mutation marker. A changed target
        // still fails closed immediately before worktree add; no force/overwrite.
        await DemandDestination(job, token, plan.History);
        if (plan.History is not null) await ImportHistory(job, command, input, plan.History, token);
        var configuration = await PluginGit.Required(job.Repository, ["config", "--local", "--list"], token);
        var target = PluginGit.Address(job.Request.Directory);
        var args = new List<string> { "-c", "core.hooksPath=/dev/null", "-c", "submodule.recurse=false", "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-checkout", "--no-guess-remote", "--lock", "--reason", "todograph-archive:" + command.RequestId.ToString("N") };
        if (job.Request.ExpectedBranch is null) args.Add("--detach");
        var recreate = job.Request.ExpectedBranch is { } expectedBranch && !await ArchiveBranches.BranchExists(job.Repository, expectedBranch, token);
        if (recreate)
        {
            if (plan.History is null || await ArchiveBranches.HasBranchConfig(job.Repository, job.Request.ExpectedBranch!, token)) throw new IOException("Ветка не может быть безопасно создана; существующие настройки не меняются.");
            args.AddRange(["-b", job.Request.ExpectedBranch!]);
        }
        args.AddRange(["--", target, recreate ? job.Request.ExpectedHead! : job.Request.ExpectedBranch ?? job.Request.ExpectedHead!]);
        await PluginGit.Required(job.Repository, args.ToArray(), token);
        var gitDirectory = await PluginGit.Required(target, ["rev-parse", "--absolute-git-dir"], token);
        UnavailableWorktree.Plain(gitDirectory);
        if (!UnavailableWorktree.Contains(Path.Combine(job.Common, "worktrees"), gitDirectory) ||
            !PluginGit.Same(await PluginGit.Required(target, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common)) throw new IOException("Новая Git-регистрация не относится к исходному репозиторию.");
        var identity = await WorktreeRemoval.Identity(target, token);
        var index = Path.Combine(gitDirectory, "index");
        await PluginGit.Required(target, ["-c", "core.sparseCheckout=false", "read-tree", job.Request.ExpectedHead!], token, index);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var temporary = Path.Combine(store.DataDirectory, "restore-" + command.RequestId.ToString("N") + ".patch");
        UnavailableWorktree.Plain(temporary);
        try
        {
            if (plan.Patch.Length != 0)
            {
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                await using (var patch = zip.GetEntry("git-staged.patch")!.Open()) await patch.CopyToAsync(output, token);
                await PluginGit.Required(target, ["-c", "core.hooksPath=/dev/null", "apply", "--cached", "--binary", "--whitespace=nowarn", "--", temporary], token, index);
            }
            foreach (var entry in plan.Entries.Where(item => item.Name.StartsWith("files/", StringComparison.Ordinal) && !item.Name.Equals("files/.git", StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                var name = RelativeFile(entry);
                var destination = Path.GetFullPath(name.Replace('/', Path.DirectorySeparatorChar), target);
                if (!UnavailableWorktree.Contains(target, destination)) throw new IOException("Путь выходит за пределы восстанавливаемой папки.");
                UnavailableWorktree.Plain(destination);
                if (entry.Link)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!); UnavailableWorktree.Plain(destination);
                    FileSystemInfo restored = entry.Directory ? Directory.CreateSymbolicLink(destination, entry.LinkTarget!) : File.CreateSymbolicLink(destination, entry.LinkTarget!);
                    if (restored.LinkTarget != entry.LinkTarget || (File.GetAttributes(destination) & FileAttributes.ReparsePoint) == 0)
                        throw new IOException("Не подтверждён восстановленный адрес ссылки: " + name);
                    continue;
                }
                if (entry.Directory) { Directory.CreateDirectory(destination); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); UnavailableWorktree.Plain(destination);
                await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                await using (var content = zip.GetEntry(entry.Name)!.Open()) await content.CopyToAsync(output, token);
                await using (var verify = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous))
                    if (Convert.ToHexString(await SHA256.HashDataAsync(verify, token)) != entry.Hash) throw new IOException("Восстановленные байты не совпадают с архивом: " + name);
                File.SetLastWriteTimeUtc(destination, new DateTime(entry.Modified, DateTimeKind.Utc));
                // Preserve readonly but never apply archived ACLs or executable config.
                if ((entry.Attributes & (int)FileAttributes.ReadOnly) != 0) File.SetAttributes(destination, File.GetAttributes(destination) | FileAttributes.ReadOnly);
            }
            await Demand(job, token);
            if (identity != await WorktreeRemoval.Identity(target, token) || await PluginGit.Required(target, ["rev-parse", "HEAD"], token) != job.Request.ExpectedHead ||
                (job.Request.ExpectedBranch is { } branch ? await PluginGit.Required(target, ["symbolic-ref", "--short", "HEAD"], token) != branch : (await PluginGit.Run(target, ["symbolic-ref", "--quiet", "HEAD"], token)).Code == 0) ||
                configuration != await PluginGit.Required(job.Repository, ["config", "--local", "--list"], token)) throw new IOException("Идентичность, HEAD или сохранность настройки веток после восстановления не подтверждены.");
            await PluginGit.Required(job.Repository, ["worktree", "unlock", "--", target], token);
        }
        finally
        {
            // Only our fixed temporary patch, never rollback/delete a partial worktree.
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
