using System.IO.Compression;
using System.Text.Json;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class ArchiveCommands
{
    private static async Task<ArchiveBranchHistory?> VerifyHistory(QueuedRemoval job, WorktreeArchive file, JsonElement manifest, ZipArchive zip, CancellationToken token)
    {
        if (file.History is not { } history) return null;
        if (history.Head != job.Request.ExpectedHead || history.Branch != job.Request.ExpectedBranch ||
            !manifest.TryGetProperty("gitHistory", out var saved) || saved.Deserialize<ArchiveBranchHistory>(WorktreeJson.Options) != history ||
            !await ArchiveBranches.Verify(zip, history, token)) throw new IOException("Сохранённая история ветки не прошла проверку проекта/HEAD/SHA256.");
        return history;
    }
    private static async Task DemandBranchFree(QueuedRemoval job, ArchiveBranchHistory history, CancellationToken token)
    {
        if (history.Head != job.Request.ExpectedHead || history.Branch != job.Request.ExpectedBranch ||
            (await PluginGit.Run(job.Repository, ["check-ref-format", "refs/heads/" + history.Branch], token)).Code != 0)
            throw new InvalidOperationException("Исходная локальная ветка не подтверждена.");
        if (await ArchiveBranches.BranchExists(job.Repository, history.Branch, token)) throw new InvalidOperationException("Локальная ветка уже существует. Она не перезаписывается.");
        if (await ArchiveBranches.HasBranchConfig(job.Repository, history.Branch, token)) throw new InvalidOperationException("Для этого имени уже есть локальные настройки ветки. Они не перезаписываются.");
        if ((await PluginGit.Required(job.Repository, ["worktree", "list", "--porcelain", "-z"], token)).Split('\0').Contains("branch refs/heads/" + history.Branch))
            throw new InvalidOperationException("Имя ветки занято другой рабочей копией. Она не изменяется.");
    }
    private static async Task<ArchiveBranchHistory> PrepareBranchRestore(QueuedRemoval job, WorktreeArchive file, FileStream input, CancellationToken token)
    {
        if (!file.Complete || file.History is null || file.BranchRestoredAt is not null) throw new InvalidOperationException("Нет доступной истории удалённой ветки.");
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 100011 || zip.Entries.Count(entry => entry.FullName == "git-history.bundle") != 1) throw new IOException("Структура истории ZIP не подтверждена.");
        var entry = zip.GetEntry("manifest.json") ?? throw new IOException("Нет manifest.json.");
        if (entry.Length > 32 * 1024 * 1024) throw new IOException("Описание архива слишком велико.");
        await using var source = entry.Open(); using var manifest = await JsonDocument.ParseAsync(source, cancellationToken: token); var value = manifest.RootElement;
        if (value.GetProperty("projectId").GetGuid() != job.ProjectId || !PluginGit.Same(value.GetProperty("directory").GetString()!, job.Request.Directory) ||
            value.GetProperty("expectedHead").GetString() != job.Request.ExpectedHead || value.GetProperty("expectedBranch").GetString() != job.Request.ExpectedBranch ||
            value.GetProperty("token").GetString() != file.SnapshotToken) throw new IOException("История не относится к исходному проекту/worktree.");
        var history = await VerifyHistory(job, file, value, zip, token) ?? throw new IOException("История ветки отсутствует.");
        await DemandBranchFree(job, history, token); return history;
    }
    private async Task ImportHistory(QueuedRemoval job, ArchiveCommand command, FileStream input, ArchiveBranchHistory history, CancellationToken token)
    {
        var path = Path.Combine(store.DataDirectory, "restore-" + command.RequestId.ToString("N") + ".bundle");
        var created = false;
        UnavailableWorktree.Plain(path);
        try
        {
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true))
            {
                var entry = zip.GetEntry("git-history.bundle") ?? throw new IOException("История отсутствует в ZIP.");
                await VerifyBytes(entry, history.Hash, history.Length, token);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
                created = true;
                await using var source = entry.Open(); await source.CopyToAsync(output, token); await output.FlushAsync(token);
            }
            await Demand(job, token);
            await PluginGit.Required(job.Repository, ["-c", "core.hooksPath=/dev/null", "-c", "transfer.fsckObjects=true", "bundle", "unbundle", path], token);
            await PluginGit.Required(job.Repository, ["cat-file", "-e", history.Head + "^{commit}"], token);
        }
        finally { try { if (created && File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    private async Task RestoreBranch(QueuedRemoval job, ArchiveCommand command, FileStream input, ArchiveBranchHistory history, CancellationToken token)
    {
        await DemandBranchFree(job, history, token); await ImportHistory(job, command, input, history, token);
        await Demand(job, token); await DemandBranchFree(job, history, token);
        await PluginGit.Required(job.Repository, ["-c", "core.hooksPath=/dev/null", "update-ref", "refs/heads/" + history.Branch, history.Head, new string('0', history.Head.Length)], token);
        if (await PluginGit.Required(job.Repository, ["rev-parse", "--verify", "refs/heads/" + history.Branch], token) != history.Head ||
            !string.IsNullOrWhiteSpace(await PluginGit.Required(job.Repository, ["for-each-ref", "--format=%(upstream)", "refs/heads/" + history.Branch], token)))
            throw new IOException("Восстановление ветки без upstream не подтверждено. Новый ref не меняется повторно.");
    }
}
