using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32.SafeHandles;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record GitLockView(string State, string? Path, string Message, string? Snapshot = null, DateTimeOffset? CheckedAt = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClearGitLock(Guid RequestId, string Snapshot, bool ConfirmGitStopped);
// One owner-wide lane, no waiting queue or unbounded filesystem/process scans.
public sealed class GitLockAdmission : IDisposable
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    public void Dispose() => Gate.Dispose();
}

public sealed class GitLockRepair(RemovalQueueStore store, IPluginProjectContext projects, IServiceProvider services, GitLockAdmission admission)
{
    private QueuedRemoval Job(Guid projectId, Guid id) => store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == id) ?? throw new KeyNotFoundException();
    private static void DemandRepair(QueuedRemoval job)
    {
        if (!ArchivedRemoval.BeforeDeletionRepair(job) || !ArchivedRemoval.CanRetryPermanent(job))
            throw new InvalidOperationException("Проверка Git-lock доступна у остановленного удаления до начала мутации, без ожидающего решения или остановки процесса. Unknown сначала требует проверки исхода.");
    }
    private async Task<string> DemandIdentity(QueuedRemoval job, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", job.ProjectId) ||
            (await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(job.ProjectId, token)).Contains("git-worktrees"))
            throw new InvalidOperationException("Плагин выключен или недоступен для этого проекта.");
        var root = await projects.RepositoryAsync(job.ProjectId, token);
        if (!PluginGit.Same(root, job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common))
            throw new InvalidOperationException("Репозиторий проекта изменился; прежнее согласие не относится к новому адресу.");
        var guard = await UnavailableWorktree.Guard(root, job.Common, job.Request, store.DataDirectory, token);
        if (guard.Identity != job.Identity) throw new InvalidOperationException("Worktree/регистрация пересозданы; прежнее согласие не действует.");
        return Path.Combine(guard.Admin, "index.lock");
    }
    private string Data(QueuedRemoval job)
    {
        var path = Path.Combine(PluginGit.DataDirectory(job.Common, "git-worktrees/" + job.ProjectId.ToString("N")), "git-lock-repair", job.Request.RequestId.ToString("N"));
        UnavailableWorktree.Plain(path); return path;
    }
    public async Task<GitLockView> Read(Guid projectId, Guid id, CancellationToken token)
    {
        if (!await admission.Gate.WaitAsync(0, token)) throw new InvalidOperationException("Уже выполняется проверка/очистка Git-lock. Повторите после её завершения.");
        try
        {
            var job = Job(projectId, id); DemandRepair(job);
            var path = await DemandIdentity(job, token);
            try
            {
                using var file = NativeGitLock.Open(path, false);
                var snapshot = NativeGitLock.Snapshot(file, job.Identity, token);
                await DemandIdentity(job, token); DemandRepair(Job(projectId, id));
                return new("Unconfirmed", path, "Файл доступен на момент проверки. Это не доказывает, что Git завершён: lock может защищать ещё работающую операцию. Очистка допустима только после вашей проверки завершения Git.", snapshot, DateTimeOffset.UtcNow);
            }
            catch (FileNotFoundException) { return new("Missing", path, "index.lock отсутствует. Можно нажать «Повторить»; перед удалением снова проверим Git.", CheckedAt: DateTimeOffset.UtcNow); }
            catch (Win32Exception error) when (error.NativeErrorCode is 32 or 33)
            { return new("Busy", path, "Файл занят другим процессом. Дождитесь окончания Git или закройте связанную программу самостоятельно, затем повторите проверку. Очистка не разрешена."); }
            catch (InvalidOperationException error) { return new("Unsafe", path, error.Message); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or PlatformNotSupportedException)
            { return new("Unavailable", path, "Не удалось безопасно проверить lock: " + error.Message + " Восстановите доступ и повторите проверку; файл не удалялся."); }
        }
        finally { admission.Gate.Release(); }
    }
    public Task<PluginReceipt?> Receipt(Guid projectId, Guid id, Guid commandId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var data = Data(Job(projectId, id)); UnavailableWorktree.Plain(Path.Combine(data, commandId.ToString("N") + ".json"));
        return Task.FromResult(MutationJournal.Read(data, commandId));
    }
    public async Task<PluginReceipt> Clear(Guid projectId, Guid id, ClearGitLock request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || !request.ConfirmGitStopped || request.Snapshot is not { Length: 64 } || !request.Snapshot.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Нужны RequestId, исходный снимок lock и явное подтверждение завершения Git.");
        if (!await admission.Gate.WaitAsync(0, token)) throw new InvalidOperationException("Уже выполняется проверка/очистка Git-lock. Повторите после её завершения.");
        try
        {
            var job = Job(projectId, id); var data = Data(job);
            var payload = new JsonObject { ["removalId"] = id, ["request"] = WorktreeJson.Node(request) };
            // Exact replay only reads the ORIGINAL receipt, even if a new lock now exists.
            if (await Receipt(projectId, id, request.RequestId, token) is not null)
                return await MutationJournal.Execute(data, request.RequestId, payload, _ => throw new InvalidOperationException("Исходный lock не удаляется повторно."), token, WorktreeJson.Options);
            DemandRepair(job);
            PluginReceipt? receipt = null;
            await services.GetRequiredService<IPluginWorktreeMutations>().ExecuteAsync(new(projectId, request.RequestId, job.Repository, job.Request.Directory), async ct =>
            {
                DemandRepair(Job(projectId, id));
                var path = await DemandIdentity(job, ct);
                await projects.DemandIdleAsync(projectId, job.Request.Directory, ct);
                // Open the file itself exclusively, without following a final reparse point.
                // Delete by THIS handle, not by a path that could refer to a replacement.
                using var file = NativeGitLock.Open(path, true);
                if (NativeGitLock.Snapshot(file, job.Identity, ct) != request.Snapshot)
                    throw new InvalidOperationException("Lock изменился после проверки. Он не удалён; проверьте новый файл и подтвердите заново.");
                receipt = await MutationJournal.Execute(data, request.RequestId, payload, async mutationToken =>
                {
                    await DemandIdentity(job, mutationToken); DemandRepair(Job(projectId, id));
                    await projects.DemandIdleAsync(projectId, job.Request.Directory, mutationToken);
                    mutationToken.ThrowIfCancellationRequested();
                    NativeGitLock.Delete(file);
                    return new JsonObject { ["removed"] = true, ["path"] = path, ["message"] = "Подтверждённый index.lock удалён. Worktree не удалялся; для продолжения нажмите «Повторить»." };
                }, ct, WorktreeJson.Options);
            }, token);
            return receipt ?? throw new InvalidOperationException("Host не подтвердил выполнение очистки lock.");
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException(error.NativeErrorCode is 32 or 33
                ? "index.lock занят другим процессом. Дождитесь окончания Git и повторите проверку; файл не удалялся."
                : "Windows отказала в безопасной очистке index.lock: " + error.Message + ". Восстановите доступ и повторите проверку; обхода прав нет.");
        }
        finally { admission.Gate.Release(); }
    }
}

internal static class NativeGitLock
{
    internal static FileStream Open(string path, bool delete)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Адресная очистка lock поддержана только на Windows.");
        UnavailableWorktree.Plain(Path.GetDirectoryName(path)!);
        var handle = CreateFileW(path, 0x80000000u | (delete ? 0x10000u : 0), 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var code = Marshal.GetLastWin32Error(); handle.Dispose();
            if (code == 2) throw new FileNotFoundException("index.lock отсутствует.", path);
            throw new Win32Exception(code);
        }
        try { DemandPlain(handle); return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }
    private static FileInformation DemandPlain(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((info.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 || info.Links != 1)
            throw new InvalidOperationException("index.lock — ссылка, каталог или файл с несколькими жёсткими ссылками. Очистка запрещена; восстановите обычный служебный файл Git вручную. Цели ссылок не затрагиваются.");
        return info;
    }
    internal static string Snapshot(FileStream file, string identity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var info = DemandPlain(file.SafeFileHandle);
        if (file.Length > 4 * 1024 * 1024) throw new InvalidOperationException("index.lock больше 4 МиБ. Ограниченная проверка не выполнена; очистка в приложении недоступна.");
        file.Position = 0;
        var digest = Convert.ToHexString(SHA256.HashData(file)); token.ThrowIfCancellationRequested();
        return PluginGit.Digest(string.Join("\0", identity, info.Volume, info.IndexHigh, info.IndexLow, info.CreationHigh, info.CreationLow,
            info.WriteHigh, info.WriteLow, info.SizeHigh, info.SizeLow, digest));
    }
    internal static void Delete(FileStream file)
    {
        DemandPlain(file.SafeFileHandle);
        var disposition = new Disposition { DeleteFile = true };
        if (!SetFileInformationByHandle(file.SafeFileHandle, 4, ref disposition, (uint)Marshal.SizeOf<Disposition>())) throw new Win32Exception(Marshal.GetLastWin32Error());
        // Complete the unlink BEFORE recording a Completed receipt. No path-based fallback.
        file.Dispose();
    }
    [StructLayout(LayoutKind.Sequential)] private struct Disposition { [MarshalAs(UnmanagedType.Bool)] public bool DeleteFile; }
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref Disposition information, uint size);
}
