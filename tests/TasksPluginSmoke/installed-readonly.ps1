param(
    [Parameter(Mandatory = $true)][ValidateSet('Before','After')][string]$Mode,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [string]$BeforeSnapshot,
    [string[]]$ConcurrentUpdateJournal = @()
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Evidence output must be new.' }
$null = New-Item -ItemType Directory -Path $OutputDirectory
$package = [IO.Path]::GetFullPath($PackagePath).TrimEnd('\','/')
$manifest = Get-Content -LiteralPath (Join-Path $package 'plugin.json') -Raw | ConvertFrom-Json
if ($manifest.id -cne 'tasks' -or $manifest.version -cne '0.1.0' -or $manifest.runtimeMode -cne 'isolated-v1') { throw 'Not the explicitly approved package identity/version/runtime.' }
$dllHash = (Get-FileHash -LiteralPath (Join-Path $package 'Tasks.Plugin.dll') -Algorithm SHA256).Hash
$uiHash = (Get-FileHash -LiteralPath (Join-Path $package 'ui/main.js') -Algorithm SHA256).Hash
if ($dllHash -cne '9446F12D3C93C7ABEF1EEFCE692E2577929C3211E5167DA5D30CBC0DF5E8D646' -or
    $uiHash -cne 'AF2B4B1E0531F3803F29C2F94D08766EBE7D0A9FDB99711759DE90A318E18B54') { throw 'Package differs from final actual runtime/Chrome evidence.' }
$files = @(Get-ChildItem -LiteralPath $package -File -Recurse | Sort-Object FullName | ForEach-Object {
    [ordered]@{ path = $_.FullName.Substring($package.Length + 1).Replace('\','/'); hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$base = 'http://127.0.0.1:5207'
$health = Invoke-RestMethod -Uri "$base/api/health" -TimeoutSec 20
$page = Invoke-WebRequest -Uri "$base/" -UseBasicParsing -TimeoutSec 20
$runtime = Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 20
if ($health.status -ne 'ok' -or $page.StatusCode -ne 200) { throw 'Installed API/UI is not HTTP-ready.' }
$inventory = @($runtime.plugins | Sort-Object id | Select-Object id,version,ownerProjectId,ownerProjectName)
$tasks = @($inventory | Where-Object id -CEQ 'tasks')
$result = [ordered]@{ mode = $Mode; capturedAt = [DateTimeOffset]::UtcNow.ToString('O'); apiReady = $true; uiReady = $true;
    packagePath = $package; packageFiles = $files; installedPlugins = $inventory; writes = $false; jiraCheckExecuted = $false }
$installed = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'artifacts/todo-graph/plugins/tasks'
if ($Mode -eq 'Before') {
    if ($tasks.Count -ne 0 -or (Test-Path -LiteralPath $installed)) { throw 'tasks already exists. Do not retry installation; inspect its actual state.' }
} else {
    if (-not $BeforeSnapshot) { throw 'After requires BeforeSnapshot.' }
    $before = Get-Content -LiteralPath $BeforeSnapshot -Raw | ConvertFrom-Json
    if ($tasks.Count -ne 1 -or $tasks[0].version -cne '0.1.0' -or $null -ne $tasks[0].ownerProjectId) { throw 'Installed tasks global identity/version not confirmed.' }
    $neighbors = @($inventory | Where-Object id -CNE 'tasks')
    $expectedNeighbors = @($before.installedPlugins | Select-Object id,version,ownerProjectId,ownerProjectName)
    $concurrent = @()
    foreach ($journalPath in $ConcurrentUpdateJournal) {
        # Account only for explicitly named, inspected completed host maintenance receipts.
        # No discovery, broad ignore-list, permission or package change is performed here.
        $journal = Get-Content -LiteralPath $journalPath -Raw | ConvertFrom-Json
        $operation = [Guid]::Empty
        if ($journal.phase -cne 'Completed' -or -not [Guid]::TryParse($journal.operationId, [ref]$operation) -or $operation -eq [Guid]::Empty -or
            [IO.Path]::GetFullPath($journal.catalog).TrimEnd('\','/') -ine [IO.Path]::GetDirectoryName($installed)) { throw 'Concurrent update receipt is not a completed operation of this installation.' }
        $old = @($expectedNeighbors | Where-Object id -CEQ $journal.id)
        $actual = @($neighbors | Where-Object id -CEQ $journal.id)
        if ($old.Count -ne 1 -or $actual.Count -ne 1 -or $old[0].version -cne $journal.previousVersion -or $actual[0].version -cne $journal.version) { throw 'Concurrent receipt does not explain the exact observed neighbor version transition.' }
        $concurrent += [ordered]@{ id = $journal.id; operationId = $journal.operationId; previousVersion = $journal.previousVersion; version = $journal.version; journal = [IO.Path]::GetFullPath($journalPath) }
        $old[0].version = $journal.version
    }
    if (($neighbors | ConvertTo-Json -Compress -Depth 5) -cne ($expectedNeighbors | ConvertTo-Json -Compress -Depth 5)) { throw 'Unaccounted neighbor identities/versions/ownership changed; inspect rather than modify.' }
    if (($files | ConvertTo-Json -Compress -Depth 5) -cne ($before.packageFiles | ConvertTo-Json -Compress -Depth 5)) { throw 'Original package changed after Before snapshot.' }
    foreach ($file in $files) {
        $target = Join-Path $installed $file.path
        if (-not (Test-Path -LiteralPath $target -PathType Leaf) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -cne $file.hash) { throw "Installed file differs from approved original: $($file.path)" }
    }
    $binding = Get-Content -LiteralPath (Join-Path $installed '.todograph-installation.json') -Raw | ConvertFrom-Json
    if ($null -ne $binding.projectId -or (Test-Path -LiteralPath (Join-Path $installed 'disabled'))) { throw 'Global binding/disabled state differs from approved installation.' }
    if (@($runtime.errors | Where-Object id -CEQ 'tasks').Count) { throw 'tasks has runtime loading errors.' }
    # Windows PowerShell emits a JSON top-level array as one pipeline object.
    # Assign it directly before enumeration; @(Invoke-RestMethod ...) nests that array.
    $projects = Invoke-RestMethod -Uri "$base/api/projects" -TimeoutSec 20
    $checks = @()
    foreach ($project in @($projects | Select-Object -First 2)) {
        $projectId = [Guid]::Empty
        if (-not [Guid]::TryParse([string]$project.id, [ref]$projectId) -or $projectId -eq [Guid]::Empty) { throw 'Expected one project UUID before constructing its read-only URL.' }
        $prefix = "$base/api/plugins/tasks/projects/$($project.id)"
        $list = Invoke-RestMethod -Uri "$prefix/tasks" -TimeoutSec 20
        $settings = Invoke-RestMethod -Uri "$prefix/jira" -TimeoutSec 20
        if ($list.projectId -ne $project.id -or $null -eq $list.items -or $null -eq $settings.canStoreToken -or 'token' -cin @($settings.PSObject.Properties.Name) -or 'protectedToken' -cin @($settings.PSObject.Properties.Name)) { throw 'Installed tasks/settings projection not confirmed.' }
        $checks += [ordered]@{ projectId = $project.id; taskCount = @($list.items).Count; jiraRevision = $settings.revision; tokenConfigured = $settings.tokenConfigured; canStoreToken = $settings.canStoreToken }
    }
    $result.projectChecks = $checks; $result.neighborsPreserved = ($concurrent.Count -eq 0); $result.neighborsAccountedFor = $true
    $result.concurrentUpdates = $concurrent; $result.installedBytesMatch = $true
}
$path = Join-Path $OutputDirectory 'result.json'
[IO.File]::WriteAllText([IO.Path]::GetFullPath($path), ($result | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
Write-Host "PASS tasks installed GET-only $Mode check: $path"
