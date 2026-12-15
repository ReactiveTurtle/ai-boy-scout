param(
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory,
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Parameter(Mandatory = $true)][string]$SourceUrl,
    [string]$ExpectedVersion = '0.1.1',
    [switch]$RequireSetupState
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$before = Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'before.json') -Raw | ConvertFrom-Json
$resultPath = Join-Path $EvidenceDirectory 'after.json'
if (Test-Path -LiteralPath $resultPath) { throw 'After evidence already exists. Inspect it instead of overwriting.' }
$base = 'http://127.0.0.1:5207'
$health = Invoke-RestMethod -Uri "$base/api/health" -TimeoutSec 20
$catalog = Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 20
$tasks = @($catalog.plugins | Where-Object id -CEQ 'tasks')
if ($health.status -ne 'ok' -or $tasks.Count -ne 1 -or $tasks[0].version -cne $ExpectedVersion -or $null -ne $tasks[0].ownerProjectId -or @($catalog.errors | Where-Object id -CEQ 'tasks').Count) { throw "Global tasks $ExpectedVersion runtime/health not confirmed." }
$core = @(Get-NetTCPConnection -LocalPort 5207 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique)
if (($core -join ',') -cne ($before.coreProcessIds -join ',')) { throw 'Core listener PID changed. Inspect rather than claiming a non-restarting update.' }
$package = [IO.Path]::GetFullPath($PackagePath).TrimEnd('\','/')
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins/tasks')
$files = @(Get-ChildItem -LiteralPath $package -File -Recurse)
foreach ($file in $files) {
    $relative = $file.FullName.Substring($package.Length + 1)
    $target = Join-Path $installed $relative
    if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) { throw "Installed candidate bytes differ: $relative" }
}
$binding = Get-Content -LiteralPath (Join-Path $installed '.todograph-installation.json') -Raw | ConvertFrom-Json
if ($null -ne $binding.projectId -or (Test-Path -LiteralPath (Join-Path $installed 'disabled'))) { throw 'Global binding/disabled state changed.' }
$neighbors = @($catalog.plugins | Where-Object id -CNE 'tasks' | Sort-Object id | Select-Object id,version,ownerProjectId,ownerProjectName)
$oldNeighbors = @($before.plugins | Where-Object id -CNE 'tasks')
$changes = @(Compare-Object -ReferenceObject $oldNeighbors -DifferenceObject $neighbors -Property id,version,ownerProjectId,ownerProjectName)
$prefix = "$base/api/plugins/tasks/projects/$ProjectId"
$list = Invoke-RestMethod -Uri "$prefix/tasks" -TimeoutSec 20
$jira = Invoke-RestMethod -Uri "$prefix/jira" -TimeoutSec 20
if ([string]$list.projectId -cne $ProjectId.ToString('D') -or $null -eq $list.items -or 'token' -cin @($jira.PSObject.Properties.Name) -or 'protectedToken' -cin @($jira.PSObject.Properties.Name)) { throw 'Tasks/settings projection not confirmed.' }
if ($RequireSetupState -and ($jira.setupCompleted -isnot [bool] -or ('sourceUrl' -cnotin @($jira.PSObject.Properties.Name)) -or ($null -ne $jira.sourceUrl -and $jira.sourceUrl -isnot [string]))) { throw 'Durable setup/source projection not confirmed.' }
function Read-Preview([string]$Uri) {
    try { $response = Invoke-WebRequest -Uri $Uri -UseBasicParsing -TimeoutSec 25; return [ordered]@{ status = [int]$response.StatusCode; body = ($response.Content | ConvertFrom-Json) } }
    catch [Net.WebException] {
        $response = $_.Exception.Response
        if ($null -eq $response) { return [ordered]@{ status = 0; body = @{ error = 'Preview transport failed; result unknown, no retry performed.' } } }
        $text = $_.ErrorDetails.Message
        if (-not $text) {
            $reader = [IO.StreamReader]::new($response.GetResponseStream())
            try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $body = $null
        try { $body = $text | ConvertFrom-Json } catch { $body = @{ error = 'Non-JSON preview error; raw content was not retained.' } }
        return [ordered]@{ status = [int]$response.StatusCode; body = $body }
    }
}
$encoded = [Uri]::EscapeDataString($SourceUrl)
$filter = Read-Preview "$prefix/jira/source/filter?sourceUrl=$encoded"
$sprints = Read-Preview "$prefix/jira/source/sprints?sourceUrl=$encoded&startAt=0"
$result = [ordered]@{
    capturedAt = [DateTimeOffset]::UtcNow.ToString('O'); operationId = $before.operationId
    deployed = $true; version = $ExpectedVersion; installedFilesMatch = $files.Count; coreProcessIds = $core; coreUnchanged = $true
    neighborChanges = $changes; taskCount = @($list.items).Count; jiraRevision = $jira.revision; tokenConfigured = $jira.tokenConfigured
    setupCompleted = $jira.setupCompleted; savedSourceUrl = $jira.sourceUrl
    filter = $filter; sprints = $sprints; sourceFilterConfirmed = ($filter.status -eq 200); activeSprintsConfirmed = ($sprints.status -eq 200)
    uiVerified = $false; jiraWrites = $false; browserStarted = $false
}
[IO.File]::WriteAllText([IO.Path]::GetFullPath($resultPath), ($result | ConvertTo-Json -Depth 14), [Text.UTF8Encoding]::new($false))
Write-Host "PASS tasks scoped deployment: version $ExpectedVersion, original candidate bytes, core PID unchanged. Source filter HTTP=$($filter.status), sprints HTTP=$($sprints.status); UI unverified. Evidence: $resultPath"
