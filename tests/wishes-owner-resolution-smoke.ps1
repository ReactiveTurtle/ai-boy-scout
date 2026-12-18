#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-owner-resolution-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function Reject([scriptblock]$command,[string]$message,[string]$pattern) {
    $rejected=$false
    try { & $command | Out-Null } catch { $rejected=$true; if ($pattern) { Check ($_.Exception.Message -match $pattern) "Wrong denial: $($_.Exception.Message)" }; Write-Host "Expected denial: $($_.Exception.Message)" }
    Check $rejected $message
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
$children=[Collections.Generic.List[object]]::new()
function Spawn([string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new('pwsh')
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach ($key in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_LOCK_PARENT')) { [void]$info.Environment.Remove($key) }
    foreach ($arg in @('-NoProfile')+$Arguments) { $info.ArgumentList.Add($arg) }
    $p=[Diagnostics.Process]::Start($info)
    $c=@{process=$p;out=$p.StandardOutput.ReadToEndAsync();err=$p.StandardError.ReadToEndAsync()};$children.Add($c)
    return $c
}
function Completed($c,[int]$exit=0) {
    Check ($c.process.WaitForExit(30000)) 'Own CLI process timeout; no retry.'
    $stdout=$c.out.GetAwaiter().GetResult();$stderr=$c.err.GetAwaiter().GetResult()
    Check ($c.process.ExitCode -eq $exit) "Own CLI exit $($c.process.ExitCode), expected $exit. $stderr $stdout"
    return $stdout
}
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/') | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
& $cli add -Title 'Owner resolution own fixture' | Out-Null
$task=& $cli claim -Id 1 -Session ses_resolution_fixture -Agent pool-1
Write-Host "Own fixture and original requests saved under $proof"
try {
    $init=Join-Path $proof 'interrupted.ps1'
    @"
. '$repo/scripts/workspace-lock.ps1'
. '$repo/scripts/wish-lock-lifecycle.ps1'
`$a=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_resolution_fixture' 'inert original command'
Update-WorkspaceOperation `$a Queued @{position=1;queuedCount=1} `$null
Update-WorkspaceOperation `$a Acquired `$null `$null
Update-WorkspaceOperation `$a Executing `$null `$null
`$env:BOY_SCOUT_LOCK_PARENT=`$a.data.requestId
`$b=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_resolution_fixture' 'inert connected command'
Update-WorkspaceOperation `$b Queued @{position=1;queuedCount=1} `$null
Update-WorkspaceOperation `$b Acquired `$null `$null
Update-WorkspaceOperation `$b Executing `$null `$null
@(`$a.data.requestId,`$b.data.requestId) | ConvertTo-Json | Set-Content '$proof/original-requests.json'
[Environment]::Exit(17)
"@ | Set-Content $init
    $crashed=Spawn @('-File',$init)
    Completed $crashed 17 | Out-Null
    $ids=Get-Content (Join-Path $proof 'original-requests.json') -Raw | ConvertFrom-Json
    $id=$ids[0]
    $before=& $cli list -Id 1
    $bytes=@{}
    foreach ($op in $before.LockOperations) { $p=Join-Path "$($op.lockPath).operations" "$($op.requestId).json"; $bytes[$p]=[IO.File]::ReadAllBytes($p) }
    $inspect=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $id
    Check ($inspect.executionState -eq 'Unknown' -and !$inspect.transitionEligible -and $inspect.outcome -eq 'Unknown' -and $inspect.reasonCode -eq 'LegacyScopeIncomplete' -and $inspect.scope.Count -eq 2 -and !$inspect.transitionAllowed) 'Legacy gap classified incorrectly.'
    Reject { & $cli wait -Id 1 -Session ses_resolution_fixture } 'Unknown allowed wait without decision.'
    $requestParams=@{Id=1;Session='ses_resolution_fixture';RequestId=$id;ExpectedRevision=$inspect.revision;Reason='Explicit own fixture decision accepting unknown historical scope'}
    Reject { & $cli resolve-interrupted @requestParams } 'Missing acknowledgment accepted.' 'AcceptUnknownScope'
    $bad=$requestParams.Clone();$bad.Reason=' '
    Reject { & $cli resolve-interrupted @bad -AcceptUnknownScope } 'Missing reason accepted.' 'Reason'
    $bad.Reason='x'*2001
    Reject { & $cli resolve-interrupted @bad -AcceptUnknownScope } 'Long reason accepted.' '2000'
    $bad=$requestParams.Clone();$bad.Session='ses_foreign'
    Reject { & $cli resolve-interrupted @bad -AcceptUnknownScope } 'Foreign owner accepted.'
    $bad=$requestParams.Clone();$bad.ExpectedRevision='0'*64
    Reject { & $cli resolve-interrupted @bad -AcceptUnknownScope } 'Stale revision accepted.' 'inspect-operation'
    $saved=& $cli resolve-interrupted @requestParams -AcceptUnknownScope
    Check ($saved.sequence -eq 1 -and $saved.outcome -eq 'Unknown' -and !$saved.historicalScopeProven -and $saved.coveredRequestIds.Count -eq 2 -and $saved.warning -match 'Прервано; исход неизвестен; закрыто владельцем') 'Resolution lost explicit Unknown decision.'
    $after=& $cli list -Id 1
    Check ($after.Status -eq $before.Status -and ($after.LockOperations | ConvertTo-Json -Depth 12 -Compress) -ceq ($before.LockOperations | ConvertTo-Json -Depth 12 -Compress) -and ($after.History | ConvertTo-Json -Depth 12 -Compress) -ceq ($before.History | ConvertTo-Json -Depth 12 -Compress) -and !$after.OperationReconciliations) 'Resolve changed lifecycle/task history.'
    $fresh=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $id
    Check ($fresh.executionState -eq 'Unknown' -and !$fresh.transitionEligible -and $fresh.transitionAllowed -and $fresh.transitionBasis -eq 'OwnerResolution' -and !$fresh.historicalScopeProven) 'Policy confused with factual proof.'
    $childProof=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $ids[1]
    Check ($childProof.transitionAllowed -and $childProof.transitionBasis -eq 'OwnerResolution' -and !$childProof.transitionEligible) 'Connected child read omitted original root decision.'
    $invoke=@('-File',$cli,'resolve-interrupted','-Id','1','-Session','ses_resolution_fixture','-RequestId',$id,'-ExpectedRevision',$inspect.revision,'-Reason',$requestParams.Reason,'-AcceptUnknownScope','-Json')
    $again=(Completed (Spawn $invoke)) | ConvertFrom-Json
    Check ($again.resolvedAt -ceq $saved.resolvedAt -and $again.sequence -eq 1) 'Restart changed original resolution.'
    $a=Spawn $invoke;$b=Spawn $invoke
    foreach ($c in @($a,$b)) { $duplicate=(Completed $c) | ConvertFrom-Json; Check ($duplicate.resolvedAt -ceq $saved.resolvedAt) 'Concurrency changed decision.' }
    Check (@((& $cli list -Id 1).OperationResolutions).Count -eq 1) 'Concurrent duplicate events.'
    $bad=$requestParams.Clone();$bad.Reason='Changed reason'
    Reject { & $cli resolve-interrupted @bad -AcceptUnknownScope } 'Changed reason silently appended decision.' 'original inspect/list'

    # Production CLI still reads real files and OS; mutate only OWN receipt then restore bytes.
    $path=@($bytes.Keys)[0]
    $record=[Text.Encoding]::UTF8.GetString($bytes[$path]) | ConvertFrom-Json -DateKind String
    $record.updatedAt=[DateTimeOffset]::UtcNow.ToString('o')
    $record | ConvertTo-Json -Depth 12 | Set-Content $path
    Reject { & $cli wait -Id 1 -Session ses_resolution_fixture } 'Changed receipt reused saved decision.'
    [IO.File]::WriteAllBytes($path,$bytes[$path])
    $held=[IO.File]::Open($path,'Open','ReadWrite','Read')
    try {
        $heldProof=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $id
        Check ($heldProof.reasonCode -eq 'LiveScope' -and !$heldProof.transitionAllowed) 'Held lease reused decision.'
        Reject { & $cli resolve-interrupted @requestParams -AcceptUnknownScope } 'Held lease accepted.' 'original inspect/list'
    } finally { $held.Dispose() }
    '{corrupt' | Set-Content $path
    try { $badProof=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $id; Check ($badProof.reasonCode -eq 'UnknownEvidenceUnavailable' -and !$badProof.transitionAllowed) 'Corrupt receipt resolvable.'; Reject { & $cli resolve-interrupted @requestParams -AcceptUnknownScope } 'Corrupt receipt accepted.' 'original inspect/list' }
    finally { [IO.File]::WriteAllBytes($path,$bytes[$path]) }
    $denied=[IO.File]::Open($path,'Open','ReadWrite','None')
    try { $badProof=& $cli inspect-operation -Id 1 -Session ses_resolution_fixture -RequestId $id; Check ($badProof.reasonCode -eq 'UnknownEvidenceUnavailable' -and !$badProof.transitionAllowed) 'Access failure resolvable.' }
    finally { $denied.Dispose() }

    # P2: a historical owner decision must not let dependency blocked/deferred
    # question flow skip fresh evidence checks. Only OWN queue/receipt objects.
    & $cli add -Title 'Own pending resolution dependency' | Out-Null
    $dependencyBlock=& $cli block -Id 1 -Session ses_resolution_fixture -DependsOn 2 -Reason 'Own P2 dependency wait fixture'
    foreach ($questionState in @('blocked','deferred')) {
        if ($questionState -eq 'deferred') { & $cli defer -Id 1 -Session ses_resolution_fixture -Reason 'Own P2 deferred question fixture' | Out-Null }
        $questionBefore=& $cli list -Id 1
        Check ($questionBefore.Status -eq $questionState) 'Wrong P2 starting state.'
        $questionBytes=[IO.File]::ReadAllBytes($questionBefore.File)
        '{corrupt P2 receipt' | Set-Content -LiteralPath $path
        try {
            Reject { & $cli wait -Id 1 -Session ses_resolution_fixture } "P2 $questionState wait bypassed corrupt receipt." 'inspect-operation'
            $questionAfter=& $cli list -Id 1
            Check ($questionAfter.Status -eq $questionState -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($questionAfter.File)) -ceq [Convert]::ToBase64String($questionBytes)) "P2 rejected $questionState wait changed task metadata/status."
        } finally { [IO.File]::WriteAllBytes($path,$bytes[$path]) }
        $denied=[IO.File]::Open($path,'Open','ReadWrite','None')
        try {
            Reject { & $cli wait -Id 1 -Session ses_resolution_fixture } "P2 $questionState wait bypassed receipt read failure." 'inspect-operation'
            $questionAfter=& $cli list -Id 1
            Check ($questionAfter.Status -eq $questionState -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($questionAfter.File)) -ceq [Convert]::ToBase64String($questionBytes)) "P2 read-denied $questionState wait changed metadata/status."
        } finally { $denied.Dispose() }
        $question=& $cli wait -Id 1 -Session ses_resolution_fixture
        Check ($question.Status -eq 'waiting' -and $question.WaitReturnState -eq $questionState -and $question.Block.id -ceq $dependencyBlock.Block.id -and $question.Session -ceq $before.Session -and $question.Branch -ceq $before.Branch -and $question.Worktree -ceq $before.Worktree -and $question.OperationResolutions[0].resolvedAt -ceq $saved.resolvedAt) "P2 valid $questionState question lost return state/identity/decision."
        $returned=& $cli resume -Id 1 -Session ses_resolution_fixture
        Check ($returned.Status -eq $questionState -and !$returned.WaitReturnState -and $returned.Block.id -ceq $dependencyBlock.Block.id) "P2 question did not return to $questionState."
    }
    # A dependency-only task without an owner decision retains its question flow.
    & $cli add -Title 'Own dependency-only leaf' | Out-Null
    & $cli claim -Id 2 -Session ses_resolution_dependency -Agent pool-2 | Out-Null
    $plainBlock=& $cli block -Id 2 -Session ses_resolution_dependency -DependsOn 3 -Reason 'Own dependency-only question fixture'
    $plainQuestion=& $cli wait -Id 2 -Session ses_resolution_dependency
    Check ($plainQuestion.Status -eq 'waiting' -and $plainQuestion.WaitReturnState -eq 'blocked' -and !$plainQuestion.OperationResolutions) 'P2 changed baseline dependency-only question flow.'
    $plainReturned=& $cli resume -Id 2 -Session ses_resolution_dependency
    Check ($plainReturned.Status -eq 'blocked' -and $plainReturned.Block.id -ceq $plainBlock.Block.id) 'Baseline question failed to return blocked.'
    # Finish ONLY own clean leaf/dependency fixtures, then resume the original
    # owner through the normal dependency admission path (no metadata shortcuts).
    & $cli claim -Id 3 -Session ses_resolution_leaf -Agent pool-3 | Out-Null
    & $cli finish -Id 3 -Session ses_resolution_leaf | Out-Null
    & $cli resume -Id 2 -Session ses_resolution_dependency -ExpectedBlock $plainBlock.Block.id | Out-Null
    & $cli finish -Id 2 -Session ses_resolution_dependency | Out-Null
    $resumed=& $cli resume -Id 1 -Session ses_resolution_fixture -ExpectedBlock $dependencyBlock.Block.id
    Check ($resumed.Status -eq 'active' -and $resumed.Session -ceq $before.Session) 'P2 fixture failed normal dependency resume.'

    $waiting=& $cli wait -Id 1 -Session ses_resolution_fixture
    Check ($waiting.Status -eq 'waiting' -and $waiting.Session -ceq $before.Session -and $waiting.Branch -ceq $before.Branch -and $waiting.Worktree -ceq $before.Worktree) 'Wait changed owner identity.'
    # Receipt changes while waiting must also prevent resume, not just wait/finish.
    '{corrupt' | Set-Content $path
    try { Reject { & $cli resume -Id 1 -Session ses_resolution_fixture } 'Resume bypassed fresh check.' }
    finally { [IO.File]::WriteAllBytes($path,$bytes[$path]) }
    $resumed=& $cli resume -Id 1 -Session ses_resolution_fixture
    Check ($resumed.Status -eq 'active' -and $resumed.Session -ceq $before.Session) 'Owner resume failed.'
    . (Join-Path $repo 'scripts/workspace-lock.ps1')
    . (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
    $replay=New-WorkspaceOperation $repo (Join-Path $repo 'artifacts/build-test.lock') 'ses_resolution_fixture' 'inert original command'
    try {
        Reject { Update-WorkspaceOperation $replay Queued @{position=1;queuedCount=1} $null } 'Exact new-UUID replay admitted.'
        Check ((Read-WorkspaceOperation $replay.path).phase -eq 'Queued' -and !@((& $cli list -Id 1).LockOperations | Where-Object requestId -CEQ $replay.data.requestId).Count) 'Replay reached execution/registry.'
    } finally { $replay.stream.Dispose() }

    # Test-local OS adapter only: no caller-supplied evidence/capability in production.
    $unit=& $cli list -Id 1
    $os=[pscustomobject]@{state='Known';bootAt=[DateTimeOffset]::UtcNow.AddDays(-1).ToString('o');processes=@();message=''}
    function UnitProof { Get-WorkspaceReconciliationProof $unit $id $repo $os }
    $original=$unit.LockOperations[0]
    $os.processes=@([pscustomobject]@{ProcessId=$original.processId;ParentProcessId=1;CreationDate=[DateTimeOffset]::UtcNow})
    Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'Reused PID became resolvable.'
    $os.processes=@([pscustomobject]@{ProcessId=2000000000;ParentProcessId=$original.processId;CreationDate=[DateTimeOffset]::UtcNow})
    Check ((UnitProof).reasonCode -eq 'LiveScope') 'Live discovered child became resolvable.'
    $os.processes=@();$os.state='Unknown';$os.message='fixture OS permission denied'
    Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'OS permission failure became resolvable.'
    $os.state='Known'
    $os.bootAt=[DateTimeOffset]::UtcNow.AddMinutes(1).ToString('o')
    Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'Future boot became resolvable.'
    $os.bootAt=[DateTimeOffset]::UtcNow.AddDays(-1).ToString('o')
    $original.parentRequestId='f'*32
    Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'Missing parent became resolvable.'
    $unit=& $cli list -Id 1
    $unit.LockOperations[0].lockPath=Join-Path $proof 'foreign/artifacts/build-test.lock'
    Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'Foreign path became resolvable.'
    $unit=& $cli list -Id 1
    Remove-Item -LiteralPath $path
    try { Check ((UnitProof).reasonCode -eq 'UnknownEvidenceUnavailable') 'Missing receipt became resolvable.' }
    finally { [IO.File]::WriteAllBytes($path,$bytes[$path]) }
    & {
        function Get-WorkspaceReconciliationSystemSnapshot { return $os }
        # Saved real boot differs from synthetic boot: recompute an own event fingerprint.
        $p=UnitProof
        $unit.OperationResolutions[0].sourceProofFingerprint=$p.proofFingerprint
        Check (Test-WorkspaceReconciledTransition $unit $unit.LockOperations[1] $repo) 'Parent decision failed to cover child.'
        $os.processes=@([pscustomobject]@{ProcessId=2000000000;ParentProcessId=$original.processId;CreationDate=[DateTimeOffset]::UtcNow})
        Check (!(Test-WorkspaceReconciledTransition $unit $unit.LockOperations[1] $repo)) 'New live process reused admission.'
    }
    foreach ($p in $bytes.Keys) { Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($p)) -ceq [Convert]::ToBase64String($bytes[$p])) 'Original receipt bytes changed.' }
    $view=& $cli status -Id 1 -Json | ConvertFrom-Json
    Check ($view.capabilities.operationResolution -eq 'workspace-interruption-resolution-v1' -and $view.tasks[0].operationsRequiringInspection[0].lastResolution.resolvedAt -ceq $saved.resolvedAt -and $view.tasks[0].operationsRequiringInspection[0].warning -match 'исход неизвестен' -and $view.tasks[0].operationsRequiringInspection[0].nextAction -match 'LegacyScopeIncomplete') 'Status omitted recovery contract/warning.'
    $instructions=Get-Content (Join-Path $source 'AGENTS.md') -Raw
    foreach ($term in @('operationResolution=workspace-interruption-resolution-v1','resolve-interrupted','LegacyScopeIncomplete','AcceptUnknownScope','transitionEligible=false','OwnerResolution','lastResolution.resolvedAt','автоматический retry не разрешён')) { Check ($instructions.Contains($term)) "Pre-use instructions missing $term" }
    # Finish deletes ONLY this own clean fixture worktree/branch, never a user tree.
    $done=& $cli finish -Id 1 -Session ses_resolution_fixture
    Check ($done.Status -eq 'done' -and $done.Session -ceq $before.Session -and $done.OperationResolutions[0].resolvedAt -ceq $saved.resolvedAt) 'Finish lost owner resolution.'
    $view=& $cli status -Id 1 -Json | ConvertFrom-Json
    Check ($view.tasks[0].operationsRequiringInspection[0].warning -match 'исход неизвестен') 'Done hid Unknown warning.'
    @{passed=$true;actualInterruptedConnectedScope=$ids;originalReceiptBytesUnchanged=$true;separateUnknownDecision=$true;restartAndConcurrentOneEvent=$true;waitResumeFinish=$true;blockedDeferredWaitRevalidatesCorruptAndDeniedReceipt=$true;blockedDeferredQuestionReturnStatePreserved=$true;dependencyOnlyQuestionFlowPreserved=$true;exactReplayDenied=$true;productionQueueTouched=$false} | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $proof 'result.json')
    Write-Host "PASS owner interruption resolution: $proof"
} finally {
    foreach ($c in $children) {
        if (!$c.process.HasExited) { $c.process.Kill($true);$c.process.WaitForExit() }
        $c.process.Dispose()
    }
}
