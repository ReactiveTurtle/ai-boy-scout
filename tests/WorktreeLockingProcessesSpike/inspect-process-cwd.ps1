param([Parameter(Mandatory = $true)][int[]]$ProcessIds)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Read-only diagnostic. No command lines, writes into another process, remote
# threads, debug privilege, process termination, or handle closing in the target.
if (-not ('WorktreeCwdProbe' -as [type])) { Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
public static class WorktreeCwdProbe {
  public sealed class Result {
    public int Pid; public long CreationFileTime; public DateTime StartedAt; public string Executable; public string WorkingDirectory;
  }
  public static Result Read(int pid) {
    if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("Use 64-bit PowerShell.");
    using (var p = OpenProcess(0x0400 | 0x0010 | 0x1000, false, pid)) {
      if (p.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
      long created, exited, kernel, user;
      if (!GetProcessTimes(p, out created, out exited, out kernel, out user)) throw new Win32Exception(Marshal.GetLastWin32Error());
      var image = new StringBuilder(32768); int size = image.Capacity;
      if (!QueryFullProcessImageName(p, 0, image, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
      var info = Marshal.AllocHGlobal(48);
      try {
        int returned;
        if (NtQueryInformationProcess(p, 0, info, 48, out returned) != 0) throw new InvalidOperationException("Cannot read PEB.");
        long peb = Marshal.ReadIntPtr(info, 8).ToInt64();
        if (NtQueryInformationProcess(p, 26, info, 8, out returned) != 0) throw new InvalidOperationException("Cannot determine architecture.");
        bool x86 = Marshal.ReadIntPtr(info) != IntPtr.Zero;
        if (x86) peb = Marshal.ReadIntPtr(info).ToInt64();
        var pointer = Memory(p, peb + (x86 ? 0x10 : 0x20), x86 ? 4 : 8);
        long parameters = x86 ? BitConverter.ToUInt32(pointer, 0) : BitConverter.ToInt64(pointer, 0);
        var descriptor = Memory(p, parameters + (x86 ? 0x24 : 0x38), x86 ? 8 : 16);
        int length = BitConverter.ToUInt16(descriptor, 0);
        if (length == 0 || length > 65532 || length % 2 != 0) throw new InvalidOperationException("Invalid CWD length.");
        long text = x86 ? BitConverter.ToUInt32(descriptor, 4) : BitConverter.ToInt64(descriptor, 8);
        return new Result { Pid = pid, CreationFileTime = created, StartedAt = DateTime.FromFileTimeUtc(created), Executable = image.ToString(), WorkingDirectory = Encoding.Unicode.GetString(Memory(p, text, length)) };
      } finally { Marshal.FreeHGlobal(info); }
    }
  }
  static byte[] Memory(SafeProcessHandle p, long address, int size) {
    var bytes = new byte[size]; IntPtr read;
    if (!ReadProcessMemory(p, new IntPtr(address), bytes, size, out read) || read.ToInt64() != size) throw new Win32Exception(Marshal.GetLastWin32Error());
    return bytes;
  }
  [DllImport("kernel32.dll", SetLastError=true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetProcessTimes(SafeProcessHandle p, out long created, out long exited, out long kernel, out long user);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool QueryFullProcessImageName(SafeProcessHandle p, int flags, StringBuilder text, ref int size);
  [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(SafeProcessHandle p, int kind, IntPtr data, int size, out int returned);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool ReadProcessMemory(SafeProcessHandle p, IntPtr address, byte[] bytes, int size, out IntPtr read);
}
'@
}
@($ProcessIds | ForEach-Object {
    try { [WorktreeCwdProbe]::Read($_) }
    catch { [pscustomobject]@{ Pid = $_; Error = $_.Exception.Message } }
}) | ConvertTo-Json -Depth 4
