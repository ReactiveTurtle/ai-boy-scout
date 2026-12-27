# Test-only one-shot focus lifecycle. Adapters keep regression tests off the desktop;
# terminal.ps1 supplies only exact-client Win32 observations and ONE activation API.
function Write-OwnedFocusRecord {
    param([string]$Path, $Value)
    $file=[IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $bytes=[Text.Encoding]::UTF8.GetBytes(($Value|ConvertTo-Json -Depth 8));$file.Write($bytes);$file.Flush($true) }
    finally { $file.Dispose() }
}
function Assert-OwnedFocusSnapshot {
    param($Expected, $Snapshot, [long]$Window=0, $OriginalBridge=$null)
    if (!$Snapshot -or $Snapshot.lockState -cne 'Unlocked') { throw 'FocusOwned: desktop not confirmed Unlocked.' }
    foreach ($key in @('pid','started','exe','launchId','session')) {
        if (!$Expected.$key -or $Snapshot.$key -cne $Expected.$key) { throw "FocusOwned: exact client identity differs ($key)." }
    }
    $windowOwner=$Expected.pid
    if ($Expected.terminalMode -ceq 'dedicated-wt-v1') {
        $b=$Snapshot.bridge
        if (!$Expected.terminalTitle -or $b.contract -cne 'owned-dedicated-terminal-v1' -or $b.console -le 0 -or
            $b.consoleClass -cne 'PseudoConsoleWindow' -or $Expected.consoleCreatorPid -le 0 -or
            $b.consolePid -ne $Expected.consoleCreatorPid -or $b.supervisorPid -ne $Expected.consoleCreatorPid -or
            $b.consoleRootOwner -ne $Snapshot.hwnd -or $b.title -cne $Expected.terminalTitle -or
            $b.singleSelectedTab -isnot [bool] -or !$b.singleSelectedTab -or $b.hostPid -le 0 -or
            !$b.hostStarted -or $b.hostExe -notmatch '[\\/]WindowsApps[\\/]Microsoft\.WindowsTerminal_[^\\/]+[\\/]WindowsTerminal\.exe$' -or
            $b.hostClass -cne 'CASCADIA_HOSTING_WINDOW_CLASS' -or $b.hostSession -ne $b.clientSession -or
            $b.helperPid -le 0 -or $b.supervisorPid -le 0 -or !$b.supervisorExe -or !$b.supervisorStarted -or
            @($b.consolePids).Count -ne 3 -or @($b.consolePids | Select-Object -Unique).Count -ne 3 -or
            $b.consolePids -notcontains $Expected.pid -or $b.consolePids -notcontains $b.helperPid -or
            $b.consolePids -notcontains $b.supervisorPid) { throw 'FocusOwned: dedicated console/window binding not confirmed.' }
        if ($OriginalBridge) {
            foreach ($key in @('contract','console','consolePid','consoleClass','consoleRootOwner','title',
                'hostPid','hostExe','hostStarted','hostSession','clientSession','supervisorPid','supervisorExe','supervisorStarted')) {
                if ($b.$key -cne $OriginalBridge.$key) { throw "FocusOwned: original window binding changed ($key)." }
            }
        }
        $windowOwner=$b.hostPid
    } elseif ($Snapshot.bridge) { throw 'FocusOwned: dedicated binding requires original dedicated launch mode.' }
    if ($Snapshot.hwnd -le 0 -or ($Window -and $Snapshot.hwnd -ne $Window) -or
        $Snapshot.windowPid -ne $windowOwner -or $Snapshot.root -ne $Snapshot.hwnd -or
        $Snapshot.rootOwner -ne $Snapshot.hwnd -or $Snapshot.rootPid -ne $windowOwner -or
        $Snapshot.rootOwnerPid -ne $windowOwner) { throw 'FocusOwned: exact owned HWND/root/rootowner not confirmed.' }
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
        Assert-OwnedFocusSnapshot $Expected $current $before.hwnd $before.bridge
        if ($before.foreground -eq $before.hwnd -and $current.foreground -ne $before.hwnd) {
            throw 'FocusOwned: focus lost after already-foreground observation; no reactivation.'
        }
        if ($current.foreground -ne $before.hwnd) {
            $called=$true
            $accepted=& $Activate $before.hwnd
            if ($accepted -isnot [bool] -or !$accepted) { throw 'FocusOwned: OS refused activation; no retry/input/capture.' }
        }
        $after=& $ReadSnapshot
        Assert-OwnedFocusSnapshot $Expected $after $before.hwnd $before.bridge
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
