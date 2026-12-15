param(
    [Parameter(Mandatory = $true)][ValidateSet('Before','After')][string]$Mode,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [string]$BeforeSnapshot,
    [string]$FixtureResult
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Evidence output must be new.' }
$null = New-Item -ItemType Directory -Path $OutputDirectory
$base = 'http://127.0.0.1:5207'
$health = Invoke-RestMethod -Uri "$base/api/health" -TimeoutSec 15
$page = Invoke-WebRequest -Uri "$base/" -UseBasicParsing -TimeoutSec 15
$catalog = Invoke-RestMethod -Uri "$base/api/plugin-catalog" -TimeoutSec 15
$runtime = Invoke-RestMethod -Uri "$base/api/plugins" -TimeoutSec 15
if ($health.status -ne 'ok' -or $page.StatusCode -ne 200) { throw 'Installed API/UI is not HTTP-ready.' }
$inventory = @($runtime.plugins | Sort-Object id | Select-Object id,version,ownerProjectId,ownerProjectName)
$result = [ordered]@{
    mode = $Mode; capturedAt = [DateTimeOffset]::UtcNow.ToString('O'); apiReady = $true; uiHttpReady = $true
    installedPlugins = $inventory; limits = $catalog.limits; installedCommandExecuted = $false
    note = 'GET-only installed discovery/readiness check; command execution is proved separately by the isolated fixture, not by this GET.'
}
if ($Mode -eq 'After') {
    if (-not $BeforeSnapshot -or -not $FixtureResult) { throw 'After requires exact BeforeSnapshot and FixtureResult paths.' }
    $before = Get-Content -LiteralPath $BeforeSnapshot -Raw | ConvertFrom-Json
    $fixture = Get-Content -LiteralPath $FixtureResult -Raw | ConvertFrom-Json
    if (-not $fixture.passed) { throw 'Fixture did not pass.' }
    if (($inventory | ConvertTo-Json -Compress -Depth 5) -cne ($before.installedPlugins | ConvertTo-Json -Compress -Depth 5)) {
        throw 'Installed plugin inventory changed between snapshots; inspect the addressed evidence before attributing or modifying it.'
    }
    if (($catalog.limits.controlledMethods -join ',') -cne 'GET' -or ($catalog.limits.controlledCommandMethods -join ',') -cne 'POST' -or
        $catalog.limits.commandCallerBound -ne $true -or $catalog.limits.commandProjectRequired -ne $true -or
        $catalog.limits.commandBytes -ne 65536 -or $catalog.limits.commandDepth -ne 16 -or @($catalog.limits.supportedPermissions).Count -ne 0) {
        throw 'Installed host does not expose the verified, bounded caller-only command contract or widened the read-only/permission boundary.'
    }
    $published = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'artifacts/todo-graph'
    $hostHash = (Get-FileHash -LiteralPath (Join-Path $published 'TodoGraph.Plugins.Host.dll') -Algorithm SHA256).Hash
    $contractsHash = (Get-FileHash -LiteralPath (Join-Path $published 'ModuleContracts.dll') -Algorithm SHA256).Hash
    if ($hostHash -cne $fixture.hostSha256 -or $contractsHash -cne $fixture.contractsSha256) { throw 'Published host/SDK bytes differ from the actual command fixture; do not claim installed command equivalence.' }
    $result.inventoryPreserved = $true; $result.hostSha256 = $hostHash; $result.contractsSha256 = $contractsHash
    $result.fixtureResult = [IO.Path]::GetFullPath($FixtureResult)
    $result.beforeSnapshot = [IO.Path]::GetFullPath($BeforeSnapshot)
}
$path = Join-Path $OutputDirectory 'result.json'
[IO.File]::WriteAllText([IO.Path]::GetFullPath($path), ($result | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
Write-Host "PASS installed GET-only $Mode check: $path"
