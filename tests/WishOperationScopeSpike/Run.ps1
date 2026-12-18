param(
    [ValidateSet('Run','Root','Bridge','Leaf','Observe')][string]$Mode = 'Run',
    [Parameter(Mandatory)][string]$Evidence,
    [string]$JobName,
    [switch]$Delegate
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$self = $PSCommandPath
$Evidence = [IO.Path]::GetFullPath($Evidence)
$exe = (Get-Process -Id $PID).Path
function Save($name, $value) {
    $value | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Evidence $name) -Encoding utf8
}
function Identity($process) {
    @{ pid = $process.Id; start = $process.StartTime.ToUniversalTime().ToString('O') }
}
function Start-Worker($kind, [switch]$External) {
    $argsList = @('-NoProfile','-File',$self,'-Mode',$kind,'-Evidence',$Evidence,'-JobName',$JobName)
    if ($External) { $argsList += '-Delegate' }
    $si = [Diagnostics.ProcessStartInfo]::new($exe)
    $si.UseShellExecute = $false
    foreach ($a in $argsList) { $si.ArgumentList.Add($a) }
    [Diagnostics.Process]::Start($si)
}
function Wait-File($name) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    $path = Join-Path $Evidence $name
    while (!(Test-Path -LiteralPath $path)) {
        if ([DateTime]::UtcNow -gt $deadline) { throw "Deadline waiting for $name" }
        Start-Sleep -Milliseconds 100
    }
    # Writers close the file before returning; tolerate the brief creation/write interval.
    do {
        try { return Get-Content -Raw -LiteralPath $path | ConvertFrom-Json -DateKind String -ErrorAction Stop }
        catch { if ([DateTime]::UtcNow -gt $deadline) { throw }; Start-Sleep -Milliseconds 100 }
    } while ($true)
}
function Own-Process($identity) {
    $p = Get-Process -Id $identity.pid -ErrorAction SilentlyContinue
    if ($null -ne $p -and $p.StartTime.ToUniversalTime().ToString('O') -eq $identity.start) { return $p }
    return $null
}
function Assert($condition, $text) { if (!$condition) { throw "ASSERT: $text" }; Write-Output "PASS: $text" }
function Test-DelegatedLeafOutsideJob($observation, $rootId, $leafId) {
    return ($observation.state -eq 'members' -and $rootId -in $observation.pids -and $leafId -notin $observation.pids)
}

try {
    if ($Mode -eq 'Leaf') {
        Save 'leaf.json' (Identity (Get-Process -Id $PID))
        $deadline = [DateTime]::UtcNow.AddSeconds(100)
        while (!(Test-Path (Join-Path $Evidence 'release')) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 100
        }
        exit 0
    }
    if ($Mode -eq 'Bridge') {
        $leaf = Start-Worker 'Leaf'
        Save 'bridge.json' @{ identity = (Identity (Get-Process -Id $PID)); leaf = (Identity $leaf) }
        exit 0
    }
    Add-Type -Path (Join-Path $PSScriptRoot 'NativeJob.cs')
    if ($Mode -eq 'Observe') {
        Save 'observer.json' ([SpikeJob]::Observe($JobName))
        exit 0
    }
    if ($Mode -eq 'Root') {
        $job = [SpikeJob]::Create($JobName)
        $nested = [IntPtr]::Zero
        try {
            $collision = [SpikeJob]::Collision($JobName)
            [SpikeJob]::AssignSelf($job)
            if (!$Delegate) {
                $nested = [SpikeJob]::Create("$JobName-nested")
                [SpikeJob]::AssignSelf($nested)
            }
            Save 'root.json' @{ identity = (Identity (Get-Process -Id $PID)); collision = $collision; flags = [SpikeJob]::Flags($job) }
            if ($Delegate) {
                # WMI provider creates only this inert fixture; no service or arbitrary command.
                $command = '"{0}" -NoProfile -File "{1}" -Mode Leaf -Evidence "{2}"' -f $exe,$self,$Evidence
                try {
                    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $command }
                    Save 'delegation.json' @{ returnValue = $r.ReturnValue; pid = $r.ProcessId }
                } catch { Save 'delegation.json' @{ error = $_.Exception.Message }; exit 3 }
            } else {
                $bridge = Start-Worker 'Bridge'
                if (!$bridge.WaitForExit(35000) -or $bridge.ExitCode -ne 0) { throw 'Bridge failed/deadline' }
            }
            $null = Wait-File 'leaf.json'
            Save 'ready.json' @{ ready = $true }
            Start-Sleep -Seconds 90
        } finally {
            if ($nested -ne [IntPtr]::Zero) { [SpikeJob]::CloseHandle($nested) | Out-Null }
            [SpikeJob]::CloseHandle($job) | Out-Null
        }
        exit 0
    }

    if (Test-Path -LiteralPath $Evidence) { throw 'Evidence must be a new directory (no repeated operation)' }
    New-Item -ItemType Directory -Path $Evidence | Out-Null
    Save 'operation.json' @{ operationId = (Split-Path $Evidence -Leaf); started = [DateTime]::UtcNow.ToString('O'); verifier = $env:BOY_SCOUT_VERIFY_SESSION }
    $predicateResults = @()
    foreach ($case in @(
        @{ name = 'members-root-present-leaf-absent'; state = 'members'; pids = @(11); expected = $true },
        @{ name = 'missing-even-with-synthetic-root'; state = 'missing'; pids = @(11); expected = $false },
        @{ name = 'empty-even-with-synthetic-root'; state = 'empty'; pids = @(11); expected = $false },
        @{ name = 'members-root-absent'; state = 'members'; pids = @(33); expected = $false },
        @{ name = 'members-leaf-present'; state = 'members'; pids = @(11,22); expected = $false }
    )) {
        $actual = Test-DelegatedLeafOutsideJob $case 11 22
        Assert ($actual -eq $case.expected) "delegation predicate: $($case.name) => $actual"
        $predicateResults += @{ name = $case.name; expected = $case.expected; actual = $actual }
    }
    Save 'predicate-tests.json' $predicateResults
    $results = @()
    foreach ($external in @($false,$true)) {
        $base = $Evidence
        $Evidence = Join-Path $base $(if ($external) { 'delegated' } else { 'inherited' })
        New-Item -ItemType Directory -Path $Evidence | Out-Null
        $JobName = 'Local\Wish29Spike-' + [Guid]::NewGuid().ToString('N')
        $root = $null; $leafIdentity = $null
        try {
            $root = Start-Worker 'Root' -External:$external
            $rootInfo = Wait-File 'root.json'
            Assert ($rootInfo.collision -eq 183 -and $rootInfo.flags -eq 0) 'unique Job collision checked; limits zero (no kill/breakaway)'
            if ($external) {
                $delegation = Wait-File 'delegation.json'
                if ($delegation.PSObject.Properties['error'] -or $delegation.returnValue -ne 0) {
                    $results += @{ scenario = 'delegated'; status = 'Partial'; detail = $delegation }
                    continue
                }
            }
            $null = Wait-File 'ready.json'
            $leafIdentity = Wait-File 'leaf.json'
            if ($external) { Assert ($delegation.pid -eq $leafIdentity.pid) 'CIM ProcessId matches own leaf identity PID' }
            if (!$external) {
                $bridgeInfo = Wait-File 'bridge.json'
                Assert ($null -eq (Own-Process $bridgeInfo.identity)) 'intermediate bridge exited'
            }
            $names = @($JobName)
            if (!$external) { $names += "$JobName-nested" }
            foreach ($name in $names) {
                $JobName = $name
                $observer = Start-Worker 'Observe'
                Assert ($observer.WaitForExit(15000) -and $observer.ExitCode -eq 0) 'pre-crash fresh observer completed'
                $before = Wait-File 'observer.json'
                Save $(if ($name.EndsWith('-nested')) { 'before-crash-nested.json' } else { 'before-crash.json' }) $before
                if (!$external) { Assert ($leafIdentity.pid -in $before.pids) 'leaf membership established before crash' }
                else { Assert (Test-DelegatedLeafOutsideJob $before $rootInfo.identity.pid $leafIdentity.pid) 'pre-crash Job has members and original root, but not CIM-created leaf' }
            }
            # Kill only the exact root created here; never kill a tree.
            Assert ($null -ne (Own-Process $rootInfo.identity)) 'own root identity matches before crash'
            $root.Kill()
            Assert ($root.WaitForExit(10000)) 'own root crash completed'
            $reopen = @()
            foreach ($name in $names) {
                $JobName = $name
                $observer = Start-Worker 'Observe'
                Assert ($observer.WaitForExit(15000) -and $observer.ExitCode -eq 0) 'fresh observer completed'
                $observation = Wait-File 'observer.json'
                Save $(if ($name.EndsWith('-nested')) { 'after-crash-nested.json' } else { 'after-crash.json' }) $observation
                if ($external) {
                    Assert ($observation.state -in @('empty','missing') -and $leafIdentity.pid -notin $observation.pids) 'delegated leaf outside Job; Job empty/missing'
                } else {
                    # The hypothesis under test is NOT a prerequisite for collecting evidence.
                    Assert ($observation.state -eq 'missing' -or ($observation.state -eq 'members' -and $leafIdentity.pid -in $observation.pids)) 'post-crash result is missing or recovered membership (never infer quiescence)'
                }
                Assert ($null -ne (Own-Process $leafIdentity)) 'leaf lives after fresh observer exits (missing does not imply quiescence)'
                Save $(if ($name.EndsWith('-nested')) { 'live-leaf-after-crash-nested.json' } else { 'live-leaf-after-crash.json' }) @{ identity = $leafIdentity; identityMatched = $true; jobState = $observation.state }
                $reopen += @{ name = $name; state = $observation.state; leafAlive = $true }
            }
            New-Item -ItemType File -Path (Join-Path $Evidence 'release') | Out-Null
            $leafProcess = Own-Process $leafIdentity
            if ($null -ne $leafProcess) { Assert ($leafProcess.WaitForExit(15000)) 'leaf exited through own release gate' }
            foreach ($name in $names) {
                $JobName = $name
                $observer = Start-Worker 'Observe'
                Assert ($observer.WaitForExit(15000) -and $observer.ExitCode -eq 0) 'post-release fresh observer completed'
                $final = Wait-File 'observer.json'
                Save $(if ($name.EndsWith('-nested')) { 'after-release-nested.json' } else { 'after-release.json' }) $final
                Assert ($final.state -in @('empty','missing')) "post-release state accurately reported: $($final.state)"
            }
            $results += @{ scenario = $(if ($external) { 'delegated' } else { 'inherited+nested' }); status = 'PASS'; reopen = $reopen }
        } finally {
            # Release even on assertion failure. Identity checks before any own-process cleanup.
            New-Item -ItemType File -Path (Join-Path $Evidence 'release') -Force | Out-Null
            if ($null -ne $root -and !$root.HasExited) { $root.Kill(); $null = $root.WaitForExit(10000) }
            if ($null -eq $leafIdentity -and (Test-Path (Join-Path $Evidence 'leaf.json'))) { $leafIdentity = Wait-File 'leaf.json' }
            if ($null -ne $leafIdentity) {
                $remaining = Own-Process $leafIdentity
                if ($null -ne $remaining -and !$remaining.WaitForExit(15000)) { $remaining.Kill(); $null = $remaining.WaitForExit(10000) }
            }
            $Evidence = $base
        }
    }
    Save 'results.json' $results
    $results | ConvertTo-Json -Depth 5
} catch {
    if (Test-Path -LiteralPath $Evidence) { $_ | Out-String | Set-Content (Join-Path $Evidence "error-$Mode-$PID.txt") }
    throw
}
