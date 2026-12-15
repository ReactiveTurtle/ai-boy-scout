using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TodoGraph.GitWorktreesPlugin;

// Holds the exact kernel process object, not just a reusable PID. No tree kill,
// console-wide signal, debug privilege, shell, provider API or automatic elevation.
internal sealed class WindowsProcessTarget : IDisposable
{
    private readonly SafeProcessHandle handle;
    internal int Pid { get; }
    internal DateTimeOffset StartedAt { get; }
    internal string Executable { get; }
    internal bool Exited => WaitForSingleObject(handle, 0) switch { 0 => true, 258 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error()) };
    internal WindowsProcessTarget(int pid, DateTimeOffset startedAt, bool terminate = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Остановка поддержана только на Windows. Закройте программу вручную.");
        if (pid <= 4 || pid == Environment.ProcessId) throw new InvalidOperationException("TodoGraph и системные процессы этой кнопкой не останавливаются.");
        handle = OpenProcess(0x1000 | 0x100000 | (terminate ? 1u : 0u), false, pid);
        if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error); }
        try
        {
            Pid = pid;
            if (!GetProcessTimes(handle, out var created, out _, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
            StartedAt = DateTimeOffset.FromFileTime(created);
            if (StartedAt != startedAt) throw new InvalidOperationException("PID уже принадлежит другому экземпляру процесса. Старое согласие не применяется.");
            if (Exited) throw new InvalidOperationException("Выбранный экземпляр процесса уже завершился. Обновите диагностику.");
            if (!ProcessIdToSessionId((uint)pid, out var session) || session == 0) throw new InvalidOperationException("Службы и системные процессы этой кнопкой не останавливаются.");
            if (!IsProcessCritical(handle, out var critical)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (critical) throw new InvalidOperationException("Критический процесс Windows останавливать запрещено.");
            var path = new StringBuilder(32768); var length = path.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, path, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
            Executable = path.ToString();
            if (UnavailableWorktree.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Windows), Executable)) throw new InvalidOperationException("Компоненты Windows этой кнопкой не останавливаются.");
            if (!OpenProcessToken(handle, 8, out var access)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using (access)
            using (var owner = new WindowsIdentity(access.DangerousGetHandle()))
            using (var current = WindowsIdentity.GetCurrent())
                if (owner.User is null || owner.User != current.User) throw new InvalidOperationException("Процесс принадлежит другому Windows-пользователю. Права не повышаются и не обходятся.");
        }
        catch { handle.Dispose(); throw; }
    }
    internal bool Close()
    {
        if (Exited) return true;
        // .NET's standard per-window WM_CLOSE path. Never send CTRL_C to a whole
        // console: that could affect unshown processes in unrelated worktrees.
        using var process = Process.GetProcessById(Pid);
        if (new DateTimeOffset(process.StartTime.ToUniversalTime()) != StartedAt || Exited) throw new InvalidOperationException("Процесс изменился перед закрытием.");
        return process.CloseMainWindow();
    }
    internal void Terminate()
    {
        if (!Exited && !TerminateProcess(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    internal static bool IsAlive(int pid, DateTimeOffset startedAt)
    {
        if (pid <= 4) throw new InvalidOperationException("Системный PID не поддерживается.");
        using var process = OpenProcess(0x1000 | 0x100000, false, pid);
        if (process.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 87) return false; // Invalid PID, not access denied.
            throw new Win32Exception(error);
        }
        if (!GetProcessTimes(process, out var created, out _, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var wait = WaitForSingleObject(process, 0);
        if (wait is not (0 or 258)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return DateTimeOffset.FromFileTime(created) == startedAt && wait == 258;
    }
    public void Dispose() => handle.Dispose();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool critical);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);
}
