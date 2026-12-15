$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-process-stop.ps1')
$root = Join-Path (Get-Location) ('artifacts/interrupted-update-stop/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$script:children = [Collections.Generic.List[object]]::new()
$script:sequence = 0
function Start-OwnedFixture {
    $script:sequence++
    $ready = Join-Path $root "$script:sequence.ready.json"
    $node = (Get-Command node.exe).Source
    $entry = Join-Path $PSScriptRoot 'stop-fixture.mjs'
    $process = Start-Process -FilePath $node -ArgumentList @("`"$entry`"", "`"$ready`"") -PassThru -WindowStyle Hidden
    $script:children.Add($process)
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(10)
    while (-not (Test-Path -LiteralPath $ready)) { if ($process.HasExited -or [DateTimeOffset]::UtcNow -gt $deadline) { throw 'Owned fixture failed to start.' }; Start-Sleep -Milliseconds 20 }
    return [IO.File]::ReadAllText($ready) | ConvertFrom-Json
}
function Target($processId) { return Get-CimInstance Win32_Process -Filter "ProcessId=$processId" | Select-Object ProcessId, CreationDate }
function Check($condition, $message) { if (-not $condition) { throw $message } }
try {
    $first = Start-OwnedFixture
    $target = Target $first.pid
    Stop-TodoGraphOwnedProcesses -Targets @([PSCustomObject]@{ ProcessId=$first.pid; CreationDate=$target.CreationDate.AddDays(-1) })
    Check ((Invoke-RestMethod -Uri $first.url -TimeoutSec 3).status -eq 'ok') 'Creation identity mismatch killed a different process.'
    Stop-TodoGraphOwnedProcesses -Targets @($target)
    Check (-not (Get-CimInstance Win32_Process -Filter "ProcessId=$($first.pid)")) 'Exact native fixture process was not stopped.'
    Stop-TodoGraphOwnedProcesses -Targets @($target) # Late disappearance is already stopped, not an error.

    $installed = Join-Path $root 'installed-code.txt'; [IO.File]::WriteAllText($installed, 'unchanged')
    $registered = Join-Path $root 'registered'; $script:restarted = $null
    Repair-TodoGraphInterruptedStop -Stop { Stop-TodoGraphOwnedProcesses -Targets @($target) } `
        -Register { [IO.File]::WriteAllText($registered, 'restored') } `
        -Start { $script:restarted = Start-OwnedFixture } `
        -WaitReady { Check ((Invoke-RestMethod -Uri $script:restarted.url -TimeoutSec 3).version -eq 'unchanged') 'Unchanged application did not become ready.' }
    Check ((Test-Path -LiteralPath $registered) -and [IO.File]::ReadAllText($installed) -eq 'unchanged') 'Repair failed to restore registration or changed code.'

    Remove-Item -LiteralPath $registered
    $script:duplicateStarted = $false; $rejected = $false
    try {
        Repair-TodoGraphInterruptedStop -Stop { throw 'Owned unconfirmed live stop' } `
            -Register { [IO.File]::WriteAllText($registered, 'restored') } `
            -Start { $script:duplicateStarted = $true } -WaitReady { throw 'Must not wait for an unstarted process' }
    } catch { Check ($_.Exception.Message -like '*no duplicate application*') 'Unconfirmed stop lost its diagnostic.'; $rejected = $true }
    Check ($rejected -and (Test-Path -LiteralPath $registered) -and -not $script:duplicateStarted) 'Unconfirmed stop lost startup registration or started a duplicate.'
    Check ((Invoke-RestMethod -Uri $script:restarted.url -TimeoutSec 3).status -eq 'ok') 'Unconfirmed repair stopped the unrelated/live fixture.'
    $rejected = $false
    try { Repair-TodoGraphInterruptedStop -Stop {} -Register { [IO.File]::WriteAllText($registered, 'restored') } -Start {} -WaitReady { throw 'Owned readiness failure' } }
    catch { Check ($_.Exception.Message -eq 'Owned readiness failure') 'Readiness failure was hidden.'; $rejected = $true }
    Check ($rejected -and (Test-Path -LiteralPath $registered)) 'Readiness failure lost task registration.'
    $source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../scripts/install-todograph-autostart.ps1'))
    Check ($source.Contains('$stopAttempted = $true') -and $source.Contains('if ($stopAttempted -and -not $applicationStopped)') -and $source.Contains('Repair-TodoGraphInterruptedStop')) 'Actual updater does not wire pre-publish stop repair.'
    Check ($source.Contains('$preparedPlugin.ExecutionPossible') -and $source.Contains('Automatic code/data rollback is not authorized')) 'Post-execution rollback fence disappeared.'
    [IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; nativeProcessIdentity=$true; lateExit=$true; recoveredHttp=$true; noDuplicateOnUnconfirmedStop=$true; taskRegistrationModel=$true; installedCodeUnchanged=$true; readinessFailureVisible=$true; productionSchedulerFaultInjected=$false } | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Write-Output "PASS interrupted-stop recovery: native exact process identity/late exit/HTTP restart, registration restoration, no duplicate start, visible readiness failure. $root"
} finally {
    foreach ($child in $script:children) { if (-not $child.HasExited) { $child.Kill(); $child.WaitForExit() }; $child.Dispose() }
}
