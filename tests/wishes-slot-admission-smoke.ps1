#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$instructions=[IO.File]::ReadAllText((Join-Path $source 'AGENTS.md'))
if ($instructions -notmatch 'executorAdmission=interchangeable-slots-v1' -or $instructions -notmatch 'не разрешает retry Unknown') { throw 'Pre-use instructions omitted interchangeable admission or Unknown boundary.' }
$proof=Join-Path $source ('artifacts/wishes-slot-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function Reject([scriptblock]$command,[string]$message) {
    $rejected=$false
    try { & $command | Out-Null } catch { $rejected=$true }
    Check $rejected $message
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
'/.agent-work/' | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($number in 1..8) { & $cli add -Title "Slot fixture $number" | Out-Null }
$one=& $cli claim -Id 1 -Session ses_one -Agent pool-1
$two=& $cli claim -Id 2 -Session ses_two -Agent pool-2
$three=& $cli claim -Id 3 -Session ses_three -Agent pool-3
$block=& $cli block -Id 1 -Session ses_one -Reason 'Integration fixture' -DependsOn 2
& $cli wait -Id 3 -Session ses_three | Out-Null
$four=& $cli claim -Id 4 -Session ses_four -Agent pool-1
Reject { & $cli resume -Id 1 -Session ses_one -ExpectedBlock $block.Block.id } 'Free slot bypassed Pending dependency.'
Reject { & $cli resume -Id 1 -Session ses_foreign -ExpectedBlock $block.Block.id } 'Free slot bypassed owner.'
& $cli finish -Id 2 -Session ses_two | Out-Null
Check ((& $cli check-block -Id 1).state -eq 'Ready') 'Own dependency did not integrate.'
Reject { & $cli prepare-resume -Id 1 -Session ses_one -ExpectedBlock stale -IdleMessage msg_idle_fixture } 'Free slot bypassed block revision.'
'retained context' | Set-Content (Join-Path $one.Worktree 'unfinished.txt')
# Two real processes race on the same task/continuation. No native calls/prompts.
$worker=Join-Path $proof 'contend.ps1'
@'
param($Cli,$Block,$Gate,$Ready,$Result,[int]$Id=1,[string]$Session='ses_one',[string]$Action='prepare-resume')
$ErrorActionPreference='Stop'
[IO.File]::WriteAllText($Ready,'ready')
$deadline=[DateTime]::UtcNow.AddSeconds(30)
while (!(Test-Path $Gate)) { if ([DateTime]::UtcNow -gt $deadline) { throw 'Fixture gate timeout' }; Start-Sleep -Milliseconds 30 }
try {
    $job=& $Cli $Action -Id $Id -Session $Session -ExpectedBlock $Block -IdleMessage msg_idle_fixture
    @{accepted=$true;slot=$job.Agent;messageId=$job.ResumeDelivery.id} | ConvertTo-Json | Set-Content $Result
} catch { @{accepted=$false;error=$_.Exception.Message} | ConvertTo-Json | Set-Content $Result }
'@ | Set-Content $worker
$children=@();$gate=Join-Path $proof 'go'
try {
    foreach ($number in 1..2) {
        $info=[Diagnostics.ProcessStartInfo]::new('pwsh')
        $info.UseShellExecute=$false;$info.CreateNoWindow=$true
        foreach ($arg in @('-NoProfile','-File',$worker,$cli,$block.Block.id,$gate,(Join-Path $proof "$number.ready"),(Join-Path $proof "$number.result.json"))) { $info.ArgumentList.Add($arg) }
        $children+= [Diagnostics.Process]::Start($info)
    }
    $limit=[DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path (Join-Path $proof '1.ready')) -or !(Test-Path (Join-Path $proof '2.ready'))) {
        if ([DateTime]::UtcNow -gt $limit) { throw 'Fixture contenders did not start' }; Start-Sleep -Milliseconds 30
    }
    [IO.File]::WriteAllText($gate,'go')
    foreach ($child in $children) { Check ($child.WaitForExit(40000) -and $child.ExitCode -eq 0) 'Fixture contender failed.' }
} finally {
    foreach ($child in $children) { if (!$child.HasExited) { $child.Kill($true);$child.WaitForExit() };$child.Dispose() }
}
$results=@(foreach ($number in 1..2) { Get-Content (Join-Path $proof "$number.result.json") -Raw | ConvertFrom-Json })
Check (@($results | Where-Object accepted).Count -eq 1) 'Concurrent continuation admitted more/less than once.'
$prepared=& $cli list -Id 1
Check ($prepared.Agent -ceq 'pool-2' -and $prepared.Status -ceq 'active') 'Occupied previous slot prevented selection of free slot.'
Check ($prepared.Session -ceq $one.Session -and $prepared.Worktree -ceq $one.Worktree -and $prepared.Branch -ceq $one.Branch -and $prepared.Block.id -ceq $block.Block.id -and $prepared.Block.dependsOn[0] -eq 2) 'Slot transfer replaced task context/identity.'
Check ([IO.File]::ReadAllText((Join-Path $one.Worktree 'unfinished.txt')).Trim() -ceq 'retained context') 'Slot transfer lost dirty work.'
Check (@($prepared.History | Where-Object slotTransfer).Count -eq 1 -and $prepared.History[-1].slotTransfer.from -ceq 'pool-1' -and $prepared.History[-1].slotTransfer.to -ceq 'pool-2') 'Atomic slot history missing/duplicated.'
$messageId=$prepared.ResumeDelivery.id
& $cli delivery -Id 1 -Session ses_one -ExpectedBlock $block.Block.id -DeliveryState Sending | Out-Null
& $cli delivery -Id 1 -Session ses_one -ExpectedBlock $block.Block.id -DeliveryState Unknown | Out-Null
Reject { & $cli resume -Id 1 -Session ses_one } 'Unknown delivery was transferred.'
Reject { & $cli wait -Id 1 -Session ses_one } 'Unknown delivery freed its slot.'
$fresh=(& pwsh -NoProfile -File $cli list -Id 1 -Json | ConvertFrom-Json)[0]
Check ($LASTEXITCODE -eq 0 -and $fresh.Agent -ceq 'pool-2' -and $fresh.ResumeDelivery.id -ceq $messageId -and $fresh.ResumeDelivery.state -ceq 'Unknown') 'Restart lost original uncertain reservation/message ID.'
& $cli delivery -Id 1 -Session ses_one -ExpectedBlock $block.Block.id -DeliveryState Sent | Out-Null
& $cli wait -Id 1 -Session ses_one | Out-Null
$five=& $cli claim -Id 5 -Session ses_five -Agent pool-2
$resumed=& $cli resume -Id 1 -Session ses_one
Check ($resumed.Agent -ceq 'pool-3' -and $resumed.ResumeDelivery.id -ceq $messageId) 'Manual resume changed delivery or waited on original slot.'
& $cli wait -Id 1 -Session ses_one | Out-Null
$six=& $cli claim -Id 6 -Session ses_six -Agent pool-3
Reject { & $cli resume -Id 1 -Session ses_one } 'Full admission exceeded three active slots.'
Check ((& $cli list -Id 1).Agent -ceq 'pool-3' -and @(& $cli list -Status active).Count -eq 3) 'Failed admission mutated assignment.'
& $cli wait -Id 6 -Session ses_six | Out-Null
$same=& $cli resume -Id 1 -Session ses_one
Check ($same.Agent -ceq 'pool-3' -and @($same.History | Where-Object slotTransfer).Count -eq 2) 'Free previous slot was not retained/history duplicated.'
$view=& $cli status -Json | ConvertFrom-Json
Check ($view.capabilities.executorAdmission -ceq 'interchangeable-slots-v1' -and @($view.slots | Where-Object { $_.taskIds -contains 1 })[0].agent -ceq 'pool-3') 'Public slot projection does not match admission.'
# Two different tasks compete for the last remaining permit. A per-task lock or
# a semaphore local to each CLI process would not enforce this shared limit.
& $cli wait -Id 1 -Session ses_one | Out-Null
$children=@();$gate=Join-Path $proof 'last-slot-go'
try {
    foreach ($candidate in @(@{Id=1;Session='ses_one'},@{Id=6;Session='ses_six'})) {
        $number=$candidate.Id
        $info=[Diagnostics.ProcessStartInfo]::new('pwsh')
        $info.UseShellExecute=$false;$info.CreateNoWindow=$true
        foreach ($arg in @('-NoProfile','-File',$worker,$cli,'unused',$gate,(Join-Path $proof "last-$number.ready"),(Join-Path $proof "last-$number.result.json"),[string]$number,$candidate.Session,'resume')) { $info.ArgumentList.Add($arg) }
        $children+= [Diagnostics.Process]::Start($info)
    }
    $limit=[DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path (Join-Path $proof 'last-1.ready')) -or !(Test-Path (Join-Path $proof 'last-6.ready'))) {
        if ([DateTime]::UtcNow -gt $limit) { throw 'Last-slot contenders did not start' }; Start-Sleep -Milliseconds 30
    }
    [IO.File]::WriteAllText($gate,'go')
    foreach ($child in $children) { Check ($child.WaitForExit(40000) -and $child.ExitCode -eq 0) 'Last-slot contender failed.' }
} finally {
    foreach ($child in $children) { if (!$child.HasExited) { $child.Kill($true);$child.WaitForExit() };$child.Dispose() }
}
$lastResults=@(foreach ($number in 1,6) { Get-Content (Join-Path $proof "last-$number.result.json") -Raw | ConvertFrom-Json })
$active=@(& $cli list -Status active)
Check (@($lastResults | Where-Object accepted).Count -eq 1 -and $active.Count -eq 3 -and @($active.Agent | Sort-Object -Unique).Count -eq 3) 'Concurrent different tasks exceeded shared admission or occupied the same slot.'
Check ((& $cli list -Id 1).ResumeDelivery.id -ceq $messageId) 'Last-slot admission replaced original delivery.'
@{passed=$true;interchangeableSlots=$true;concurrentSameContinuation=$true;concurrentLastSlot=$true;finiteAdmission=$true;originalIdentity=$true;restartUnknownPreserved=$true;dependencyAndOwnerGuards=$true;noNativePrompt=$true;productionQueueTouched=$false} |
    ConvertTo-Json | Set-Content (Join-Path $proof 'result.json') -Encoding utf8
Write-Host "PASS interchangeable slot admission: $proof"
