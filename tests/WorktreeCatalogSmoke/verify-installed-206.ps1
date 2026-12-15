param([string]$EvidencePath = 'artifacts/worktree-compact/install-206-20261207')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$before = Get-Content -LiteralPath (Join-Path $EvidencePath 'before.json') -Raw | ConvertFrom-Json
$base = 'http://127.0.0.1:5207'
$project = '37db93da-0111-4b8f-ba22-db7b003d91bb'
$result = [ordered]@{ObservedAt=[DateTimeOffset]::Now.ToString('o');OperationId=$before.OperationId;UiChecked=$false;Checks=@();Failure=$null}
function Read-Api([string]$Path) {
    $response = Invoke-WebRequest -UseBasicParsing ($base + $Path) -TimeoutSec 20
    if ($response.StatusCode -ne 200) { throw "Unexpected HTTP status for $Path" }
    return ($response.Content | ConvertFrom-Json)
}
try {
    $plugins = (Read-Api '/api/plugins').plugins
    $plugin = $plugins | Where-Object { $_.id -eq 'git-worktrees' }
    $result.Version = $plugin.version
    if ($plugin.version -ne '2.0.6') { throw "Expected installed2.0.6; observed $($plugin.version)" }
    $result.Checks += 'Installed plugin catalog reports2.0.6'
    $result.HostPid = @(Get-NetTCPConnection -LocalPort 5207 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique)
    $result.HostUnchanged = (($result.HostPid -join ',') -eq (@($before.HostPid) -join ','))
    $neighborsBefore = @($before.Plugins | Where-Object { $_.id -ne 'git-worktrees' } | ForEach-Object { "$($_.id)=$($_.version)" } | Sort-Object)
    $neighborsAfter = @($plugins | Where-Object { $_.id -ne 'git-worktrees' } | ForEach-Object { "$($_.id)=$($_.version)" } | Sort-Object)
    $result.NeighborVersionChanges = @(Compare-Object $neighborsBefore $neighborsAfter | Select-Object InputObject,SideIndicator)
    $asset = Invoke-WebRequest -UseBasicParsing ($base + '/api/plugins/git-worktrees/assets/ui/main.js?v=2.0.6') -TimeoutSec 20
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actual = ([BitConverter]::ToString($sha.ComputeHash($asset.RawContentStream.ToArray()))).Replace('-', '') }
    finally { $sha.Dispose() }
    $expected = (Get-FileHash -LiteralPath (Join-Path $before.Candidate 'ui/main.js') -Algorithm SHA256).Hash
    $result.AssetSha256 = $actual
    if ($actual -ne $expected) { throw 'Installed HTTP asset does not match the preparedR3 package.' }
    $result.Checks += 'Installed HTTP UI asset SHA256 matches preparedR3'
    $catalog = Read-Api "/api/plugins/git-worktrees/projects/$project/catalog"
    $result.Catalog = [ordered]@{Loaded=$catalog.loaded;Updating=$catalog.updating;ObservedAt=$catalog.observedAt;Error=$catalog.error;StorageError=$catalog.storageError;Count=@($catalog.snapshot.worktrees).Count}
    if (-not $catalog.loaded -or $null -eq $catalog.snapshot) { throw 'Catalog endpoint answered, but no last-good catalog is loaded.' }
    $result.Checks += 'Installed catalog API returns a loaded last-good snapshot'
    $queue = Read-Api "/api/plugins/git-worktrees/projects/$project/removal-queue"
    $result.RemovalQueueCount = @($queue.items).Count
    $result.Checks += 'Installed removal queue read succeeds; no command sent'
    if (-not $result.HostUnchanged) { throw 'Host PID changed during publication; inspect before claiming no host restart.' }
    if ($result.NeighborVersionChanges.Count -ne 0) { throw 'Neighbor versions changed during publication; cause is not established by this check.' }
    $result.Checks += 'Host PID and neighbor plugin versions unchanged'
} catch { $result.Failure = $_.Exception.Message }
$json = $result | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText([IO.Path]::GetFullPath((Join-Path $EvidencePath 'after.json')), $json, [Text.UTF8Encoding]::new($false))
$json
if ($result.Failure) { throw $result.Failure }
