param(
    [string]$BaseUrl = 'http://127.0.0.1:5207',
    [string]$ProjectId,
    [string]$ExpectedVersion = '2.0.7',
    [string]$PackagePath = 'artifacts/worktree-size/prepared-r1/git-worktrees',
    [DateTimeOffset]$FreshAfter = [DateTimeOffset]::MinValue,
    [ValidateRange(1,600)][int]$WaitSeconds = 115,
    [string]$Output = ('artifacts/worktree-size/installed-api-' + [Guid]::NewGuid().ToString('N'))
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your SessionId.' }
$outputPath = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$result = [ordered]@{ passed = $false; baseUrl = $BaseUrl; visualVerified = $false; writes = @() }
function Read-Api([string]$Path) { Invoke-RestMethod -Uri ($BaseUrl + $Path) -TimeoutSec 30 }
try {
    $runtime = Read-Api '/api/plugins'
    $plugin = @($runtime.plugins | Where-Object id -eq 'git-worktrees')
    if ($plugin.Count -ne 1 -or $plugin[0].version -ne $ExpectedVersion -or $plugin[0].runtimeMode -ne 'isolated-v1') { throw 'Expected running isolated git-worktrees version was not confirmed.' }
    $result.version = $plugin[0].version
    if (-not $ProjectId) {
        $projects = @(Read-Api '/api/projects')
        $selected = $projects | Where-Object name -Match 'service.management' | Select-Object -First 1
        if (-not $selected) { $selected = $projects | Select-Object -First 1 }
        if (-not $selected) { throw 'No project available for the addressed check.' }
        $ProjectId = $selected.id
    }
    $result.projectId = $ProjectId
    $description = Read-Api "/api/plugin-catalog/git-worktrees?projectId=$ProjectId"
    if (-not $description.available -or -not @($description.api.operations | Where-Object id -eq 'sizes.read').Count) { throw 'sizes.read is not available in the actual public catalog.' }
    $catalog = Read-Api "/api/plugins/git-worktrees/projects/$ProjectId/catalog"
    if (-not $catalog.loaded) { throw 'Known project inventory is not loaded.' }
    $expectedRows = @($catalog.snapshot.worktrees | Where-Object { $_.exists -and -not $_.prunable })
    $deadline = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
    $readErrors = [Collections.Generic.HashSet[string]]::new()
    do {
        $sizes = Read-Api "/api/plugins/git-worktrees/projects/$ProjectId/sizes"
        if ($sizes.storageError) { throw "Size storage error: $($sizes.storageError)" }
        if ($sizes.error) { [void]$readErrors.Add([string]$sizes.error) }
        $ready = @($sizes.snapshot.worktrees | Where-Object { $null -ne $_.bytes -and -not $_.error })
        $freshReady = $true
        if ($FreshAfter -ne [DateTimeOffset]::MinValue) {
            foreach ($expectedRow in $expectedRows) {
                $row = $sizes.snapshot.worktrees | Where-Object path -eq $expectedRow.path | Select-Object -First 1
                if (-not $row -or $null -eq $row.bytes -or $row.error -or -not $row.observedAt -or [DateTimeOffset]$row.observedAt -lt $FreshAfter) { $freshReady = $false; break }
            }
        }
        if ($sizes.loaded -and $ready.Count -gt 0 -and -not $sizes.error -and $freshReady) { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Installed measurement did not complete within the scenario budget. Ready=$($ready.Count); expected available=$($expectedRows.Count); last error=$($sizes.error)" }
        Start-Sleep -Seconds 1
    } while ($true)
    $result.initialReadErrors = @($readErrors)
    $sizes | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $outputPath 'sizes.json') -Encoding UTF8
    $rows = @($sizes.snapshot.worktrees)
    if (-not $rows.Count) { throw 'No worktree size rows were returned.' }
    $measured = @($rows | Where-Object { $null -ne $_.bytes -and -not $_.error })
    if (-not $measured.Count) { throw 'No worktree size measurement succeeded.' }
    foreach ($row in $rows) {
        if ($null -ne $row.bytes -and ($row.bytes -lt 0 -or -not $row.observedAt)) { throw 'Invalid measured size/timestamp.' }
        if ($null -eq $row.bytes -and -not $row.error -and -not $row.pending) { throw 'Unknown size was returned without queue/error state.' }
    }
    $result.worktrees = $rows.Count
    $result.measured = $measured.Count
    $result.pending = @($rows | Where-Object pending).Count
    $result.activePath = $sizes.activePath
    if ($FreshAfter -ne [DateTimeOffset]::MinValue) { $result.freshAfter = $FreshAfter.ToString('o'); $result.allAvailableFresh = $true; $result.expectedAvailable = $expectedRows.Count }
    $result.failed = @($rows | Where-Object error | Select-Object path,bytes,observedAt,error)
    if ($catalog.loaded -and $catalog.snapshot.repositoryPath -ne $sizes.snapshot.repositoryPath) { throw 'Catalog and sizes refer to different repository roots.' }
    $asset = @($plugin[0].contributions | Where-Object slot -eq 'repository.content')[0].entry
    if (-not $asset.StartsWith('/api/plugins/git-worktrees/assets/')) { throw 'Unexpected UI asset address.' }
    $installedAsset = Join-Path $outputPath 'installed-main.js'
    Invoke-WebRequest -Uri ($BaseUrl + $asset) -UseBasicParsing -TimeoutSec 30 -OutFile $installedAsset
    $actualHash = (Get-FileHash -LiteralPath $installedAsset -Algorithm SHA256).Hash
    $expectedHash = (Get-FileHash -LiteralPath (Join-Path $PackagePath 'ui/main.js') -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash) { throw 'Served UI bundle does not match the prepared package.' }
    $result.uiAssetSha256 = $actualHash
    $result.passed = $true
    Write-Host "PASS installed git-worktrees $($result.version): $($result.measured)/$($result.worktrees) measured, $($result.pending) pending; UI asset SHA256 matches. This does not claim all queued folders or visual verification."
    $rows | Select-Object path,@{Name='GiB';Expression={if ($null -ne $_.bytes) { [Math]::Round($_.bytes / 1GB, 3) } else { $null }}},observedAt,error | Format-Table -AutoSize
    Write-Host "Evidence: $outputPath"
} catch {
    $result.error = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $outputPath 'result.json') -Encoding UTF8
}
