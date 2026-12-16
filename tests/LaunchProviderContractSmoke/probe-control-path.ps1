param([Parameter(Mandatory = $true)][string]$Path)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$file = [IO.Path]::GetFullPath($Path)
$fixtures = [IO.Path]::GetFullPath((Join-Path (Get-Location) 'artifacts')) + [IO.Path]::DirectorySeparatorChar
if (-not $file.StartsWith($fixtures, [StringComparison]::OrdinalIgnoreCase) -or -not [IO.File]::Exists($file)) { throw 'Select an existing file in the owned artifacts fixture.' }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class ReadOnlyControlPathProbe {
    [DllImport("kernel32.dll", EntryPoint="CreateFileW", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    public static int Open(string path) {
        using(var handle=CreateFile(path,0x80000000,7,IntPtr.Zero,3,0x80,IntPtr.Zero))
            return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
    }
}
'@
$extended = if ($file.StartsWith('\\')) { '\\?\UNC\' + $file.Substring(2) } else { '\\?\' + $file }
[pscustomobject]@{
    readOnly = $true
    pathLength = $file.Length
    ordinaryOpenWin32Error = [ReadOnlyControlPathProbe]::Open($file)
    extendedOpenWin32Error = [ReadOnlyControlPathProbe]::Open($extended)
} | ConvertTo-Json
