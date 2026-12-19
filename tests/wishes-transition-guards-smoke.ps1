#requires -Version 7.5
param([string]$QueueScript)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $env:LOCALAPPDATA ('Temp/opencode/queue-transition-guards-fixture-'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
if ($QueueScript) { Copy-Item $QueueScript (Join-Path $repo 'scripts/wishes.ps1') }
function Check($ok,$message) { if (!$ok) { throw $message } }
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/') | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
& $cli add -Title 'Own guarded task' | Out-Null
& $cli add -Title 'Own pending dependency' | Out-Null
$task=& $cli claim -Id 1 -Session ses_transition_fixture -Agent pool-1
$queue=Join-Path $repo '.agent-work/wishes'
$child=$null
$checks=0
Write-Host "Own transition fixture: $proof"
try {
    # Real interrupted own lifecycle, never a production task or command.
    $init=Join-Path $proof 'interrupted.ps1'
    @"
. '$repo/scripts/workspace-lock.ps1'
. '$repo/scripts/wish-lock-lifecycle.ps1'
`$a=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_transition_fixture' 'inert transition fixture'
Update-WorkspaceOperation `$a Queued @{position=1;queuedCount=1} `$null
Update-WorkspaceOperation `$a Acquired `$null `$null
Update-WorkspaceOperation `$a Executing `$null `$null
[IO.File]::WriteAllText('$proof/request.txt',`$a.data.requestId)
[Environment]::Exit(17)
"@ | Set-Content $init
    $info=[Diagnostics.ProcessStartInfo]::new('pwsh');$info.UseShellExecute=$false
    foreach ($key in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_LOCK_PARENT')) { [void]$info.Environment.Remove($key) }
    foreach ($arg in @('-NoProfile','-File',$init)) { $info.ArgumentList.Add($arg) }
    $child=[Diagnostics.Process]::Start($info)
    Check ($child.WaitForExit(30000) -and $child.ExitCode -eq 17) 'Own interruption failed; no retry.'
    $id=[IO.File]::ReadAllText((Join-Path $proof 'request.txt'))
    $view=& $cli inspect-operation -Id 1 -Session ses_transition_fixture -RequestId $id
    Check ($view.reasonCode -eq 'LegacyScopeIncomplete') 'Own legacy fixture not Unknown.'
    & $cli resolve-interrupted -Id 1 -Session ses_transition_fixture -RequestId $id -ExpectedRevision $view.revision -Reason 'Explicit own fixture decision only' -AcceptUnknownScope | Out-Null
    $base=& $cli list -Id 1
    $baseJson=$base | Select-Object * -ExcludeProperty File,Status | ConvertTo-Json -Depth 12
    $op=$base.LockOperations[0]
    $path=Join-Path "$($op.lockPath).operations" "$id.json"
    $receipt=[IO.File]::ReadAllBytes($path)
    function Seed([string]$state,[scriptblock]$change) {
        $row=$baseJson | ConvertFrom-Json -DateKind String
        $row | Add-Member -Force NoteProperty Block ([pscustomobject]@{id='fixture-block';kind='wish-dependency';reason='Own pending dependency';dependsOn=@(2);createdAt=[DateTimeOffset]::UtcNow.ToString('o')})
        if ($change) { & $change $row }
        # ONLY this isolated fixture registry; seed historical states to exercise bypasses.
        Get-ChildItem $queue -Filter '000001-*.json' | Remove-Item
        $file=Join-Path $queue "000001-$state-Own-guarded-task.json"
        [IO.File]::WriteAllText($file,($row | ConvertTo-Json -Depth 12))
    }
    function Deny([string]$action,[string]$label) {
        $before=& $cli list -Id 1
        $bytes=[IO.File]::ReadAllBytes($before.File)
        $errorText=$null
        try { & $cli -Action $action -Id 1 -Session ses_transition_fixture -Reason fixture -DependsOn 2 -ExpectedBlock fixture-block -IdleMessage msg_fixture | Out-Null }
        catch { $errorText=$_.Exception.Message }
        Check ($errorText -match 'inspect-operation|исходную доставку') "$label/${action}: guard did not reject ($errorText)"
        $after=& $cli list -Id 1
        Check ($before.File -ceq $after.File -and [Convert]::ToBase64String($bytes) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File))) "$label/$action changed metadata on denial."
        $script:checks++
    }
    $matrix=[ordered]@{waiting=@('block','defer','cancel','resume');blocked=@('wait','block','defer','cancel','resume','prepare-resume');deferred=@('wait','defer','cancel','resume');active=@('wait','block','defer','cancel','finish')}
    foreach ($state in $matrix.Keys) {
        Seed $state { param($r) $r.PSObject.Properties.Remove('OperationResolutions') }
        foreach ($action in $matrix[$state]) { Deny $action "$state/Unknown" }
    }
    foreach ($state in $matrix.Keys) {
        Seed $state { param($r) $r.PSObject.Properties.Remove('OperationResolutions');$r.LockOperations[0].phase='Delegating';$r.LockOperations[0] | ConvertTo-Json -Depth 12 | Set-Content $path }
        foreach ($action in $matrix[$state]) { Deny $action "$state/Delegating-Unknown" }
    }
    [IO.File]::WriteAllBytes($path,$receipt)
    foreach ($fault in @('corrupt','denied','held','reused','live')) {
        $handle=$null
        try {
            if ($fault -eq 'corrupt') { '{corrupt' | Set-Content $path }
            if ($fault -eq 'denied') { $handle=[IO.File]::Open($path,'Open','ReadWrite','None') }
            if ($fault -eq 'held') { $handle=[IO.File]::Open($path,'Open','ReadWrite','Read') }
            foreach ($state in $matrix.Keys) {
                Seed $state {
                    param($r)
                    if ($fault -in @('reused','live')) {
                        $r.LockOperations[0].processId=$PID
                        $r.LockOperations[0].processStartedAt=if ($fault -eq 'live') { [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().ToString('o') } else { [DateTimeOffset]::UtcNow.AddHours(-1).ToString('o') }
                        $r.LockOperations[0] | ConvertTo-Json -Depth 12 | Set-Content $path
                    }
                }
                $fresh=& $cli inspect-operation -Id 1 -Session ses_transition_fixture -RequestId $id
                Check (!$fresh.transitionAllowed) "$fault unexpectedly allowed transition."
                Check ($fresh.reasonCode -eq $(if ($fault -in @('held','live')) {'LiveScope'} else {'UnknownEvidenceUnavailable'})) "$fault classified incorrectly: $($fresh.reasonCode)"
                foreach ($action in $matrix[$state]) { Deny $action "$state/$fault" }
            }
        } finally { if ($handle) { $handle.Dispose() };[IO.File]::WriteAllBytes($path,$receipt) }
    }
    # Valid decision permits conservative block, not retry/admission through dependency.
    Seed waiting
    $blocked=& $cli block -Id 1 -Session ses_transition_fixture -DependsOn 2 -Reason 'Own dependency block'
    Check ($blocked.Status -eq 'blocked' -and $blocked.OperationResolutions[0].outcome -eq 'Unknown' -and ($blocked.LockOperations | ConvertTo-Json -Depth 12 -Compress) -ceq ($base.LockOperations | ConvertTo-Json -Depth 12 -Compress)) 'Valid resolution failed conservative block/preservation.'
    foreach ($returnState in @('blocked','deferred')) {
        Seed $returnState
        $waiting=& $cli wait -Id 1 -Session ses_transition_fixture
        Check ($waiting.Status -eq 'waiting' -and $waiting.WaitReturnState -eq $returnState) 'Question return state lost.'
        '{corrupt' | Set-Content $path
        try { Deny resume "WaitReturnState/$returnState/corrupt" }
        finally { [IO.File]::WriteAllBytes($path,$receipt) }
        $returned=& $cli resume -Id 1 -Session ses_transition_fixture
        Check ($returned.Status -eq $returnState -and !$returned.WaitReturnState) 'Valid question return failed.'
    }
    # Current OS + synthetic old receipt exercises persisted quiescence through
    # actual CLI. This is NOT a real reboot or a caller-provided production proof.
    . (Join-Path $repo 'scripts/workspace-lock.ps1')
    . (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
    $snapshot=Get-WorkspaceReconciliationSystemSnapshot
    Check ($snapshot.state -eq 'Known') 'OS snapshot unavailable.'
    Seed waiting {
        param($r)
        $r.PSObject.Properties.Remove('OperationResolutions')
        $old=[DateTimeOffset]::Parse($snapshot.bootAt).AddDays(-1)
        $r.LockOperations[0].processId=2000000000
        $r.LockOperations[0].processStartedAt=$old.ToString('o')
        $r.LockOperations[0].createdAt=$old.AddSeconds(1).ToString('o')
        $r.LockOperations[0].updatedAt=$old.AddSeconds(2).ToString('o')
        $r.LockOperations[0] | ConvertTo-Json -Depth 12 | Set-Content $path
    }
    Deny resume 'Quiescence/not-persisted'
    $view=& $cli inspect-operation -Id 1 -Session ses_transition_fixture -RequestId $id
    Check ($view.transitionEligible -and $view.outcome -eq 'Unknown') 'Old receipt did not prove local quiescence.'
    & $cli reconcile-operation -Id 1 -Session ses_transition_fixture -RequestId $id -ExpectedRevision $view.revision | Out-Null
    $resumed=& $cli resume -Id 1 -Session ses_transition_fixture
    Check ($resumed.Status -eq 'active' -and $resumed.LockOperations[0].phase -eq 'Executing' -and !$resumed.OperationResolutions) 'Persisted quiescence failed resume/preservation.'
    $quiescentBlock=& $cli block -Id 1 -Session ses_transition_fixture -DependsOn 2 -Reason 'Own quiescence dependency block'
    & $cli wait -Id 1 -Session ses_transition_fixture | Out-Null
    $returned=& $cli resume -Id 1 -Session ses_transition_fixture
    Check ($returned.Status -eq 'blocked' -and $returned.Block.id -ceq $quiescentBlock.Block.id) 'Persisted quiescence failed WaitReturnState.'
    [IO.File]::WriteAllBytes($path,$receipt)
    # An uncertain delivery cannot escape via historical non-active task status.
    foreach ($delivery in @('Prepared','Sending','Unknown')) {
        foreach ($state in $matrix.Keys) {
            Seed $state { param($r) $r.PSObject.Properties.Remove('LockOperations');$r | Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state=$delivery}) }
            foreach ($action in $matrix[$state]) { Deny $action "$state/delivery-$delivery" }
        }
        Seed waiting { param($r) $r.PSObject.Properties.Remove('LockOperations');$r | Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state=$delivery});$r | Add-Member -Force NoteProperty WaitReturnState blocked }
        Deny resume "WaitReturnState/delivery-$delivery"
    }
    Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -ceq [Convert]::ToBase64String($receipt)) 'Original interrupted receipt changed.'
    @{passed=$true;denials=$checks;metadataUnchangedOnDenial=$true;freshOwnerResolution=$true;persistedQuiescence=$true;actualReboot=$false;productionQueueTouched=$false} | ConvertTo-Json | Set-Content (Join-Path $proof 'result.json')
    Write-Host "PASS transition guards ($checks denials): $proof"
} finally {
    if ($child) { if (!$child.HasExited) { $child.Kill($true);$child.WaitForExit() };$child.Dispose() }
}
