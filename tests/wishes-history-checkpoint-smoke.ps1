#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $env:LOCALAPPDATA ('Temp/opencode/wishes-history-checkpoint-'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo';[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in 'wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1') { Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name") }
$cli=Join-Path $repo 'scripts/wishes.ps1';$script:checks=0
function Check($Ok,[string]$Name) {
    $script:checks++
    [IO.File]::AppendAllText((Join-Path $proof 'assertions.jsonl'),((@{number=$script:checks;passed=[bool]$Ok;name=$Name}|ConvertTo-Json -Compress)+"`n"))
    if (!$Ok) { throw "$Name; evidence $proof" }
}
function G { & git -C $repo @args;if($LASTEXITCODE){throw "Own fixture Git: $args"} }
function JsonValue($Value) { ConvertTo-Json -InputObject $Value -Depth 32 -Compress -WarningAction Stop }
function ReadOwn { & $cli list -Id 1 }
function Deny([hashtable]$Parameters,[string]$Name) {
    $before=ReadOwn;$bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($before.File));$failed=$false
    try { & $cli @Parameters|Out-Null } catch { $failed=$true }
    Check $failed $Name
    $after=ReadOwn
    Check ($before.File -ceq $after.File -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq $bytes) "$Name preserves record bytes"
}
function OwnMutation([scriptblock]$Change,[scriptblock]$Attempt) {
    $row=ReadOwn;$bytes=[IO.File]::ReadAllBytes($row.File);$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
    & $Change $data
    [IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
    try { & $Attempt } finally { [IO.File]::WriteAllBytes($row.File,$bytes) }
}
G init -q -b main;G config user.name fixture;G config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content (Join-Path $repo '.gitignore');G add .;G commit -qm base
foreach($n in 1..3){& $cli add -Title "Own legacy history $n"|Out-Null}
& $cli claim -Id 1 -Session ses_history -Agent pool-1|Out-Null
& $cli wait -Id 1 -Session ses_history|Out-Null
& $cli resume -Id 1 -Session ses_history|Out-Null
& $cli wait -Id 1 -Session ses_history|Out-Null
& $cli block -Id 1 -Session ses_history -DependsOn 2 -Reason 'Own original dependency'|Out-Null
$complete=ReadOwn
$parameters=@{Action='checkpoint-history';Id=1;Session='ses_history';RequestId=[guid]::NewGuid().ToString('N');ExpectedBlock=$complete.Block.id;ExpectedHistoryCount=$complete.History.Count;ExpectedRevision=$complete.HistoryContinuity.revision;AcceptIncompleteHistory=$true;ApprovalReference='own addressed decision';Reason='Explicitly acknowledge missing old events; no execution consent'}
Check ($complete.HistoryContinuity.state -ceq 'Complete') 'normal history stays complete'
Deny $parameters 'complete history cannot use checkpoint override'
# Only this generated owned fixture loses its prefix; never a production queue.
$data=[IO.File]::ReadAllText($complete.File)|ConvertFrom-Json -DateKind String
$data.History=@($data.History|Select-Object -Skip 3)
[IO.File]::WriteAllText($complete.File,($data|ConvertTo-Json -Depth 32))
$legacy=ReadOwn
Check ($legacy.History.Count -eq 3 -and $legacy.History[0].from -ceq 'waiting' -and $legacy.HistoryContinuity.state -ceq 'MissingPrefix') 'reproduce actual three-event waiting→active legacy gap'
$parameters.ExpectedHistoryCount=$legacy.History.Count;$parameters.ExpectedRevision=$legacy.HistoryContinuity.revision
$registration=@{Action='request-obsolete-correction';Id=1;Session='ses_history';ExpectedBlock=$legacy.Block.id;ExpectedHistoryCount=$legacy.History.Count;ExpectedObsoleteDependency=2;CorrectionId=[guid]::NewGuid();ProjectId=[guid]::NewGuid();ExternalLinkId=[guid]::NewGuid();ApprovalReference='own correction decision';Reason='Own sole obsolete edge'}
Deny $registration 'default Q1 still refuses missing initial history'
foreach($field in 'Id','Session','RequestId','ExpectedBlock','ExpectedHistoryCount','ExpectedRevision','AcceptIncompleteHistory','ApprovalReference','Reason') {
    $bad=$parameters.Clone();$bad.Remove($field);Deny $bad "checkpoint requires explicit $field"
}
foreach($field in 'Session','RequestId','ExpectedBlock','ExpectedHistoryCount','ExpectedRevision','AcceptIncompleteHistory','ApprovalReference','Reason') {
    $bad=$parameters.Clone()
    $bad[$field]=switch($field){Session{'ses_foreign'} RequestId{'not-an-id'} ExpectedBlock{'0'*32} ExpectedHistoryCount{1} ExpectedRevision{'0'*64} AcceptIncompleteHistory{$false} ApprovalReference{' '} Reason{'x'*2001}}
    Deny $bad "checkpoint refuses invalid/stale $field"
}
OwnMutation {param($r) $r.Description+=' concurrent metadata'} {Deny $parameters 'full record CAS detects same-count metadata change'}
OwnMutation {param($r) $r.History[1].from='done'} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'checkpoint cannot repair internal discontinuity' }
OwnMutation {param($r) $r.History[1].at=[DateTimeOffset]::UtcNow.AddDays(1).ToString('o')} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'checkpoint refuses future event' }
OwnMutation {param($r) $r.History[0].PSObject.Properties.Remove('reason')} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'checkpoint refuses missing event fields' }
OwnMutation {param($r) $r.StateReason='wrong tail'} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'checkpoint refuses mismatched current reason' }
OwnMutation {param($r) $r.Branch='main'} {Deny $parameters 'checkpoint preserves actual original branch identity'}
OwnMutation {param($r) $r.Worktree=$repo} {Deny $parameters 'checkpoint preserves canonical worktree identity'}
OwnMutation {param($r) $r|Add-Member -Force NoteProperty WaitReturnState 'blocked'} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'checkpoint does not consume human wait return' }
foreach($state in 'Prepared','Sending','Unknown') {
    OwnMutation {param($r) $r|Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state=$state})} {Deny $parameters "original delivery $state remains guarded"}
}
OwnMutation {param($r) $r|Add-Member -Force NoteProperty LockOperations @([pscustomobject]@{phase='Executing';requestId=('a'*32);sessionId='ses_history';lockPath=(Join-Path $repo 'artifacts/build-test.lock')})} {Deny $parameters 'original operation Unknown remains guarded'}
OwnMutation {param($r) $r|Add-Member -Force NoteProperty LockOperations @([pscustomobject]@{phase='Created';requestId=('a'*32);sessionId='ses_history';lockPath=(Join-Path $repo 'artifacts/build-test.lock')})} { $p=$parameters.Clone();$p.ExpectedRevision=(ReadOwn).HistoryContinuity.revision;Deny $p 'created original operation cannot be waived' }
$before=ReadOwn;$prefix=JsonValue @($before.History);$block=JsonValue $before.Block
$response=& $cli @parameters
$after=ReadOwn
Check ($response.contract -ceq 'wish-history-checkpoint-v1' -and !$response.admitted -and $after.Status -ceq 'blocked' -and $after.File -ceq $before.File -and $after.HistoryContinuity.state -ceq 'AcknowledgedIncomplete' -and !$after.HistoryCheckpoint.prefixComplete) 'checkpoint explicitly acknowledges incomplete prefix without admission'
Check ($after.History.Count -eq 4 -and (JsonValue @($after.History|Select-Object -First 3)) -ceq $prefix -and (JsonValue $after.Block) -ceq $block) 'exact original three events and block preserved; append one blocked audit only'
foreach($field in 'Session','Worktree','Branch','Agent','ResumeDelivery','LockOperations','OperationResolutions','OperationReconciliations','Description') { Check ((JsonValue $after.$field) -ceq (JsonValue $before.$field)) "checkpoint preserves $field" }
Check ($null -eq $after.CorrectionIntent -and $null -eq $after.CorrectionDelivery -and @(& $cli list -Status active).Count -eq 0) 'checkpoint creates no correction request/native message/slot'
$bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File))
$replay=& $cli @parameters
Check ((JsonValue $response.checkpoint) -ceq (JsonValue $replay.checkpoint) -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq $bytes) 'exact same original request replay returns original checkpoint without event/write'
foreach($field in 'RequestId','Reason','ApprovalReference','ExpectedHistoryCount','ExpectedRevision') {
    $bad=$parameters.Clone();$bad[$field]=switch($field){RequestId{[guid]::NewGuid().ToString('N')} Reason{'changed'} ApprovalReference{'changed'} ExpectedHistoryCount{4} ExpectedRevision{(ReadOwn).HistoryContinuity.revision}}
    Deny $bad "immutable checkpoint rejects replacement $field"
}
$registration.ExpectedHistoryCount=$after.History.Count
OwnMutation {param($r) $r.History[0].reason='modified original prefix'} { Check ((ReadOwn).HistoryContinuity.state -ceq 'Invalid') 'prefix tamper is visible';Deny $registration 'Q1 refuses modified checkpoint prefix' }
OwnMutation {param($r) $r.History[-1].historyCheckpoint.reason='changed audit'} {Deny $registration 'Q1 refuses changed checkpoint audit'}
OwnMutation {param($r) $r.HistoryCheckpoint.originalSession='ses_foreign'} {Deny $registration 'Q1 refuses changed checkpoint owner'}
OwnMutation {param($r) $r.HistoryCheckpoint.prefixComplete=$true} {Deny $registration 'Q1 refuses claimed complete legacy prefix'}
OwnMutation {param($r) $r.History[1].from='done'} {Deny $registration 'Q1 still refuses interior chain gaps after checkpoint'}
& $cli @registration|Out-Null
$registered=ReadOwn
Check ($registered.Correction.state -ceq 'Requested' -and $registered.HistoryContinuity.state -ceq 'AcknowledgedIncomplete' -and $registered.History.Count -eq 5) 'Q1 accepts addressed checkpoint and preserves its incomplete meaning'
Deny @{Action='resume';Id=1;Session='ses_history';ExpectedBlock=$registered.Block.id} 'checkpoint never bypasses Requested delivery fence'
& $cli wait -Id 1 -Session ses_history|Out-Null
& $cli resume -Id 1 -Session ses_history|Out-Null
Check ((ReadOwn).Status -ceq 'blocked' -and (ReadOwn).HistoryContinuity.state -ceq 'AcknowledgedIncomplete') 'question return keeps checkpoint and blocked correction'
& $cli defer -Id 1 -Session ses_history -Reason 'Own cancel/defer decision'|Out-Null
Check ((ReadOwn).Correction.state -ceq 'Closed' -and (ReadOwn).HistoryContinuity.state -ceq 'AcknowledgedIncomplete') 'explicit defer preserves checkpoint/history and closes intent normally'
$view=& $cli status -Id 1 -Json|ConvertFrom-Json -DateKind String
Check ($view.capabilities.historyCheckpoint -ceq 'wish-history-checkpoint-v1' -and $view.tasks[0].historyContinuity.state -ceq 'AcknowledgedIncomplete') 'public capability and history continuity available before use'
Check ((Get-Content -Raw (Join-Path $source 'AGENTS.md')).Contains('checkpoint-history')) 'canonical agent pre-use guidance includes checkpoint operation'
@{passed=$true;assertions=$script:checks;productionQueueTouched=$false;nativeCalls=0;temporaryGit=$repo}|ConvertTo-Json|Set-Content (Join-Path $proof 'result.json')
Write-Host "PASS history checkpoint ($script:checks assertions): $proof"
$global:LASTEXITCODE=0
