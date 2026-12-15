param(
    [ValidateSet('Before','After')][string]$Phase,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$BeforeSnapshot,
    [string]$BaseUrl = 'http://127.0.0.1:5207',
    [string]$ProjectId = '37db93da-0111-4b8f-ba22-db7b003d91bb'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $root 'scripts/todograph-plugin-installation.ps1')
$outputPath = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $outputPath) { throw 'Use a new output directory; preserve previous receipts.' }
[IO.Directory]::CreateDirectory($outputPath) | Out-Null
$releases = @('artifacts/worktree-unavailable/release-launch-dc416b-r1','artifacts/worktree-unavailable/release-worktrees-dc416b-r1') | ForEach-Object {
    Get-Content -LiteralPath (Join-Path $root (Join-Path $_ 'release-preparation.json')) -Raw | ConvertFrom-Json
}
$record = [ordered]@{ checkedAt=[DateTimeOffset]::UtcNow.ToString('o'); phase=$Phase; passed=$false; visualVerified=$false; sizeFreshnessVerified=$false; writes=@(); releases=$releases; launchStates=@() }
$sourceProof = Get-Content -LiteralPath (Join-Path $root 'artifacts/worktree-unavailable/source-verification-dc416b.json') -Raw | ConvertFrom-Json
function Read-Api([string]$Path) { Invoke-RestMethod -Uri ($BaseUrl + $Path) -TimeoutSec 20 }
try {
    $runtime = Read-Api '/api/plugins'
    $record.plugins = @($runtime.plugins | Select-Object id,version,runtimeMode,ownerProjectId)
    $record.hostProcessId = (Get-NetTCPConnection -LocalPort ([Uri]$BaseUrl).Port -State Listen | Select-Object -First 1).OwningProcess
    foreach ($release in $releases) {
        $frozen = @($sourceProof.bundles | Where-Object id -eq $release.pluginId)
        if ($frozen.Count -ne 1 -or $frozen[0].sha256 -cne $release.uiSha256) { throw 'Release UI differs from the verified frozen source bundle.' }
        $plugin = @($runtime.plugins | Where-Object id -eq $release.pluginId)
        $expected = if ($Phase -eq 'Before') { $release.previousVersion } else { $release.version }
        if ($plugin.Count -ne 1 -or $plugin[0].version -cne $expected -or $plugin[0].runtimeMode -cne 'isolated-v1') { throw "Unexpected runtime baseline: $($release.pluginId); expected $expected" }
        $expectedOwner = if ($release.pluginId -eq 'application-launch') { $ProjectId } else { $null }
        if ($plugin[0].ownerProjectId -ne $expectedOwner) { throw 'Unexpected plugin ownership.' }
        if ((Get-TodoGraphPluginHash $release.target @(Get-TodoGraphPluginFiles $release.target)) -cne $release.packageHash) { throw 'Prepared release changed.' }
        if ((Get-TodoGraphPluginHash $release.previousPackage @(Get-TodoGraphPluginFiles $release.previousPackage)) -cne $release.previousHash) { throw 'Original package changed.' }
        $installed = Join-Path $root ('artifacts/todo-graph/plugins/' + $release.pluginId)
        $baseline = if ($Phase -eq 'Before') { $release.previousPackage } else { $release.target }
        foreach ($file in @(Get-TodoGraphPluginFiles $baseline)) {
            $relative = $file.Substring($baseline.TrimEnd('\','/').Length + 1)
            if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath (Join-Path $installed $relative) -Algorithm SHA256).Hash) { throw "Installed managed file mismatch: $($release.pluginId)/$relative" }
        }
        if ($Phase -eq 'After') {
            $assetPath = '/api/plugins/' + $release.pluginId + '/assets/ui/main.js'
            $asset = @($plugin[0].contributions | Where-Object { $_.entry -and ($_.entry -split '\?',2)[0] -ceq $assetPath })[0].entry
            if (-not $asset -or -not $asset.StartsWith($assetPath)) { throw 'Expected same-origin UI asset was not declared.' }
            $download = Join-Path $outputPath ($release.pluginId + '-served.js')
            Invoke-WebRequest -Uri ($BaseUrl + $asset) -UseBasicParsing -TimeoutSec 20 -OutFile $download
            if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -cne $release.uiSha256) { throw 'Served UI differs from the frozen release.' }
        }
    }
    $catalog = Read-Api "/api/plugins/git-worktrees/projects/$ProjectId/catalog"
    if (-not $catalog.loaded) { throw 'Expected loaded worktree catalog.' }
    $record.worktreePaths = @($catalog.snapshot.worktrees | ForEach-Object path)
    $queue = Read-Api "/api/plugins/git-worktrees/projects/$ProjectId/removal-queue"
    $record.queueIds = @($queue.items | ForEach-Object requestId)
    if ($Phase -eq 'Before') {
        $record.operations = @($releases | ForEach-Object { [ordered]@{ pluginId=$_.pluginId; operationId=[Guid]::NewGuid().ToString('D'); expectedVersion=$_.previousVersion; version=$_.version } })
        # Sequential read-only preflight: one request at a time; no process is stopped.
        foreach ($tree in @($catalog.snapshot.worktrees | Where-Object { -not $_.isMainWorktree })) {
            $state = Read-Api ("/api/projects/$ProjectId/worktree/application?directory=" + [Uri]::EscapeDataString($tree.path))
            if (-not $state.services -or $state.directory -cne $tree.path) { throw 'Launch preflight returned an unconfirmed address/state.' }
            $record.launchStates += [ordered]@{ directory=$state.directory; observedAt=$state.observedAt; canStop=$state.canStop; startDisabledReason=$state.startDisabledReason; services=@($state.services | Select-Object name,state,processIds,canStop,instanceId) }
            if ($state.canStop -or @($state.services | Where-Object { $_.canStop -or $_.processIds.Count -gt 0 -or $_.state -in @('Running','Starting','Stopping','WaitingForLaunch') }).Count) { throw "Active managed application needs a separate human decision before maintenance: $($tree.path). No Stop sent." }
        }
    } else {
        $before = Get-Content -LiteralPath $BeforeSnapshot -Raw | ConvertFrom-Json
        if ($record.hostProcessId -ne $before.hostProcessId) { throw 'Host process changed; no no-restart claim.' }
        foreach ($sibling in @($before.plugins | Where-Object { $_.id -notin @('git-worktrees','application-launch') })) {
            $actual = @($runtime.plugins | Where-Object id -eq $sibling.id)
            if ($actual.Count -ne 1 -or $actual[0].version -cne $sibling.version -or $actual[0].ownerProjectId -ne $sibling.ownerProjectId) { throw 'A sibling changed during maintenance; inspect concurrent state.' }
        }
        if (@(Compare-Object @($before.worktreePaths | Sort-Object) @($record.worktreePaths | Sort-Object)).Count) { throw 'Worktree paths changed since preflight.' }
        foreach ($id in $before.queueIds) { if ($id -notin $record.queueIds) { throw 'A removal queue record from preflight is absent.' } }
        $sizes = Read-Api "/api/plugins/git-worktrees/projects/$ProjectId/sizes"
        $sizes | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $outputPath 'sizes.json') -Encoding UTF8
        $record.unavailablePaths = @($catalog.snapshot.worktrees | Where-Object { -not $_.exists -or $_.prunable -or $_.summary.accessible -eq $false } | ForEach-Object path)
        # One available and one unavailable path, not a second full enumeration.
        $examples = @($catalog.snapshot.worktrees | Where-Object { -not $_.isMainWorktree -and $_.exists -and -not $_.prunable } | Select-Object -First 1)
        $examples += @($catalog.snapshot.worktrees | Where-Object { -not $_.exists -or $_.prunable } | Select-Object -First 1)
        foreach ($tree in $examples) {
            $state = Read-Api ("/api/projects/$ProjectId/worktree/application?directory=" + [Uri]::EscapeDataString($tree.path))
            if ($state.directory -cne $tree.path -or -not $state.observedAt -or -not $state.services) { throw 'Live application state/address was not confirmed.' }
            if ((-not $tree.exists -or $tree.prunable) -and $state.canStart) { throw 'Unavailable path was unexpectedly startable.' }
            $record.launchStates += $state
        }
    }
    $record.passed = $true
    Write-Output "PASS $Phase UI-only maintenance check; worktree paths=$($record.worktreePaths.Count), queue records=$($record.queueIds.Count). No visual or size-freshness claim."
} catch { $record.error=$_.Exception.Message; throw }
finally { [IO.File]::WriteAllText((Join-Path $outputPath 'result.json'),($record | ConvertTo-Json -Depth 25),[Text.UTF8Encoding]::new($false)) }
