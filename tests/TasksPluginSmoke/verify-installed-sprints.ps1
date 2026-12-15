param(
 [Parameter(Mandatory=$true)][ValidateSet('Before','After')][string]$Phase,
 [Parameter(Mandatory=$true)][string]$EvidenceDirectory,
 [Parameter(Mandatory=$true)][string]$PackagePath,
 [Parameter(Mandatory=$true)][Guid]$ProjectId
)
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) {throw 'Use scripts/invoke-verify.ps1.'}
$base='http://127.0.0.1:5207'
$catalog=Invoke-RestMethod "$base/api/plugins" -TimeoutSec 20
$plugin=@($catalog.plugins | Where-Object id -CEQ 'tasks')
$version=if ($Phase -ceq 'Before') {'0.1.7'} else {'0.1.8'}
if ($plugin.Count -ne 1 -or $plugin[0].version -cne $version -or $null -ne $plugin[0].ownerProjectId -or @($catalog.errors | Where-Object id -CEQ 'tasks').Count) {throw "Expected global tasks$version not confirmed."}
$package=[IO.Path]::GetFullPath($PackagePath).TrimEnd('\','/')
$manifest=Get-Content -LiteralPath (Join-Path $package 'plugin.json') -Raw | ConvertFrom-Json
if ($manifest.version -cne $version -or $manifest.id -cne 'tasks') {throw 'Wrong checked package.'}
$installed=[IO.Path]::GetFullPath('artifacts/todo-graph/plugins/tasks')
$files=@(Get-ChildItem -LiteralPath $package -File -Recurse)
foreach ($file in $files) {
 $relative=$file.FullName.Substring($package.Length+1); $target=Join-Path $installed $relative
 if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {throw "Managed package mismatch: $relative"}
}
$prefix="$base/api/plugins/tasks/projects/$ProjectId"
$monitor=Invoke-RestMethod "$prefix/jira/monitor" -TimeoutSec 20
$jira=Invoke-RestMethod "$prefix/jira" -TimeoutSec 20
$statuses=Invoke-RestMethod "$prefix/jira/statuses" -TimeoutSec 20
$core=@(Get-NetTCPConnection -LocalPort 5207 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique)
$snapshot=[ordered]@{ checkedAt=[DateTimeOffset]::UtcNow.ToString('O'); version=$version; projectId=$ProjectId.ToString('D'); matchedFiles=$files.Count; core=$core;
 plugins=@($catalog.plugins | Sort-Object id | Select-Object id,version,ownerProjectId); count=@($monitor.monitor.items).Count;
 accountKey=$monitor.monitor.account.key; startedAt=$monitor.monitor.startedAt; monitorRevision=$monitor.monitor.revision; lastReadAt=$monitor.monitor.lastReadAt;
 problem=$monitor.monitor.problem.code; decisionId=$monitor.monitor.problem.decisionId; settingsRevision=$jira.revision; setupCompleted=$jira.setupCompleted;
 sourceUrl=$jira.sourceUrl; statusesRevision=$statuses.revision; statuses=@($statuses.items | Select-Object id,name,color);
 coreRows=@($monitor.monitor.items | ForEach-Object {[ordered]@{id=$_.issue.id; key=$_.issue.key; assignee=$_.issue.assigneeKey; statusId=$_.issue.statusId; firstObservedAt=$_.firstObservedAt}}) }
if ($Phase -ceq 'Before') {
 if (Test-Path -LiteralPath $EvidenceDirectory) {throw 'Evidence already exists; inspect original operation instead of resubmission.'}
 $null=New-Item -ItemType Directory -Path $EvidenceDirectory
 $snapshot.operationId=[Guid]::NewGuid().ToString('D')
 $destination=Join-Path $EvidenceDirectory 'before.json'
} else {
 $before=Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'before.json') -Raw | ConvertFrom-Json
 if (($core -join ',') -cne ($before.core -join ',') -or $snapshot.count -ne $before.count -or $snapshot.accountKey -cne $before.accountKey -or $snapshot.monitorRevision -ne $before.monitorRevision -or $snapshot.problem -cne $before.problem -or $snapshot.decisionId -ne $before.decisionId) {throw 'Host/observation state changed; inspect separately, do not claim preservation.'}
 if ($snapshot.settingsRevision -ne $before.settingsRevision -or $snapshot.setupCompleted -ne $before.setupCompleted -or $snapshot.sourceUrl -cne $before.sourceUrl -or $snapshot.statusesRevision -ne $before.statusesRevision) {throw 'User settings changed; inspect separately.'}
 $neighbors=@($snapshot.plugins | Where-Object id -CNE 'tasks')
 if (@(Compare-Object @($before.plugins | Where-Object id -CNE 'tasks') $neighbors -Property id,version,ownerProjectId).Count) {throw 'Neighbor packages changed; inspect separately.'}
 if (@(Compare-Object @($before.coreRows) @($snapshot.coreRows | ForEach-Object {[pscustomobject]$_}) -Property id,key,assignee,statusId,firstObservedAt).Count) {throw 'Existing issue identity/status/history changed.'}
 $snapshot.operationId=$before.operationId; $snapshot.passed=$true; $snapshot.preferencesWritten=$false; $snapshot.jiraQueriesPerformed=$false
 $destination=Join-Path $EvidenceDirectory 'after.json'
}
if (Test-Path -LiteralPath $destination) {throw 'Evidence already exists; not overwriting.'}
[IO.File]::WriteAllText([IO.Path]::GetFullPath($destination),($snapshot | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
Write-Output "$Phase tasks${version}: $($files.Count) file hashes, $($snapshot.count) tasks, operation $($snapshot.operationId). Owner GET only."
