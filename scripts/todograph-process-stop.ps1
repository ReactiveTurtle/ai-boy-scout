function Stop-TodoGraphOwnedProcesses {
    param([object[]]$Targets)
    foreach ($target in $Targets) {
        $process = $null
        try {
            try { $process = [Diagnostics.Process]::GetProcessById([int]$target.ProcessId) }
            catch [ArgumentException] { continue } # Exact prior process already exited.
            # Pin the OS handle before comparing creation time. Subsequent Kill/Wait refer to
            # this process, never a new process which reuses its PID after the comparison.
            $null = $process.SafeHandle
            # Win32_Process.CreationDate has microsecond precision; native FILETIME has 100ns.
            $actualTicks = $process.StartTime.ToUniversalTime().Ticks
            $expectedTicks = ([DateTime]$target.CreationDate).ToUniversalTime().Ticks
            if (($actualTicks - ($actualTicks % 10)) -ne ($expectedTicks - ($expectedTicks % 10))) { continue }
            if (-not $process.HasExited) { $process.Kill() }
            if (-not $process.WaitForExit(15000)) { throw "Could not stop the exact TodoGraph process: $($target.ProcessId)." }
        } catch [InvalidOperationException] {
            if ($null -eq $process -or -not $process.HasExited) { throw }
        } finally { if ($null -ne $process) { $process.Dispose() } }
    }
}

function Repair-TodoGraphInterruptedStop {
    param(
        [Parameter(Mandatory=$true)][scriptblock]$Stop,
        [Parameter(Mandatory=$true)][scriptblock]$Register,
        [Parameter(Mandatory=$true)][scriptblock]$Start,
        [Parameter(Mandatory=$true)][scriptblock]$WaitReady
    )
    try { & $Stop }
    catch {
        $stopFailure = $_
        & $Register
        throw "Stop remains unconfirmed; startup task registration restored but no duplicate application was started. $($stopFailure.Exception.Message)"
    }
    & $Register
    & $Start
    & $WaitReady
}
