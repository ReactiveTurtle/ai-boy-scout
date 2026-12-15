param([switch]$SelfTest)

function Get-LiveChromeWindowSnapshot($Process) {
    $Process.Refresh()
    $window = $Process.MainWindowHandle
    if ($Process.HasExited -or $null -eq $window -or $window -eq [IntPtr]::Zero) { return $null }
    $creation = $Process.StartTime.ToUniversalTime().ToFileTimeUtc()
    $Process.Refresh()
    $confirmed = $Process.MainWindowHandle
    if ($Process.HasExited -or $null -eq $confirmed -or $confirmed -ne $window) { return $null }
    return @{ Window = $window; Creation = $creation }
}

if ($SelfTest) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
    foreach ($case in @('null','zero','exited','changed','vanished','live')) {
        $process = [pscustomobject]@{ MainWindowHandle = [IntPtr]123; HasExited = $false; StartTime = [DateTime]::UtcNow; Reads = 0; Case = $case }
        if ($case -eq 'null') { $process.MainWindowHandle = $null }
        if ($case -eq 'zero') { $process.MainWindowHandle = [IntPtr]::Zero }
        if ($case -eq 'exited') { $process.HasExited = $true }
        $process | Add-Member -MemberType ScriptMethod -Name Refresh -Value {
            $this.Reads++
            if ($this.Reads -eq 2 -and $this.Case -eq 'changed') { $this.MainWindowHandle = [IntPtr]456 }
            if ($this.Reads -eq 2 -and $this.Case -eq 'vanished') { $this.MainWindowHandle = $null; $this.HasExited = $true }
        }
        $snapshot = Get-LiveChromeWindowSnapshot $process
        if ($case -eq 'live') {
            if ($null -eq $snapshot -or $snapshot.Window.ToInt64() -ne 123 -or $snapshot.Creation -ne $process.StartTime.ToUniversalTime().ToFileTimeUtc()) { throw 'Stable window snapshot failed.' }
        } elseif ($null -ne $snapshot) { throw ('Invalid process accepted: ' + $case) }
    }
    Write-Output 'PASS native window discovery: null, zero, exited, changed and vanished windows refused; stable handle/creation preserved. No Chrome or input used.'
}
