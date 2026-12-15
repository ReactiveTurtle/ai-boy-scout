param(
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Parameter(Mandatory = $true)][string]$Output,
    [switch]$Start,
    [switch]$Resume,
    [int]$WaitSeconds = 150
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if ($Start -and $Resume) { throw 'Resume only reconciles the original request; do not combine it with Start.' }
$base = 'http://127.0.0.1:5207'
$prefix = "$base/api/plugins/tasks/projects/$ProjectId"
$directory = [IO.Path]::GetFullPath($Output)
if ($Resume) {
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'request.json'))) { throw 'Original request file is required for Resume.' }
} else {
    if (Test-Path -LiteralPath $directory) { throw 'Use a new evidence directory or Resume the original request.' }
    $null = New-Item -ItemType Directory -Path $directory
}
function Save-Json([string]$Name, $Value) {
    [IO.File]::WriteAllText((Join-Path $directory $Name), ($Value | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
}
$catalog = Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 20
if (@($catalog.plugins | Where-Object { $_.id -ceq 'tasks' -and $_.version -ceq '0.1.6' }).Count -ne 1) { throw 'Expected installed tasks0.1.6 not confirmed.' }
$jira = Invoke-RestMethod -Uri "$prefix/jira" -TimeoutSec 20
$before = Invoke-RestMethod -Uri "$prefix/jira/monitor" -TimeoutSec 20
if (-not $Resume) {
    Save-Json 'before.json' ([ordered]@{ checkedAt = [DateTimeOffset]::UtcNow.ToString('O'); projectId = $ProjectId; settingsRevision = $jira.revision; setupCompleted = $jira.setupCompleted; tokenConfigured = $jira.tokenConfigured; sourceUrl = $jira.sourceUrl; monitorExisted = ($null -ne $before.monitor) })
}
$request = $null
if ($Start -and ($null -eq $before.monitor -or -not $before.monitor.enabled)) {
    if ($null -ne $before.monitor.problem) { throw 'An addressed decision is pending; Start does not answer it or change the pinned account.' }
    $revision = 0; $action = 'start'
    if ($null -ne $before.monitor) { $revision = $before.monitor.revision; $action = 'resume' }
    $request = [ordered]@{ requestId = [Guid]::NewGuid().ToString('D'); expectedRevision = $revision; action = $action }
    Save-Json 'request.json' $request
    try {
        $receipt = Invoke-RestMethod -Uri "$prefix/jira/monitor" -Method Post -ContentType 'application/json' -Body ($request | ConvertTo-Json) -TimeoutSec 20
        if ($receipt.requestId -cne $request.requestId -or $receipt.state -cne 'Completed') { throw 'Original receipt not confirmed.' }
        Save-Json 'receipt.json' $receipt
    } catch {
        Save-Json 'submission-unknown.json' @{ requestId = $request.requestId; state = 'Unknown'; message = 'No automatic re-POST. Use Resume to inspect the original receipt.' }
        throw 'Monitor command outcome is unknown. Original RequestId is preserved; no automatic retry performed.'
    }
} elseif ($Resume) {
    $request = Get-Content -LiteralPath (Join-Path $directory 'request.json') -Raw | ConvertFrom-Json
    $receipt = Invoke-RestMethod -Uri "$prefix/receipts/$($request.requestId)" -TimeoutSec 20
    if ($receipt.requestId -cne $request.requestId -or $receipt.state -cne 'Completed') { throw 'Original receipt not confirmed; no POST performed.' }
    Save-Json 'receipt.json' $receipt
}
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($WaitSeconds)
$previous = ''
do {
    $state = Invoke-RestMethod -Uri "$prefix/jira/monitor" -TimeoutSec 20
    $monitor = $state.monitor
    if ($null -eq $monitor) { throw 'Monitoring has not been started. No implicit start was performed.' }
    $summary = [ordered]@{
        capturedAt = [DateTimeOffset]::UtcNow.ToString('O'); projectId = $ProjectId.ToString('D'); version = '0.1.6'
        enabled = $monitor.enabled; active = $state.active; queued = $state.queued; revision = $monitor.revision
        accountName = $monitor.account.name; startedAt = $monitor.startedAt; lastReadAt = $monitor.lastReadAt; lastCycleAt = $monitor.lastCycleAt
        observedTasks = @($monitor.items).Count
        onMe = @($monitor.items | Where-Object { $_.issue.assigneeKey -ceq $monitor.account.key }).Count
        previouslyOnMe = @($monitor.items | Where-Object { $_.issue.assigneeKey -cne $monitor.account.key }).Count
        unavailableTasks = @($monitor.items | Where-Object { $null -ne $_.error }).Count
        problemCode = $monitor.problem.code; problemMessage = $monitor.problem.message; decisionId = $monitor.problem.decisionId
        jiraWrites = $false; uiVerified = $false
    }
    Save-Json 'last.json' $summary
    $progress = "$($summary.observedTasks)|$($summary.lastReadAt)|$($summary.lastCycleAt)|$($summary.problemCode)"
    if ($progress -cne $previous) { Write-Output "Monitor: observed=$($summary.observedTasks), onMe=$($summary.onMe), previous=$($summary.previouslyOnMe), lastCycle=$($summary.lastCycleAt), problem=$($summary.problemCode)"; $previous = $progress }
    if ($null -ne $monitor.problem) { throw "Monitoring requires an addressed decision ($($monitor.problem.code)); last-good summary preserved in $directory." }
    if ($null -ne $monitor.lastCycleAt) {
        $after = Invoke-RestMethod -Uri "$prefix/jira" -TimeoutSec 20
        if ($after.revision -ne $jira.revision -or $after.setupCompleted -ne $jira.setupCompleted -or $after.sourceUrl -cne $jira.sourceUrl) { throw 'Jira settings changed during monitoring; inspect separately.' }
        Save-Json 'result.json' ([ordered]@{ passed = $true; actualInstalledWorker = $true; realJira = $true; summary = $summary; settingsUnchanged = $true; requestId = $request.requestId; uiVerified = $false; reassignmentNotForcedInRealJira = $true })
        Write-Output "PASS installed background Jira observation. $directory"; exit 0
    }
    Start-Sleep -Milliseconds 1000
} while ([DateTimeOffset]::UtcNow -lt $deadline)
throw 'First monitoring cycle not confirmed within the observation window. Partial results preserved; no duplicate command submitted.'
