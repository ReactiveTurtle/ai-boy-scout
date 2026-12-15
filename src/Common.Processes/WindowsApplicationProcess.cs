using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Common.Processes;

/// <summary>A job owns all descendants, even when the launching shell has already exited.</summary>
public sealed class WindowsApplicationProcess : IDisposable
{
    private readonly SafeFileHandle job;
    private readonly Process shell;
    private readonly Queue<string> output = new();
    public int Pid => shell.Id;
    public int? ExitCode => shell.HasExited ? shell.ExitCode : null;
    public bool Stopped { get; private set; }
    public string[] Output { get { lock (output) return output.ToArray(); } }

    public WindowsApplicationProcess(string directory, string command, IReadOnlyDictionary<string, string> environment)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        shell = new Process();
        try
        {
            var limits = new ExtendedLimitInformation { BasicLimitInformation = new BasicLimitInformation { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            var size = Marshal.SizeOf<ExtendedLimitInformation>();
            var pointer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, pointer, false);
                if (!SetInformationJobObject(job, 9, pointer, (uint)size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Marshal.FreeHGlobal(pointer); }

            // No user command runs until the shell has joined the job. Closing stdin on failure exits it.
            var script = "if ([Console]::ReadLine() -ne 'start') { exit 1 }; $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; " +
                "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); $OutputEncoding = [Console]::OutputEncoding; try { & {\n" + command +
                "\n}; if ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE }; if (-not $?) { exit 1 } } catch { [Console]::Error.WriteLine($_); exit 1 }";
            shell.StartInfo = new ProcessStartInfo("powershell.exe")
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var variable in environment) shell.StartInfo.Environment[variable.Key] = variable.Value;
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
                shell.StartInfo.ArgumentList.Add(argument);
            shell.OutputDataReceived += (_, args) => Append(args.Data);
            shell.ErrorDataReceived += (_, args) => Append(args.Data);
            shell.Start();
            if (!AssignProcessToJobObject(job, shell.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
            shell.BeginOutputReadLine();
            shell.BeginErrorReadLine();
            shell.StandardInput.WriteLine("start");
            shell.StandardInput.Close();
        }
        catch
        {
            job.Dispose();
            try { if (!shell.HasExited) shell.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            shell.Dispose();
            throw;
        }
    }

    public int[] ProcessIds()
    {
        var size = 4096;
        while (size <= 1024 * 1024)
        {
            var pointer = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryInformationJobObject(job, 3, pointer, (uint)size, out _))
                {
                    var count = Marshal.ReadInt32(pointer, 4);
                    return Enumerable.Range(0, count).Select(index => checked((int)Marshal.ReadIntPtr(pointer, 8 + index * IntPtr.Size))).ToArray();
                }
                var error = Marshal.GetLastWin32Error();
                if (error != 234) throw new Win32Exception(error); // MORE_DATA
            }
            finally { Marshal.FreeHGlobal(pointer); }
            size *= 2;
        }
        throw new InvalidOperationException("Слишком много дочерних процессов приложения.");
    }

    public Task WaitForExitAsync(CancellationToken token) => shell.WaitForExitAsync(token);

    public void Stop()
    {
        if (!TerminateJobObject(job, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        Stopped = true;
    }

    private void Append(string? line)
    {
        if (line is null) return;
        lock (output)
        {
            output.Enqueue(line.Length > 2000 ? line[..2000] : line);
            while (output.Count > 40) output.Dequeue();
        }
    }

    public void Dispose() { job.Dispose(); shell.Dispose(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, IntPtr information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, IntPtr information, uint size, out uint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}
