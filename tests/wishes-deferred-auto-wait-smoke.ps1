#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $env:LOCALAPPDATA ('Temp/opencode/wishes-deferred-auto-wait-'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) { Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name") }
function Check($ok,$message) { if (!$ok) { throw $message } }
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/') | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($number in 1..3) { & $cli add -Title "Own enrollment fixture $number" | Out-Null }
$one=& $cli claim -Id 1 -Session ses_enroll -Agent pool-1
& $cli claim -Id 2 -Session ses_ready -Agent pool-2 | Out-Null
& $cli finish -Id 2 -Session ses_ready | Out-Null
$oldBlock=& $cli block -Id 1 -Session ses_enroll -DependsOn 2 -Reason 'Own old dependency'
$deferred=& $cli defer -Id 1 -Session ses_enroll -Reason 'Own human postponement'
$parameters=@{Action='block';Id=1;Session='ses_enroll';DependsOn=@(3);Reason='Own explicit human decision to auto-wait';EnrollDeferredForAutoResume=$true;ExpectedBlock=$oldBlock.Block.id;ExpectedHistoryCount=$deferred.History.Count}
$denials=0
function Deny([hashtable]$p,[string]$message) {
    $before=& $cli list -Id 1
    $bytes=[IO.File]::ReadAllBytes($before.File)
    $errorText=$null
    try { & $cli @p | Out-Null } catch { $errorText=$_.Exception.Message }
    Check ($null -ne $errorText) $message
    $after=& $cli list -Id 1
    Check ($after.File -ceq $before.File -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq [Convert]::ToBase64String($bytes)) "Denied enrollment wrote metadata: $message"
    $script:denials++
}
$bad=$parameters.Clone();$bad.Remove('EnrollDeferredForAutoResume');$bad.Remove('ExpectedHistoryCount');Deny $bad 'Generic block accepted deferred.'
$bad=$parameters.Clone();$bad.Remove('ExpectedHistoryCount');Deny $bad 'Missing History count accepted.'
$bad=$parameters.Clone();$bad.ExpectedHistoryCount=0;Deny $bad 'Zero CAS accepted populated history.'
$bad=$parameters.Clone();$bad.ExpectedBlock='stale';Deny $bad 'Stale block accepted.'
$bad=$parameters.Clone();$bad.Session='ses_foreign';Deny $bad 'Foreign owner accepted.'
$bad=$parameters.Clone();$bad.Action='defer';Deny $bad 'Opt-in accepted on another action.'
$bad=$parameters.Clone();$bad.DependsOn=@(2);Deny $bad 'Ready new dependency accepted.'
$bad=$parameters.Clone();$bad.DependsOn=@(1);Deny $bad 'Self dependency accepted.'
$bad=$parameters.Clone();$bad.DependsOn=@(999);Deny $bad 'Missing dependency accepted.'
& $cli defer -Id 1 -Session ses_enroll -Reason 'Own later human postponement' | Out-Null
Deny $parameters 'Changed StateReason retained old CAS.'
& $cli defer -Id 1 -Session ses_enroll -Reason 'Own human postponement' | Out-Null
Deny $parameters 'Return to old reason retained old CAS.'
$deferred=& $cli list -Id 1
$parameters.ExpectedHistoryCount=$deferred.History.Count
function OwnMutation([scriptblock]$change,[scriptblock]$attempt) {
    $row=& $cli list -Id 1
    $bytes=[IO.File]::ReadAllBytes($row.File)
    $metadata=[IO.File]::ReadAllText($row.File) | ConvertFrom-Json -DateKind String
    & $change $metadata
    $metadata | ConvertTo-Json -Depth 12 | Set-Content $row.File
    try { & $attempt } finally { [IO.File]::WriteAllBytes($row.File,$bytes) }
}
OwnMutation { param($r) $r.History[1].from='cancelled' } { Deny $parameters 'Inconsistent history accepted.' }
OwnMutation { param($r) $r.PSObject.Properties.Remove('History') } { Deny $parameters 'Missing history accepted.' }
OwnMutation { param($r) $r.Block.kind='build-test.lock' } { Deny $parameters 'Resource block accepted.' }
OwnMutation { param($r) $r.Worktree=$repo } { Deny $parameters 'Foreign worktree accepted.' }
foreach ($deliveryState in @('Prepared','Sending','Unknown','unrecognized')) {
    OwnMutation { param($r) $r | Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state=$deliveryState}) } { Deny $parameters "Delivery $deliveryState accepted." }
}
'own unfinished work' | Set-Content (Join-Path $one.Worktree 'unfinished.txt')
# Two real owner CLI processes contend for the same registry/CAS. No native session APIs.
$children=@()
try {
    foreach ($number in 1..2) {
        $pi=[Diagnostics.ProcessStartInfo]::new('pwsh');$pi.UseShellExecute=$false;$pi.RedirectStandardOutput=$true;$pi.RedirectStandardError=$true
        foreach ($arg in @('-NoProfile','-File',$cli,'block','-Id','1','-Session','ses_enroll','-DependsOn','3','-Reason',$parameters.Reason,'-EnrollDeferredForAutoResume','-ExpectedBlock',$parameters.ExpectedBlock,'-ExpectedHistoryCount',[string]$parameters.ExpectedHistoryCount)) { $pi.ArgumentList.Add($arg) }
        $p=[Diagnostics.Process]::Start($pi)
        $children+=@{process=$p;out=$p.StandardOutput.ReadToEndAsync();err=$p.StandardError.ReadToEndAsync()}
    }
    foreach ($c in $children) { Check ($c.process.WaitForExit(30000)) 'Own enrollment CLI timeout; no retry.';$c.out.GetAwaiter().GetResult() | Set-Content (Join-Path $proof "cli-$($c.process.Id).out");$c.err.GetAwaiter().GetResult() | Set-Content (Join-Path $proof "cli-$($c.process.Id).err") }
    Check (@($children | Where-Object { $_.process.ExitCode -eq 0 }).Count -eq 1) 'Same CAS did not have exactly one winner.'
} finally {
    foreach ($c in $children) { if (!$c.process.HasExited) { $c.process.Kill($true);$c.process.WaitForExit() };$c.process.Dispose() }
}
$after=& $cli list -Id 1
Check ($after.Status -eq 'blocked' -and $after.Block.id -cne $deferred.Block.id -and $after.Block.dependsOn[0] -eq 3 -and $after.History.Count -eq $deferred.History.Count+1) 'Direct enrollment lost status/dependency/event.'
$prefix=@($after.History | Select-Object -First $deferred.History.Count) | ConvertTo-Json -Depth 12 -Compress
Check ($prefix -ceq ($deferred.History | ConvertTo-Json -Depth 12 -Compress)) 'Enrollment rewrote history prefix.'
$event=$after.History[-1]
Check ($event.from -eq 'deferred' -and $event.to -eq 'blocked' -and $event.reason -ceq $parameters.Reason -and $event.deferredEnrollment.previousBlock.id -ceq $oldBlock.Block.id -and $event.deferredEnrollment.expectedHistoryCount -eq $deferred.History.Count -and $event.deferredEnrollment.previousDependencyCheck.state -eq 'Ready') 'Missing explicit enrollment evidence.'
foreach ($field in @('Agent','Session','Worktree','Branch','LockOperations','OperationResolutions','OperationReconciliations','ResumeDelivery')) { Check (($after.$field | ConvertTo-Json -Depth 12 -Compress) -ceq ($deferred.$field | ConvertTo-Json -Depth 12 -Compress)) "Enrollment changed $field" }
Check ((Test-Path (Join-Path $one.Worktree 'unfinished.txt')) -and (& $cli check-block -Id 1).state -eq 'Pending') 'Enrollment lost source work or pending barrier.'
Deny $parameters 'Old CAS created duplicate event.'
Check ((Get-Content (Join-Path $source 'AGENTS.md') -Raw).Contains('ExpectedHistoryCount')) 'Pre-use instructions missing.'
@{passed=$true;denials=$denials;oneConcurrentWinner=$true;historyPrefixPreserved=$true;directDeferredToBlocked=$true;productionQueueTouched=$false} | ConvertTo-Json | Set-Content (Join-Path $proof 'result.json')
Write-Host "PASS deferred enrollment ($denials denials): $proof"
