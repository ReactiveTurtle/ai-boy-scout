param([Parameter(Mandatory = $true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class ProjectScreenDesktopRead {
    [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, uint length, out uint needed);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
}
'@
$desktop = [ProjectScreenDesktopRead]::OpenInputDesktop(0, $false, 1)
$errorCode = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
$name = $null
try {
    if ($desktop -ne [IntPtr]::Zero) {
        $buffer = New-Object Text.StringBuilder 256
        [uint32]$needed = 0
        if ([ProjectScreenDesktopRead]::GetUserObjectInformation($desktop, 2, $buffer, 512, [ref]$needed)) { $name = $buffer.ToString() }
        else { $errorCode = [Runtime.InteropServices.Marshal]::GetLastWin32Error() }
    }
} finally { if ($desktop -ne [IntPtr]::Zero) { $null = [ProjectScreenDesktopRead]::CloseDesktop($desktop) } }
$snapshot = [ordered]@{
    observedAt = [DateTimeOffset]::UtcNow.ToString('o')
    shellSessionId = (Get-Process -Id $PID).SessionId
    userInteractive = [Environment]::UserInteractive
    inputDesktopOpened = $desktop -ne [IntPtr]::Zero
    inputDesktop = $name
    win32Error = if ($name) { 0 } else { $errorCode }
    remoteSession = [ProjectScreenDesktopRead]::GetSystemMetrics(0x1000) -ne 0
    primaryScreen = @{ width = [ProjectScreenDesktopRead]::GetSystemMetrics(0); height = [ProjectScreenDesktopRead]::GetSystemMetrics(1) }
}
$snapshot | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $Output -Encoding UTF8
$snapshot | ConvertTo-Json -Depth 3
