#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-dependency-view/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
'/.agent-work/' | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($number in 1..24) { & $cli add -Title "Dependency view fixture $number" | Out-Null }
$one=& $cli claim -Id 1 -Session ses_one -Agent pool-1
$two=& $cli claim -Id 2 -Session ses_two -Agent pool-2
$three=& $cli claim -Id 3 -Session ses_three -Agent pool-3
$blocked=& $cli block -Id 1 -Session ses_one -Reason 'Original dependencies and reason' -DependsOn 2,3
$original=[IO.File]::ReadAllText($blocked.File)
function View {
    $json=& pwsh -NoProfile -File $cli status -Json -Id 1 -Limit 1
    Check ($LASTEXITCODE -eq 0) 'Fresh process status failed.'
    $json | ConvertFrom-Json
}
$view=View
Check ($view.capabilities.dependencyObservation -ceq 'wish-dependencies-v1') 'Missing capability.'
$obs=$view.tasks[0].block.observation
Check ($obs.state -eq 'Pending' -and ($obs.pendingIds -join ',') -eq '2,3' -and $obs.integratedIds.Count -eq 0) 'Initial partition failed.'
# A normal owner finish, never forged done status or mutation of production tasks.
& git -C $two.Worktree commit --allow-empty -qm second
Check ($LASTEXITCODE -eq 0) 'Fixture commit failed.'
& $cli finish -Id 2 -Session ses_two | Out-Null
$view=View; $obs=$view.tasks[0].block.observation
Check ($view.tasks.Count -eq 1 -and $obs.state -eq 'Pending' -and ($obs.pendingIds -join ',') -eq '3' -and ($obs.integratedIds -join ',') -eq '2') 'Integrated dependency outside page not removed from awaits.'
Check (([IO.File]::ReadAllText($blocked.File)) -ceq $original) 'Status rewrote original block/history/observation.'
& git -C $three.Worktree merge --ff-only main | Out-Null
Check ($LASTEXITCODE -eq 0) 'Fixture main merge failed.'
& git -C $three.Worktree commit --allow-empty -qm third
Check ($LASTEXITCODE -eq 0) 'Fixture commit failed.'
& $cli finish -Id 3 -Session ses_three | Out-Null
$view=View; $obs=$view.tasks[0].block.observation
Check ($obs.state -eq 'Ready' -and $obs.pendingIds.Count -eq 0 -and ($obs.integratedIds -join ',') -eq '2,3') 'All integrated not ready.'
Check (([IO.File]::ReadAllText($blocked.File)) -ceq $original) 'Ready read changed durable history.'
Check ((& $cli list -Id 1).Block.observation.state -eq 'Pending') 'Fixture must retain stale persisted observation.'
Check ($null -eq (& $cli list -Id 1).Block.observation.pendingIds) 'Read-only fields leaked into durable admission observation.'
Check ($view.tasks[0].status -eq 'blocked' -and $view.tasks[0].block.id -ceq $blocked.Block.id) 'Read changed state or block identity.'
$paged=& $cli status -Json -Offset 20 -Limit 20 | ConvertFrom-Json
Check (($paged.tasks | Where-Object id -eq 1).block.observation.state -eq 'Ready') 'Pagination changed dependency meaning.'
GitFixture branch -m main fixture-main-unavailable
$unknown=View
Check ($unknown.tasks[0].block.observation.state -eq 'Unknown' -and $null -eq $unknown.tasks[0].block.observation.pendingIds -and $null -eq $unknown.tasks[0].block.observation.integratedIds) 'Missing main returned a successful partition.'
GitFixture branch -m fixture-main-unavailable main
Check ((View).tasks[0].block.observation.state -eq 'Ready') 'Unknown did not recover.'
# Inert owner snapshot fixtures cover invalid graph/commit without changing registry.
. (Join-Path $source 'scripts/wish-pool-status.ps1')
$items=@(& $cli list)
foreach ($fault in @('missing','cancelled','review','commit','not-in-main','cycle')) {
    $copy=$items | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $dependency=$copy | Where-Object Id -eq 2
    switch ($fault) {
        missing { $copy=@($copy | Where-Object Id -ne 2) }
        cancelled { $dependency.Status='cancelled' }
        review { $dependency.Status='review' }
        commit { $dependency.Commit='' }
        not-in-main { $dependency.Commit=('f'*40) }
        cycle { $dependency.Status='blocked'; $dependency.Block=[pscustomobject]@{dependsOn=@(1)} }
    }
    $result=Get-WishDependencyObservation -Root $repo -Items $copy -Subject ($copy | Where-Object Id -eq 1) -Dependencies @(2,3)
    Check ($result.state -eq 'Unknown' -and $null -eq $result.pendingIds -and $null -eq $result.integratedIds) "Fault $fault was not Unknown."
}
[ordered]@{result='PASS';checks=@('multiple','partial','all','pagination','stale observation','fresh process','Unknown recovery','missing/cancelled/review/cycle/commit','unchanged history and block');repo=$repo} |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $proof 'result.json')
Write-Host "PASS dependency view: $proof"
# Negative Git fixtures intentionally set a nonzero native code; do not leak it
# as the result of this successful test to invoke-verify's outer process.
$global:LASTEXITCODE=0
