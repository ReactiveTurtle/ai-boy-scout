param(
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory,
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][Guid]$ProjectId
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$before=Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'before.json') -Raw | ConvertFrom-Json
$resultPath=Join-Path $EvidenceDirectory 'after.json'
if (Test-Path -LiteralPath $resultPath) { throw 'After evidence already exists; inspect it rather than overwriting.' }
$base='http://127.0.0.1:5207'
$health=Invoke-RestMethod -Uri "$base/api/health" -TimeoutSec 20
$catalog=Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 20
$tasks=@($catalog.plugins | Where-Object id -CEQ 'tasks')
if ($health.status -cne 'ok' -or $tasks.Count -ne 1 -or $tasks[0].version -cne '0.1.7' -or $null -ne $tasks[0].ownerProjectId -or @($catalog.errors | Where-Object id -CEQ 'tasks').Count) { throw 'Expected global tasks0.1.7 health/runtime not confirmed.' }
$core=@(Get-NetTCPConnection -LocalPort 5207 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique)
if (($core -join ',') -cne ($before.coreProcessIds -join ',')) { throw 'Host listener PID changed; no non-restart claim.' }
$package=[IO.Path]::GetFullPath($PackagePath).TrimEnd('\','/')
$installed=[IO.Path]::GetFullPath('artifacts/todo-graph/plugins/tasks')
$files=@(Get-ChildItem -LiteralPath $package -File -Recurse)
foreach ($file in $files) {
    $relative=$file.FullName.Substring($package.Length+1); $target=Join-Path $installed $relative
    if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) { throw "Installed candidate mismatch: $relative" }
}
$neighbors=@($catalog.plugins | Where-Object id -CNE 'tasks' | Sort-Object id | Select-Object id,version,ownerProjectId,ownerProjectName)
$changes=@(Compare-Object -ReferenceObject @($before.plugins | Where-Object id -CNE 'tasks') -DifferenceObject $neighbors -Property id,version,ownerProjectId,ownerProjectName)
$prefix="$base/api/plugins/tasks/projects/$ProjectId"
$monitor=Invoke-RestMethod -Uri "$prefix/jira/monitor" -TimeoutSec 20
$statuses=Invoke-RestMethod -Uri "$prefix/jira/statuses" -TimeoutSec 20
$jira=Invoke-RestMethod -Uri "$prefix/jira" -TimeoutSec 20
if ($monitor.projectId -cne $ProjectId.ToString('D') -or $statuses.projectId -cne $ProjectId.ToString('D') -or
    @($monitor.monitor.items).Count -lt $before.monitorCount -or $monitor.monitor.revision -ne $before.monitorRevision -or
    ([DateTimeOffset]$monitor.monitor.startedAt) -ne ([DateTimeOffset]$before.startedAt)) { throw 'Observation state not preserved.' }
if ($monitor.monitor.problem.code -cne $before.problemCode -or $monitor.monitor.problem.decisionId -ne $before.decisionId) { throw 'Pre-existing addressed decision changed; inspect separately.' }
if ($jira.revision -ne $before.settingsRevision -or $jira.setupCompleted -ne $before.setupCompleted -or $jira.sourceUrl -cne $before.sourceUrl) { throw 'Jira settings changed.' }
if (@($statuses.items).Count -eq 0 -or @($statuses.items | Where-Object { $_.color -notmatch '^#[0-9a-fA-F]{6}$' }).Count -ne 0) { throw 'Status/color catalogue not confirmed.' }
if (($monitor.statuses.id -join ',') -cne ($statuses.items.id -join ',')) { throw 'Monitor/editor status ordering differs.' }
$result=[ordered]@{ passed=$true; capturedAt=[DateTimeOffset]::UtcNow.ToString('O'); version='0.1.7'; operationId=$before.operationId; installedFilesMatch=$files.Count; coreUnchanged=$true; coreProcessIds=$core; neighborChanges=$changes; observedTasks=@($monitor.monitor.items).Count; statuses=@($statuses.items); settingsUnchanged=$true; observationStatePreserved=$true; preexistingProblemPreserved=$true; statusSettingsSavedByCheck=$false; jiraQueriesPerformed=$false; jiraWrites=$false; uiVerified=$false }
[IO.File]::WriteAllText([IO.Path]::GetFullPath($resultPath), ($result | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
Write-Output "PASS installed tasks0.1.7: $($files.Count) file hashes, host unchanged, $(@($monitor.monitor.items).Count) observations and $(@($statuses.items).Count) configurable statuses. Existing settings/decision preserved. No Jira requests or preference writes."
