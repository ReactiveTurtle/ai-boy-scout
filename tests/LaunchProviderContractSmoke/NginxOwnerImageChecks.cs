using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

// Детерминированное раннее чтение: поток ещё не выполнял loader или команды PowerShell.
internal static class NginxOwnerImageChecks
{
    internal static void Discover(string? providerPackage = null)
    {
        var output = Path.GetFullPath(Path.Combine("artifacts", "nginx-owner-image", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(output);
        MethodInfo? readExecutable = null;
        if (providerPackage is not null)
        {
            var assembly = Assembly.LoadFrom(Path.GetFullPath(Path.Combine(providerPackage, "TravelLine.ServiceManagement.TodoGraphLaunch.dll")));
            readExecutable = assembly.GetType("TravelLine.ServiceManagement.TodoGraphLaunch.ServiceManagementNginxProcess", throwOnError: true)!
                .GetMethod("ReadExecutable", BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("Prepared provider has no image reader.");
        }
        var samples = new List<object>();
        for (var index = 0; index < 5; index++)
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcess(executable, new StringBuilder('"' + executable + "\" -NoProfile -NonInteractive"), IntPtr.Zero, IntPtr.Zero, false,
                    0x00000004 | 0x08000000, IntPtr.Zero, null, ref startup, out var created)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using var handle = new SafeProcessHandle(created.Process, true);
            using var thread = new SafeFileHandle(created.Thread, true);
            try
            {
                using var process = Process.GetProcessById(created.ProcessId);
                var start = process.StartTime.ToUniversalTime();
                string? mainModule = null;
                int? moduleError = null;
                try { mainModule = process.MainModule?.FileName; }
                catch (Win32Exception error) when (error.NativeErrorCode == 299) { moduleError = error.NativeErrorCode; }
                var image = new StringBuilder(32768); var size = image.Capacity;
                if (!QueryFullProcessImageName(handle, 0, image, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!image.ToString().Equals(executable, StringComparison.OrdinalIgnoreCase)) throw new Exception("Kernel image differs from the owned process image.");
                if (mainModule is not null) throw new Exception("Suspended process unexpectedly initialized its main module; no reproduction.");
                var actual = (string?)readExecutable?.Invoke(null, [process]);
                if (readExecutable is not null && actual != image.ToString()) throw new Exception("Actual compiled provider did not confirm the pre-loader image.");
                samples.Add(new { created.ProcessId, start, mainModule, moduleError, kernelImage = image.ToString(), providerImage = actual, suspended = true });
                if (readExecutable is not null)
                {
                    if (!TerminateProcess(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (WaitForSingleObject(handle, 10000) != 0) throw new Exception("Own suspended process cleanup was not confirmed.");
                    try { readExecutable.Invoke(null, [process]); throw new Exception("Provider accepted an exited owner image."); }
                    catch (TargetInvocationException error) when (error.InnerException is IOException or InvalidOperationException or Win32Exception) { }
                }
            }
            finally
            {
                if (WaitForSingleObject(handle, 0) != 0 && !TerminateProcess(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (WaitForSingleObject(handle, 10000) != 0) throw new Exception("Own suspended process cleanup was not confirmed.");
            }
        }
        File.WriteAllText(Path.Combine(output, "discovery.json"), JsonSerializer.Serialize(new { passed = true, reproduced = true, actualProviderImageReader = readExecutable is not null, exitedOwnerRejected = readExecutable is not null, realServiceManagementStarted = false, dockerStarted = false, samples }));
        Console.WriteLine("PASS deterministic MainModule unavailable (null or ERROR_PARTIAL_COPY) / kernel image available before loader initialization: " + output);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, FillAttribute, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, int flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder image, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, int code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int WaitForSingleObject(SafeProcessHandle handle, int milliseconds);
}
