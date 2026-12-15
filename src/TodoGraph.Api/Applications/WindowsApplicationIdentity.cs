using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationProcessIdentity(int Pid, long CreationTime, string ExecutablePath,
    string? WorkingDirectory, string ApplicationPath);

/// <summary>Identifies a project entry point, never a generic runtime name or an arbitrary path argument.</summary>
public static class WindowsApplicationIdentity
{
    public sealed class VerifiedProcess(SafeProcessHandle handle, ApplicationProcessIdentity identity) : IDisposable
    {
        public ApplicationProcessIdentity Identity { get; } = identity;
        public void Stop()
        {
            if (!TerminateProcess(handle, 1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        public void Dispose() => handle.Dispose();
    }

    public static ApplicationProcessIdentity? Inspect(int pid, IReadOnlyCollection<string> roots)
    {
        using var process = Open(pid, roots, terminate: false);
        return process?.Identity;
    }

    public static VerifiedProcess? OpenForStop(ApplicationProcessIdentity expected, IReadOnlyCollection<string> roots)
    {
        var process = Open(expected.Pid, roots, terminate: true);
        if (process is null) return null;
        if (process.Identity.CreationTime == expected.CreationTime &&
            process.Identity.ApplicationPath.Equals(expected.ApplicationPath, StringComparison.OrdinalIgnoreCase)) return process;
        process.Dispose();
        return null;
    }

    private static VerifiedProcess? Open(int pid, IReadOnlyCollection<string> roots, bool terminate)
    {
        if (!OperatingSystem.IsWindows() || pid <= 4 || pid == Environment.ProcessId) return null;
        var handle = OpenProcess(0x0400u | 0x0010u | 0x1000u | (terminate ? 1u : 0u), false, pid);
        if (handle.IsInvalid) { handle.Dispose(); return null; }
        try
        {
            var image = new StringBuilder(32768);
            var size = image.Capacity;
            if (!QueryFullProcessImageName(handle, 0, image, ref size) || !GetProcessTimes(handle, out var created, out _, out _, out _)) return null;
            var executable = image.ToString();
            var cwd = ReadWorkingDirectory(handle);
            var name = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
            string? entry;
            if (name is "node" or "dotnet")
            {
                var arguments = SplitArguments(ReadCommandLine(handle));
                entry = FindEntry(name, arguments);
                if (entry is null) return null;
                if (!Path.IsPathFullyQualified(entry))
                {
                    if (cwd is null) return null;
                    entry = Path.Combine(cwd, entry);
                }
            }
            else
            {
                if (name is "cmd" or "powershell" or "pwsh" or "bash" or "wscript" or "cscript") return null;
                entry = executable;
            }
            entry = Path.GetFullPath(entry);
            if (!File.Exists(entry) || !roots.Any(root => Within(entry, root))) return null;
            var result = new VerifiedProcess(handle, new ApplicationProcessIdentity(pid, created, executable, cwd, entry));
            handle = null!; // Ownership transferred to the verified process.
            return result;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or OverflowException) { return null; }
        finally { handle?.Dispose(); }
    }

    private static bool Within(string path, string root) => path.StartsWith(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? FindEntry(string runtime, string[] args)
    {
        var index = 1;
        if (runtime == "dotnet" && args.ElementAtOrDefault(index) == "exec") index++;
        while (index < args.Length)
        {
            var value = args[index];
            if (!value.StartsWith('-')) return runtime == "node" || value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : null;
            if (runtime == "node" && (value is "--inspect" or "--inspect-brk" or "--trace-warnings" or "--no-warnings" ||
                value.StartsWith("--inspect=", StringComparison.Ordinal) || value.StartsWith("--inspect-brk=", StringComparison.Ordinal))) { index++; continue; }
            if ((runtime == "node" && value is ("--require" or "-r" or "--import")) || (runtime == "dotnet" &&
                value is ("--depsfile" or "--runtimeconfig" or "--additionalprobingpath" or "--fx-version" or "--roll-forward"))) { index += 2; continue; }
            return null;
        }
        return null;
    }

    private static string[] SplitArguments(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return [];
        var pointer = CommandLineToArgvW(command, out var count);
        if (pointer == IntPtr.Zero) return [];
        try { return Enumerable.Range(0, count).Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size)) ?? "").ToArray(); }
        finally { LocalFree(pointer); }
    }

    private static string? ReadCommandLine(SafeProcessHandle process)
    {
        NtQueryInformationProcess(process, 60, IntPtr.Zero, 0, out var size);
        if (size < IntPtr.Size * 2 || size > 256 * 1024) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(process, 60, buffer, size, out _) != 0) return null;
            var length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            if (text.ToInt64() < buffer.ToInt64() || text.ToInt64() + length > buffer.ToInt64() + size) return null;
            return Marshal.PtrToStringUni(text, length / 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string? ReadWorkingDirectory(SafeProcessHandle process)
    {
        if (!Environment.Is64BitProcess) return null;
        var info = Marshal.AllocHGlobal(IntPtr.Size * 6);
        try
        {
            if (NtQueryInformationProcess(process, 0, info, IntPtr.Size * 6, out _) != 0) return null;
            var peb = Marshal.ReadIntPtr(info, IntPtr.Size).ToInt64();
            var wow64 = Marshal.AllocHGlobal(IntPtr.Size);
            bool is32;
            try
            {
                is32 = NtQueryInformationProcess(process, 26, wow64, IntPtr.Size, out _) == 0 && Marshal.ReadIntPtr(wow64) != IntPtr.Zero;
                if (is32) peb = Marshal.ReadIntPtr(wow64).ToInt64();
            }
            finally { Marshal.FreeHGlobal(wow64); }
            var pointerSize = is32 ? 4 : 8;
            var parameters = ReadMemory(process, peb + (is32 ? 0x10 : 0x20), pointerSize);
            if (parameters is null) return null;
            var address = is32 ? BitConverter.ToUInt32(parameters) : BitConverter.ToInt64(parameters);
            var descriptor = ReadMemory(process, address + (is32 ? 0x24 : 0x38), is32 ? 8 : 16);
            if (descriptor is null) return null;
            var length = BitConverter.ToUInt16(descriptor);
            var text = is32 ? BitConverter.ToUInt32(descriptor, 4) : BitConverter.ToInt64(descriptor, 8);
            if (length is 0 or > 65532) return null;
            var bytes = ReadMemory(process, text, length);
            return bytes is null ? null : Encoding.Unicode.GetString(bytes);
        }
        finally { Marshal.FreeHGlobal(info); }
    }

    private static byte[]? ReadMemory(SafeProcessHandle process, long address, int size)
    {
        var bytes = new byte[size];
        return ReadProcessMemory(process, new IntPtr(address), bytes, size, out var read) && read.ToInt64() == size ? bytes : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int informationClass, IntPtr information, int size, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, IntPtr address, byte[] bytes, int size, out IntPtr read);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}
