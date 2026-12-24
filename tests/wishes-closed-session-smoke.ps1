#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-closed-session/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo';[void][IO.Directory]::CreateDirectory("$repo/scripts")
foreach($name in @('wishes.ps1','wish-lock-lifecycle.ps1','workspace-lock.ps1','wish-pool-status.ps1','wish-pool-task.ps1')){Copy-Item "$source/scripts/$name" "$repo/scripts/$name"}
function G { & git -C $repo @args;if($LASTEXITCODE){throw "Own Git fixture: $args"} }
$script:checks=0
function Check($ok,$message){$script:checks++;if(!$ok){throw $message}}
G init -q -b main;G config user.name fixture;G config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content "$repo/.gitignore";G add .;G commit -qm base
$cli="$repo/scripts/wishes.ps1"
& $cli add -Title 'Own completed session binding'|Out-Null
$task=& $cli claim -Id 1 -Session ses_closed -Agent pool-1
Set-Content "$($task.Worktree)/owned.txt" 'checked task result'
& git -C $task.Worktree add -- owned.txt;& git -C $task.Worktree commit -qm result
if($LASTEXITCODE){throw 'Own fixture commit failed'}
& $cli finish -Id 1 -Session ses_closed|Out-Null
$row=& $cli list -Id 1
. "$repo/scripts/workspace-lock.ps1"
. "$repo/scripts/wish-lock-lifecycle.ps1"
$before=($row|ConvertTo-Json -Depth 24 -Compress)
$op=New-WorkspaceOperation $repo "$repo/artifacts/build-test.lock" ses_closed 'owned new manual body after done'
try {
    Check (!$op.wish -and $op.data.sessionId -ceq 'ses_closed') 'Closed task captured later manual operation or identity changed.'
    Update-WorkspaceOperation $op Queued @{position=1;queuedCount=1} $null
    Update-WorkspaceOperation $op Executing $null $null
    Close-WorkspaceOperation $op 0
    Check ((Read-WorkspaceOperation $op.path).phase -ceq 'Completed') 'Manual lifecycle not preserved.'
}finally{$op.stream.Dispose()}
$cliRow=& $cli list -Id 1|ConvertTo-Json -Depth 24 -Compress
Check ($cliRow -ceq $before) 'Historical done task/history changed.'
$ps5=Join-Path $proof 'closed-ps5.ps1'
@'
param($Repo)
$ErrorActionPreference='Stop'
. "$Repo/scripts/workspace-lock.ps1"
. "$Repo/scripts/wish-lock-lifecycle.ps1"
$context=New-WorkspaceOperation $Repo "$Repo/artifacts/build-test.lock" ses_closed 'owned Windows PowerShell5 manual control'
try {
    if ($context.wish -or $PSVersionTable.PSVersion.Major -ne 5) { throw 'Wrong historical binding/runtime' }
    Update-WorkspaceOperation $context Queued @{position=1;queuedCount=1} $null
    Update-WorkspaceOperation $context Executing $null $null
    Close-WorkspaceOperation $context 0
}finally{$context.stream.Dispose()}
'@|Set-Content $ps5
& powershell.exe -NoProfile -File $ps5 -Repo $repo
Check ($LASTEXITCODE -eq 0) 'Actual Windows PowerShell5 wrapper admission failed.'
$cliRow=& $cli list -Id 1|ConvertTo-Json -Depth 24 -Compress
Check ($cliRow -ceq $before) 'Windows PowerShell5 rewrote historical done assignment.'
foreach($state in @('active','waiting','blocked','deferred','cancelled','review','new')){
 $copy=$row|ConvertTo-Json -Depth 24|ConvertFrom-Json;$copy.Status=$state
 Check (!(Test-WorkspaceClosedWishBinding $copy $repo $repo)) "Non-done state bypassed: $state"
}
Check (!(Test-WorkspaceClosedWishBinding $row $row.Worktree $repo)) 'Original task worktree accepted.'
foreach($change in @('commit','block','delivery','unknown','question')){
 $copy=$row|ConvertTo-Json -Depth 24|ConvertFrom-Json
 switch($change){
 commit{$copy.Commit='0'*40}
 block{$copy|Add-Member -Force NoteProperty Block @{id='old'}}
 delivery{$copy|Add-Member -Force NoteProperty ResumeDelivery @{state='Unknown'}}
 unknown{$copy|Add-Member -Force NoteProperty LockOperations @(@{phase='Executing'})}
 question{$copy|Add-Member -Force NoteProperty WaitReturnState 'blocked'}
 }
 Check (!(Test-WorkspaceClosedWishBinding $copy $repo $repo)) "Unresolved condition bypassed: $change"
}
& $cli add -Title 'Other original queue task'|Out-Null
$other=& $cli claim -Id 2 -Session ses_other -Agent pool-2
Check (!(Test-WorkspaceClosedWishBinding $row $other.Worktree $repo)) 'Other queue worktree admitted as manual.'
$row=& $cli list -Id 1
Check ($row.Status -ceq 'done') 'Closed task was reopened.'
@{passed=$true;assertions=$script:checks;historicalTaskUnchanged=$true;productionQueueTouched=$false}|ConvertTo-Json|Set-Content "$proof/result.json"
Write-Host "PASS closed session binding: $script:checks assertions; $proof"
