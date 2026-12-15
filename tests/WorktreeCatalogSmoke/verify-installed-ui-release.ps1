param(
    [Parameter(Mandatory=$true)][string]$ReleaseRoot,
    [Parameter(Mandatory=$true)][string]$BeforeSnapshot,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$BaseUrl = 'http://127.0.0.1:5207'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$release = Get-Content -LiteralPath (Join-Path $ReleaseRoot 'release-preparation.json') -Raw | ConvertFrom-Json
$before = Get-Content -LiteralPath $BeforeSnapshot -Raw | ConvertFrom-Json
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory($outputPath) | Out-Null
$installed = Join-Path $root 'artifacts/todo-graph/plugins/git-worktrees'
$result = [ordered]@{ checkedAt=[DateTimeOffset]::UtcNow.ToString('o'); passed=$false; installed=$false; visualVerified=$false; version=$release.version; backendUnchanged=$false; writes=@() }
function Read-Api([string]$Path) { Invoke-RestMethod -Uri ($BaseUrl + $Path) -TimeoutSec 30 }
try {
    $runtime = Read-Api '/api/plugins'
    $plugin = @($runtime.plugins | Where-Object id -eq 'git-worktrees')
    if ($plugin.Count -ne 1 -or $plugin[0].version -cne $release.version -or $plugin[0].runtimeMode -cne 'isolated-v1' -or $plugin[0].ownerProjectId) { throw 'Expected global running isolated UI release was not confirmed.' }
    $result.installed = $true
    $listener = Get-NetTCPConnection -LocalPort ([Uri]$BaseUrl).Port -State Listen | Select-Object -First 1
    $result.hostProcessId = $listener.OwningProcess
    if ($listener.OwningProcess -ne $before.hostProcessId) { throw 'Host process changed; do not claim scoped no-restart proof.' }
    foreach ($sibling in @($before.plugins | Where-Object id -ne 'git-worktrees')) {
        $actual = @($runtime.plugins | Where-Object id -eq $sibling.id)
        if ($actual.Count -ne 1 -or $actual[0].version -cne $sibling.version -or $actual[0].ownerProjectId -ne $sibling.ownerProjectId) { throw "Concurrent/changed sibling state requires inspection: $($sibling.id)" }
    }
    foreach ($file in $release.unchangedBackendAndOtherFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $installed $file.path) -Algorithm SHA256).Hash -cne $file.sha256) { throw "Installed backend/package file differs: $($file.path)" }
    }
    $result.backendUnchanged = $true
    $manifest = Get-Content -LiteralPath (Join-Path $installed 'plugin.json') -Raw | ConvertFrom-Json
    if ($manifest.version -cne $release.version) { throw 'Installed manifest version mismatch.' }
    $project = '37db93da-0111-4b8f-ba22-db7b003d91bb'
    $hostCatalog = Read-Api "/api/plugin-catalog?projectId=$project"
    foreach ($slot in @('repository.row-tags','repository.row-details','repository.row-actions','repository.row-menu')) {
        if (-not @($hostCatalog.slots | Where-Object id -eq $slot).Count) { throw "Required actual host UI slot is unavailable: $slot" }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $catalog = Read-Api "/api/plugins/git-worktrees/projects/$project/catalog"
        if ($catalog.loaded) { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Previously loaded worktree catalog did not recover after the scoped update.' }
        Start-Sleep -Seconds 1
    } while ($true)
    $paths = @($catalog.snapshot.worktrees | ForEach-Object path)
    if (@(Compare-Object @($before.worktreePaths | Sort-Object) @($paths | Sort-Object)).Count) { throw 'Worktree paths changed since preflight; inspect before claiming preservation.' }
    $queue = Read-Api "/api/plugins/git-worktrees/projects/$project/removal-queue"
    $queueIds = @($queue.items | ForEach-Object requestId)
    foreach ($job in $before.queue) { if ($job.requestId -notin $queueIds) { throw "A previous removal queue record is absent: $($job.requestId)" } }
    $result.worktrees = $paths.Count
    $result.preservedQueueRecords = @($before.queue).Count
    $freshAfter = [DateTimeOffset]::UtcNow
    & (Join-Path $root 'tests/WorktreeSizeSmoke/installed-api.ps1') -BaseUrl $BaseUrl -ProjectId $project -ExpectedVersion $release.version -PackagePath $release.target -FreshAfter $freshAfter -WaitSeconds 115 -Output (Join-Path $outputPath 'sizes')
    if (-not $?) { throw 'Installed size/API/served-asset verification failed.' }
    $sizes = Get-Content -LiteralPath (Join-Path $outputPath 'sizes/result.json') -Raw | ConvertFrom-Json
    if (-not $sizes.passed -or -not $sizes.allAvailableFresh -or $sizes.uiAssetSha256 -cne $release.uiSha256) { throw 'Fresh measurements or exact served UI bytes were not confirmed.' }
    $result.measured = $sizes.measured
    $result.expectedAvailable = $sizes.expectedAvailable
    $result.uiAssetSha256 = $sizes.uiAssetSha256
    $result.passed = $true
    Write-Output "PASS installed UI release $($release.version): exact existing backend, unchanged host/siblings, worktree/queue preservation, fresh sizes and served UI SHA256. Visual verification is NOT claimed."
} catch { $result.error=$_.Exception.Message; throw }
finally { [IO.File]::WriteAllText((Join-Path $outputPath 'result.json'),($result | ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false)) }
