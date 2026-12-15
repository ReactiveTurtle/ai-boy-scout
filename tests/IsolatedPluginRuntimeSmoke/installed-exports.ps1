param(
    [string]$ExpectedPluginId,
    [string]$ExpectedVersion,
    [Guid]$ExpectedProjectId
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
node tests/PluginWorkshopSmoke/autonomy-installed.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node tests/IsolatedPluginRuntimeSmoke/installed-maintenance.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$catalog = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/plugins' -TimeoutSec 15
if (@($catalog.errors).Count -ne 0) { throw 'Installed plugin catalog contains errors.' }
if ($ExpectedPluginId) {
    $plugin = @($catalog.plugins | Where-Object { $_.id -eq $ExpectedPluginId })
    if ($plugin.Count -ne 1 -or $plugin[0].version -ne $ExpectedVersion -or $plugin[0].ownerProjectId -ne $ExpectedProjectId.ToString('D')) {
        throw 'Expected installed package version/ownership was not preserved.'
    }
}
$directory = Join-Path (Get-Location) ('artifacts/plugin-export-installed/' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($directory) | Out-Null
$result = [ordered]@{
    passed = $true; readOnly = $true; checkedAt = [DateTimeOffset]::UtcNow.ToString('o')
    expectedPluginId = $ExpectedPluginId; expectedVersion = $ExpectedVersion; expectedProjectId = $ExpectedProjectId.ToString('D')
    plugins = @($catalog.plugins | Select-Object id, version, runtimeMode, ownerProjectId)
    limits = 'Published export-host/instruction markers, local Info and native API/catalog only. Actual guard calls/reload/collection use owned fixtures, not an installed test package.'
}
[IO.File]::WriteAllText((Join-Path $directory 'result.json'), ($result | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
Write-Output "PASS installed export host/instructions/Info/API/catalog and requested version/ownership preservation. $directory"
