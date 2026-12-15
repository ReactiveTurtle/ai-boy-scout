using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

// Research fixture only: no production dependency or general-purpose stop tool.
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows native fixture.");
if (args is ["--hold", var mode, var path])
{
    using var resource = mode switch
    {
        "file" => Native.Open(path, 1, 0x80000000), // READ sharing only: blocks file deletion.
        "shared-file" => Native.Open(path, 7, 0x80000000), // Same query can also report non-blocking owners.
        "directory" => Native.Open(path, 3, 0x80000000), // No DELETE sharing.
        "shared-directory" => Native.Open(path, 7, 0x80000000),
        "cwd" => SetDirectory(path),
        _ => throw new ArgumentException("Unknown fixture mode.")
    };
    Console.WriteLine("READY");
    await Console.In.ReadLineAsync(); // Explicit cooperative fixture cleanup; never kill unrelated processes.
    return;
}

var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-locking-processes", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var checks = new List<object>();
foreach (var kind in new[] { "file", "shared-file", "directory", "shared-directory", "cwd" })
{
    var directory = Path.Combine(output, kind);
    Directory.CreateDirectory(directory);
    var resource = kind.Contains("file") ? Path.Combine(directory, "held.txt") : directory;
    if (kind.Contains("file")) await File.WriteAllTextAsync(resource, "owned research fixture");
    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        WorkingDirectory = output, CreateNoWindow = true
    };
    if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Native).Assembly.Location);
    foreach (var argument in new[] { "--hold", kind, resource }) start.ArgumentList.Add(argument);
    using var child = Process.Start(start)!;
    try
    {
        var ready = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (ready != "READY") throw new Exception($"Fixture helper did not become ready: {kind}: {await child.StandardError.ReadToEndAsync()}");
        var watch = Stopwatch.StartNew();
        var query = Native.Query(resource);
        watch.Stop();
        var restartManager = RestartManager.Query(resource);
        var observed = query.Ids.Contains(child.Id);
        var sameIdentity = !child.HasExited && child.StartTime.ToUniversalTime().Ticks > 0;
        if (!observed || !sameIdentity) throw new Exception($"Native query missed exact {kind} owner {child.Id}: {query.Status:X8} [{string.Join(",", query.Ids)}]");
        // Only our disposable fixture path is probed. A shared-delete owner is not
        // proof of a blocking handle: this distinction must survive into the UI.
        bool deletionBlocked;
        try
        {
            if (kind.Contains("file")) File.Delete(resource); else Directory.Delete(resource, false);
            deletionBlocked = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { deletionBlocked = true; }
        if (kind is "file" or "directory" or "cwd" && !deletionBlocked)
            throw new Exception("Expected fixture deletion lock was not reproduced: " + kind);
        checks.Add(new { kind, pid = child.Id, startedAt = child.StartTime.ToUniversalTime(),
            query.Status, query.Ids, observed, deletionBlocked, elapsedMs = watch.ElapsedMilliseconds,
            restartManagerError = restartManager.Error, restartManagerPids = restartManager.Ids });
        Console.WriteLine($"PASS {kind}: exact owner={child.Id}, deletionBlocked={deletionBlocked}, native={query.Status:X8}, {watch.ElapsedMilliseconds}ms; RestartManager error={restartManager.Error}, found={restartManager.Ids.Contains(child.Id)}");
    }
    finally
    {
        if (!child.HasExited)
        {
            await child.StandardInput.WriteLineAsync("exit");
            child.StandardInput.Close();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }
    if (File.Exists(resource)) File.Delete(resource);
    if (Directory.Exists(directory)) Directory.Delete(directory, false);
}

await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
{
    os = Environment.OSVersion.ToString(), architecture = RuntimeInformation.ProcessArchitecture.ToString(), checks,
    limitation = "Research only. Native FileProcessIdsUsingFileInformation is reserved for system use; owner list does not prove every listed handle blocks deletion. No production stop/API/UI implemented."
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Evidence: " + Path.Combine(output, "result.json"));

static IDisposable SetDirectory(string path)
{
    Environment.CurrentDirectory = path;
    return new MemoryStream();
}

internal static class RestartManager
{
    internal static (uint Error, int[] Ids) Query(string path)
    {
        var error = RmStartSession(out var session, 0, new StringBuilder(33));
        if (error != 0) return (error, []);
        try
        {
            error = RmRegisterResources(session, 1, [path], 0, IntPtr.Zero, 0, IntPtr.Zero);
            if (error != 0) return (error, []);
            uint count = 0, reasons = 0;
            error = RmGetList(session, out var needed, ref count, null, ref reasons);
            if (error == 0) return (0, []);
            if (error != 234 || needed > 4096) return (error, []);
            var items = new ProcessInfo[needed]; count = needed;
            error = RmGetList(session, out needed, ref count, items, ref reasons);
            return error == 0 ? (0, items.Take((int)count).Select(item => item.Process.Pid).ToArray()) : (error, []);
        }
        finally { RmEndSession(session); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess { public int Pid; public System.Runtime.InteropServices.ComTypes.FILETIME Started; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int AppType;
        public uint Status, Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern uint RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern uint RmRegisterResources(uint session, uint count, string[] paths, uint applications, IntPtr applicationList, uint services, IntPtr serviceList);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern uint RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? items, ref uint reasons);
    [DllImport("rstrtmgr.dll")]
    private static extern uint RmEndSession(uint session);
}
internal static class Native
{
    internal static SafeFileHandle Open(string path, uint share, uint access = 0x80)
    {
        var result = CreateFileW(path, access, share, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero); // BACKUP_SEMANTICS, OPEN_REPARSE_POINT; query uses READ_ATTRIBUTES only
        if (result.IsInvalid) { var error = Marshal.GetLastWin32Error(); result.Dispose(); throw new Win32Exception(error); }
        return result;
    }
    internal static (uint Status, int[] Ids) Query(string path)
    {
        using var handle = Open(path, 7);
        for (var size = 4096; size <= 1024 * 1024; size *= 2)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQueryInformationFile(handle, out var io, buffer, (uint)size, 47);
                if (status is 0xC0000004 or 0x80000005 or 0xC0000023) continue;
                if (status != 0) return (status, []);
                var count = Marshal.ReadInt32(buffer);
                if (count < 0 || count > (size - IntPtr.Size) / IntPtr.Size) throw new IOException("Invalid native owner count.");
                return (status, Enumerable.Range(0, count).Select(index => checked((int)Marshal.ReadIntPtr(buffer, IntPtr.Size + index * IntPtr.Size))).Where(id => id != Environment.ProcessId).ToArray());
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new IOException("Native owner list exceeds research bound.");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public IntPtr Status; public UIntPtr Information; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationFile(SafeFileHandle file, out IoStatus io, IntPtr buffer, uint length, uint informationClass);
}
