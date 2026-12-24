# Test-only one-shot focus lifecycle. Adapters keep regression tests off the desktop;
# terminal.ps1 supplies only exact-client Win32 observations and ONE activation API.
function Write-OwnedFocusRecord {
    param([string]$Path, $Value)
    $file=[IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $bytes=[Text.Encoding]::UTF8.GetBytes(($Value|ConvertTo-Json -Depth 8));$file.Write($bytes);$file.Flush($true) }
    finally { $file.Dispose() }
}
function Assert-OwnedFocusSnapshot {
    param($Expected, $Snapshot, [long]$Window=0)
    if (!$Snapshot -or $Snapshot.lockState -cne 'Unlocked') { throw 'FocusOwned: desktop not confirmed Unlocked.' }
    foreach ($key in @('pid','started','exe','launchId','session')) {
        if (!$Expected.$key -or $Snapshot.$key -cne $Expected.$key) { throw "FocusOwned: exact client identity differs ($key)." }
    }
    if ($Snapshot.hwnd -le 0 -or ($Window -and $Snapshot.hwnd -ne $Window) -or
        $Snapshot.windowPid -ne $Expected.pid -or $Snapshot.root -ne $Snapshot.hwnd -or
        $Snapshot.rootOwner -ne $Snapshot.hwnd -or $Snapshot.rootPid -ne $Expected.pid -or
        $Snapshot.rootOwnerPid -ne $Expected.pid) { throw 'FocusOwned: exact owned HWND/root/rootowner not confirmed.' }
    if ($Snapshot.visible -isnot [bool] -or !$Snapshot.visible -or
        $Snapshot.maximized -isnot [bool] -or !$Snapshot.maximized -or
        $Snapshot.iconic -isnot [bool] -or $Snapshot.iconic) { throw 'FocusOwned: owned window not visible/maximized/noniconic.' }
    if ($null -eq $Snapshot.foreground -or $Snapshot.foreground -le 0) { throw 'FocusOwned: foreground observation unavailable.' }
}
function Invoke-OwnedFocus {
    param([switch]$Strict, [string]$StatePath, $Expected,
          [scriptblock]$ReadSnapshot, [scriptblock]$Activate)
    if (!$Strict) { throw 'FocusOwned requires StrictInteractiveGuard.' }
    if (!$StatePath -or !$Expected -or !$ReadSnapshot -or !$Activate) { throw 'FocusOwned: incomplete exact-client capability.' }
    # One fixed path per original launch state, never a new UUID/retry token.
    $intentPath="$StatePath.focus-attempt.json"
    if (Test-Path -LiteralPath $intentPath) { throw 'FocusOwned: original attempt consumed; no repeat activation.' }
    $before=& $ReadSnapshot
    Assert-OwnedFocusSnapshot $Expected $before
    $intent=@{state='Attempting';outcome='Unknown';identity=$Expected;window=$before.hwnd;before=$before;at=[DateTimeOffset]::UtcNow.ToString('o')}
    # CREATE_NEW + flushed BEFORE any API call. Failure/Unknown NEVER releases it.
    Write-OwnedFocusRecord $intentPath $intent
    $called=$false
    try {
        $current=& $ReadSnapshot
        Assert-OwnedFocusSnapshot $Expected $current $before.hwnd
        if ($before.foreground -eq $before.hwnd -and $current.foreground -ne $before.hwnd) {
            throw 'FocusOwned: focus lost after already-foreground observation; no reactivation.'
        }
        if ($current.foreground -ne $before.hwnd) {
            $called=$true
            $accepted=& $Activate $before.hwnd
            if ($accepted -isnot [bool] -or !$accepted) { throw 'FocusOwned: OS refused activation; no retry/input/capture.' }
        }
        $after=& $ReadSnapshot
        Assert-OwnedFocusSnapshot $Expected $after $before.hwnd
        if ($after.foreground -ne $before.hwnd) { throw 'FocusOwned: foreground readback differs; no retry/input/capture.' }
        $result=@{state=$(if($called){'FocusedExactClient'}else{'AlreadyForeground'});activationCalled=$called;identity=$Expected;window=$before.hwnd;after=$after}
    } catch {
        $failure=$_
        Write-OwnedFocusRecord "$StatePath.focus-result.json" @{state='Stopped';activationCalled=$called;identity=$Expected;window=$before.hwnd;error=$failure.Exception.Message;outcome='NotInferred';noRetry=$true}
        throw $failure
    }
    Write-OwnedFocusRecord "$StatePath.focus-result.json" $result
    return $result
}
function Invoke-OwnedForegroundFallback {
    param([switch]$Strict, $Window, [scriptblock]$ReadForeground, [scriptblock]$Activate)
    if ($Strict) {
        if ((& $ReadForeground) -ne $Window) { throw 'Strict guard: later focus loss; no reactivation/input/capture.' }
        return
    }
    # Preserve the old non-strict fallback behavior only.
    if ((& $ReadForeground) -ne $Window) { & $Activate $Window | Out-Null }
    for ($attempt=0;$attempt -lt 10 -and (& $ReadForeground) -ne $Window;$attempt++) { Start-Sleep -Milliseconds 50 }
}
