param(
    [ValidateSet('Run','Root','Custodian')][string]$Mode = 'Run',
    [Parameter(Mandatory)][string]$Evidence,
    [string]$JobName,
    [string]$Generation
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Evidence = [IO.Path]::GetFullPath($Evidence)
$self = $PSCommandPath
$exe = (Get-Process -Id $PID).Path
function Save($name, $value) {
    $value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $Evidence $name) -Encoding utf8
}
function Identity($p) { @{ pid = $p.Id; start = $p.StartTime.ToUniversalTime().ToString('O') } }
function Own-Process($identity) {
    $p = Get-Process -Id $identity.pid -ErrorAction SilentlyContinue
    if ($null -ne $p -and $p.StartTime.ToUniversalTime().ToString('O') -eq $identity.start) { return $p }
    return $null
}
function Wait-File($name) {
    $path = Join-Path $Evidence $name
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        try {
            if (Test-Path -LiteralPath $path) {
                return Get-Content -Raw -LiteralPath $path | ConvertFrom-Json -DateKind String -ErrorAction Stop
            }
        } catch { if ([DateTime]::UtcNow -ge $deadline) { throw } }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Deadline waiting for $name"
}
function Assert($condition, $text) { if (!$condition) { throw "ASSERT: $text" }; Write-Host "PASS: $text" }
function Start-Worker($kind, $label) {
    $script = if ($kind -in @('Leaf','Observe')) { Join-Path $PSScriptRoot 'Run.ps1' } else { $self }
    $si = [Diagnostics.ProcessStartInfo]::new($exe)
    $si.UseShellExecute = $false
    $si.RedirectStandardOutput = $true; $si.RedirectStandardError = $true
    $argsList = @('-NoProfile','-File',$script,'-Mode',$kind,'-Evidence',$Evidence,'-JobName',$JobName)
    if ($script -eq $self) { $argsList += @('-Generation',$Generation) }
    foreach ($a in $argsList) { $si.ArgumentList.Add($a) }
    $p = [Diagnostics.Process]::Start($si)
    # Drain both pipes asynchronously, bounded by these inert workers' lifecycle.
    $worker = @{ process = $p; identity = (Identity $p); stdout = $p.StandardOutput.ReadToEndAsync(); stderr = $p.StandardError.ReadToEndAsync(); label = $label }
    $script:workers.Add($worker)
    Save "$label-launch.json" @{ identity = $worker.identity; role = $kind; command = @($exe) + $argsList; cwd = (Get-Location).Path; at = [DateTime]::UtcNow.ToString('O') }
    return $worker
}
function Wait-Worker($w, $milliseconds = 15000, [switch]$NoDrain) {
    if (!$w.process.WaitForExit($milliseconds)) { throw "Deadline waiting for own $($w.label)" }
    Save "$($w.label)-exit.json" @{ identity = $w.identity; exitCode = $w.process.ExitCode; exitedAt = $w.process.ExitTime.ToUniversalTime().ToString('O') }
    # Descendants can retain a redirected pipe after root dies. EOF is not root exit.
    if ($NoDrain) { return }
    $drained = [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($w.stdout,$w.stderr),1000)
    Save "$($w.label)-streams.json" @{ complete = $drained; at = [DateTime]::UtcNow.ToString('O') }
    if (!$drained) { return } # Keep evidence pending; never delay QUERY until leaf deadline.
    $w.stdout.GetAwaiter().GetResult() | Set-Content (Join-Path $Evidence "$($w.label)-stdout.txt")
    $w.stderr.GetAwaiter().GetResult() | Set-Content (Join-Path $Evidence "$($w.label)-stderr.txt")
}
function Observe($label) {
    $w = Start-Worker 'Observe' $label
    Wait-Worker $w
    Assert ($w.process.ExitCode -eq 0) "$label fresh QUERY observer exited 0"
    $observation = Wait-File 'observer.json'
    Save "$label.json" $observation
    return $observation
}
function Check-Custodian($ready) {
    return ($ready.generation -eq $Generation -and $ready.originalJobName -ceq $JobName -and
        $null -ne (Own-Process $ready.identity))
}
$workers = [Collections.Generic.List[object]]::new()
try {
    Add-Type -Path (Join-Path $PSScriptRoot 'NativeJob.cs')
    if ($Mode -eq 'Custodian') {
        $handle = [SpikeJob]::OpenQuery($JobName)
        try {
            Save 'custodian-ready.json' @{ identity = (Identity (Get-Process -Id $PID)); generation = $Generation; originalJobName = $JobName; flags = [SpikeJob]::Flags($handle); acquired = 'explicit OpenJobObject QUERY, inherit=false' }
            $deadline = [DateTime]::UtcNow.AddSeconds(120)
            while (!(Test-Path (Join-Path $Evidence 'custodian-release')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        } finally { [SpikeJob]::CloseHandle($handle) | Out-Null }
        Save 'custodian-closed.json' @{ generation = $Generation; originalJobName = $JobName }
        exit 0
    }
    if ($Mode -eq 'Root') {
        $handle = [SpikeJob]::Create($JobName)
        try {
            [SpikeJob]::AssignSelf($handle)
            Save 'root.json' @{ identity = (Identity (Get-Process -Id $PID)); generation = $Generation; originalJobName = $JobName; flags = [SpikeJob]::Flags($handle) }
            $leaf = Start-Worker 'Leaf' 'leaf'
            $null = Wait-File 'leaf.json'
            $ack = Wait-File 'custodian-ack.json'
            if (!(Check-Custodian $ack)) { throw 'Custodian ack identity/generation mismatch' }
            Save 'root-ack.json' $ack
            # A bounded fallback only; the parent intentionally crashes this own root.
            Start-Sleep -Seconds 90
        } finally { [SpikeJob]::CloseHandle($handle) | Out-Null }
        exit 0
    }
    if (Test-Path -LiteralPath $Evidence) { throw 'Evidence must be new; inspect original receipt before any retry' }
    New-Item -ItemType Directory -Path $Evidence | Out-Null
    $base = $Evidence
    Save 'operation.json' @{ operationId = (Split-Path $Evidence -Leaf); verifier = $env:BOY_SCOUT_VERIFY_SESSION; started = [DateTime]::UtcNow.ToString('O'); baseline = '859ccbcdaaf55ad59973350aab48db17c4abed0b' }
    $results = @()
    foreach ($loseCustodian in @($false,$true)) {
        $Evidence = Join-Path $base $(if ($loseCustodian) { 'custodian-lost' } else { 'custodian-held' })
        New-Item -ItemType Directory -Path $Evidence | Out-Null
        $Generation = [Guid]::NewGuid().ToString('N')
        $JobName = "Local\Wish29Custodian-$Generation"
        $workers.Clear()
        $leafIdentity = $null
        try {
            $root = Start-Worker 'Root' 'root'
            $rootInfo = Wait-File 'root.json'
            $leafIdentity = Wait-File 'leaf.json'
            Assert ($rootInfo.identity.pid -eq $root.identity.pid -and $rootInfo.identity.start -eq $root.identity.start -and $rootInfo.flags -eq 0 -and $rootInfo.originalJobName -ceq $JobName -and $rootInfo.generation -eq $Generation) 'original Job/root identity pinned; no kill/breakaway flags'
            $keeper = Start-Worker 'Custodian' 'custodian'
            $ready = Wait-File 'custodian-ready.json'
            Assert ((Check-Custodian $ready) -and $ready.identity.pid -eq $keeper.identity.pid -and $ready.identity.start -eq $keeper.identity.start -and $ready.flags -eq 0) 'explicit custodian QUERY handle ready; PID/start/generation/name pinned'
            Save 'custodian-ack.json' $ready
            $rootAck = Wait-File 'root-ack.json'
            Assert ((Check-Custodian $rootAck) -and $rootAck.identity.pid -eq $ready.identity.pid -and $rootAck.identity.start -eq $ready.identity.start) 'root acknowledged exact custodian before crash'
            $before = Observe 'before-crash'
            Assert ($before.state -eq 'members' -and $rootInfo.identity.pid -in $before.pids -and $leafIdentity.pid -in $before.pids -and $ready.identity.pid -notin $before.pids -and $before.flags -eq 0) 'original Job contains root+leaf, not independent custodian'
            Assert ($null -ne (Own-Process $rootInfo.identity)) 'own root identity matches before crash'
            $root.process.Kill() # Own Process object only; never tree termination.
            Wait-Worker $root -NoDrain
            $after = Observe 'after-root-crash'
            Assert ((Check-Custodian $ready) -and $after.state -eq 'members' -and $leafIdentity.pid -in $after.pids -and $rootInfo.identity.pid -notin $after.pids -and $null -ne (Own-Process $leafIdentity)) 'fresh QUERY recovers surviving leaf with original custodian alive'
            if ($loseCustodian) {
                Assert (Check-Custodian $ready) 'exact own custodian identity matches before loss'
                $keeper.process.Kill()
                Wait-Worker $keeper
                $lost = Observe 'after-custodian-loss'
                $proof = if (!(Check-Custodian $ready)) { 'Unknown' } else { throw 'Custodian unexpectedly alive' }
                Save 'proof.json' @{ executionState = $proof; observation = $lost; leafIdentity = $leafIdentity; leafAlive = ($null -ne (Own-Process $leafIdentity)); generation = $Generation; originalJobName = $JobName; reason = 'Original custodian lost; missing is not quiescence' }
                Assert ($lost.state -eq 'missing' -and $lost.error -eq 2 -and $null -ne (Own-Process $leafIdentity) -and $proof -eq 'Unknown') 'custodian loss: fresh missing/error2 with live leaf; proof stays Unknown'
            }
            New-Item -ItemType File -Path (Join-Path $Evidence 'release') | Out-Null
            $leafProcess = Own-Process $leafIdentity
            Assert ($null -ne $leafProcess -and $leafProcess.WaitForExit(15000)) 'own leaf exits normally through release gate'
            $final = Observe 'after-leaf-release'
            if (!$loseCustodian) {
                Assert ((Check-Custodian $ready) -and $final.state -eq 'empty' -and $final.pids.Count -eq 0 -and $final.flags -eq 0) 'original Job queryable EMPTY while exact custodian still holds handle'
                Save 'proof.json' @{ executionState = 'ContainedFixtureEmpty'; observation = $final; custodian = $ready; outcome = 'Unknown'; scope = 'Own inert inherited leaf only; not arbitrary commands or guard admission' }
                New-Item -ItemType File -Path (Join-Path $Evidence 'custodian-release') | Out-Null
                Wait-Worker $keeper
                Assert ($keeper.process.ExitCode -eq 0) 'custodian normal release closes handle and exits 0'
            } else {
                Assert ($final.state -eq 'missing') 'later leaf exit does not restore lost custody proof'
            }
            $results += @{ scenario = (Split-Path $Evidence -Leaf); status = 'ExperimentCompleted'; originalJobName = $JobName; generation = $Generation }
        } finally {
            # Release files affect only this unique inert fixture. Leaf is never killed.
            New-Item -ItemType File -Path (Join-Path $Evidence 'release') -Force | Out-Null
            New-Item -ItemType File -Path (Join-Path $Evidence 'custodian-release') -Force | Out-Null
            foreach ($w in $workers) {
                if (!$w.process.HasExited) {
                    if ($w.label -ne 'custodian') { $w.process.Kill() }
                    elseif (!$w.process.WaitForExit(15000)) { $w.process.Kill() }
                }
                Wait-Worker $w
            }
            if ($null -eq $leafIdentity -and (Test-Path (Join-Path $Evidence 'leaf.json'))) { $leafIdentity = Wait-File 'leaf.json' }
            if ($null -ne $leafIdentity) {
                $remaining = Own-Process $leafIdentity
                if ($null -ne $remaining -and !$remaining.WaitForExit(110000)) { throw 'Own leaf deadline exceeded; no tree/leaf kill attempted' }
            }
            foreach ($w in $workers) { Wait-Worker $w }
            Save 'cleanup.json' @{ workersExited = @($workers | ForEach-Object { @{ role = $_.label; identity = $_.identity; exited = $_.process.HasExited } }); leafIdentity = $leafIdentity; leafAlive = ($null -ne $leafIdentity -and $null -ne (Own-Process $leafIdentity)) }
            $Evidence = $base
        }
    }
    Save 'results.json' $results
    $results | ConvertTo-Json -Depth 6
} catch {
    if (Test-Path -LiteralPath $Evidence) { $_ | Out-String | Set-Content (Join-Path $Evidence "error-$Mode-$PID.txt") }
    throw
}
