param([Parameter(Mandatory = $true)][string]$Directory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Opens and immediately disposes a handle requesting DELETE access. It neither
# sets delete disposition nor removes/renames anything (no DELETE_ON_CLOSE).
# This distinguishes no-delete-sharing handles from nonblocking directory users.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class DirectoryDeleteSharingProbe {
  public static int Check(string path) {
    using (var handle = CreateFileW(path, 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
      return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
  }
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}
'@
$errorCode = [DirectoryDeleteSharingProbe]::Check([IO.Path]::GetFullPath($Directory))
[pscustomobject]@{ directory = $Directory; win32Error = $errorCode; deleteAccessOpenSucceeded = $errorCode -eq 0; mutated = $false } | ConvertTo-Json
if ($errorCode -ne 0) { throw "DELETE-sharing check failed with Win32 error $errorCode; directory was not changed." }
