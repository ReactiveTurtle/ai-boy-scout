using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record DirectoryUser(int Pid, DateTimeOffset? StartedAt, string? Name, string? Executable, string? Error, bool DiagnosticProcess);
public sealed record DirectoryUsersResult(string State, DateTimeOffset? CheckedAt, IReadOnlyList<DirectoryUser> Processes, string Message);

public sealed class DirectoryUsers(RemovalQueueStore store, IPluginProjectContext projects)
{
    public async Task<DirectoryUsersResult> Read(Guid projectId, Guid requestId, CancellationToken token)
    {
        var job = store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == requestId) ?? throw new KeyNotFoundException();
        if (job.State is not ("AwaitingDecision" or "AwaitingDelivery" or "Deferred") || job.Archive is not { DeletionStarted: true } || job.Archive.DecisionKind != "partial" && job.State != "Deferred")
            throw new InvalidOperationException("Диагностика доступна для оставшейся папки частичного архивного удаления. Обновите состояние операции.");
        var root = await projects.RepositoryAsync(projectId, token);
        await DemandIdentity();
        // Await the native call: cancellation never abandons work in an unloadable generation.
        var result = await Task.Run(() => WindowsDirectoryUsers.Read(job.Request.Directory, token), token);
        await DemandIdentity();
        return result;

        async Task DemandIdentity()
        {
            if (!PluginGit.Same(await projects.RepositoryAsync(projectId, token), job.Repository) || !PluginGit.Same(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token), job.Common))
                throw new InvalidOperationException("Репозиторий проекта изменился. Прежняя диагностика не относится к новому адресу.");
            var current = await UnavailableWorktree.Guard(root, job.Common, job.Request, store.DataDirectory, token);
            if (current.Identity != job.Identity) throw new InvalidOperationException("Папка или регистрация пересозданы. Старый список процессов не относится к новой копии.");
        }
    }
}

internal static class WindowsDirectoryUsers
{
    internal static DirectoryUsersResult Read(string path, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return new("Unsupported", null, [], "Диагностика владельцев каталога проверена только на Windows x64. Закройте связанные с этой копией программы вручную и повторите проверку удаления.");
        try
        {
            // No DELETE/terminate access, no recursive enumeration, no elevation. Class47
            // is reserved by Windows: unsupported/errors must never become an empty success.
            using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var ids = Query(handle); var users = new List<DirectoryUser>();
            foreach (var id in ids)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var process = Process.GetProcessById(id);
                    var started = new DateTimeOffset(process.StartTime.ToUniversalTime());
                    var name = process.ProcessName; string? executable = null; string? error = null;
                    try { executable = process.MainModule?.FileName; }
                    catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or NotSupportedException) { error = "Путь программы недоступен: " + failure.Message; }
                    users.Add(new(id, started, name, executable, error, id == Environment.ProcessId));
                }
                catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
                { users.Add(new(id, null, null, null, "Сведения о процессе недоступны или он завершился: " + failure.Message, id == Environment.ProcessId)); }
            }
            token.ThrowIfCancellationRequested();
            var latest = Query(handle);
            var partial = users.Any(user => user.Error is not null) || !ids.SequenceEqual(latest);
            return new(partial ? "Partial" : "Ready", DateTimeOffset.UtcNow, users,
                partial ? "Список менялся во время проверки или не все сведения доступны. Обновите список перед дальнейшими действиями." : "Проверена сама папка worktree, не все вложенные файлы. Найденный владелец не обязательно запрещает удаление.");
        }
        catch (Exception error) when (error is Win32Exception or IOException or DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        { return new("Unavailable", null, [], "Не удалось определить владельцев папки: " + error.Message + " Закройте связанные программы вручную либо восстановите доступ и повторите диагностику. Отсутствие блокировок не подтверждено."); }
    }
    private static int[] Query(SafeFileHandle handle)
    {
        for (var size = 4096; size <= 1024 * 1024; size *= 2)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQueryInformationFile(handle, out _, buffer, (uint)size, 47);
                if (status is 0xC0000004 or 0x80000005 or 0xC0000023) continue;
                if (status != 0) throw new IOException("Windows native status 0x" + status.ToString("X8"));
                var count = Marshal.ReadInt32(buffer);
                if (count < 0 || count > 128 || count > (size - IntPtr.Size) / IntPtr.Size) throw new IOException("Список владельцев превышает лимит или имеет неподдерживаемый формат.");
                var ids = new List<int>();
                for (var index = 0; index < count; index++)
                {
                    var value = Marshal.ReadIntPtr(buffer, IntPtr.Size + index * IntPtr.Size).ToInt64();
                    if (value <= 0 || value > int.MaxValue) throw new IOException("Windows вернул неподдерживаемый идентификатор процесса.");
                    // Include the host too: it may own a real handle in addition to
                    // this short-lived READ_ATTRIBUTES query handle. Never hide it.
                    ids.Add((int)value);
                }
                return ids.Distinct().Order().ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new IOException("Список владельцев превышает лимит диагностики.");
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoStatus { public IntPtr Status; public UIntPtr Information; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationFile(SafeFileHandle file, out IoStatus io, IntPtr buffer, uint length, uint informationClass);
}
