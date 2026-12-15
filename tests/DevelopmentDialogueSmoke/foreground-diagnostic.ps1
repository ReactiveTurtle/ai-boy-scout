param([Parameter(Mandatory = $true)][int]$NodeProcessId)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CoordinatorForegroundRead {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
'@
[uint32]$foregroundId = 0
$window = [CoordinatorForegroundRead]::GetForegroundWindow()
$null = [CoordinatorForegroundRead]::GetWindowThreadProcessId($window, [ref]$foregroundId)
$parents = @{}
Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId | ForEach-Object { $parents[[uint32]$_.ProcessId] = [uint32]$_.ParentProcessId }
$currentId = $foregroundId
$owned = $false
for ($depth = 0; $depth -lt 12 -and $currentId -gt 0; $depth++) {
    if ($currentId -eq $NodeProcessId) { $owned = $true; break }
    if (-not $parents.ContainsKey([uint32]$currentId)) { break }
    $currentId = $parents[[uint32]$currentId]
}
[ordered]@{ observedAt = [DateTimeOffset]::UtcNow.ToString('o'); foregroundProcessId = $foregroundId; foregroundIsOwnedDescendant = $owned } | ConvertTo-Json -Compress
