param([Parameter(Mandatory=$true)][string]$Root)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$source = Join-Path $Root 'v1'
$manifest = [ordered]@{ id='isolated-contract'; name='Owned isolated contract'; version='1.0.0'; apiVersion=1; assembly='RuntimeFixture.dll'; contributions=@(); runtimeMode='isolated-v1' }
$path = Join-Path $source 'plugin.json'
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
$work = Join-Path $Root ('contract-validation-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
$target = Join-Path $work 'never-installed'
$prepared = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $target -StageDirectory (Join-Path $work 'valid-stage')
if ($prepared.Id -ne 'isolated-contract' -or (Test-Path -LiteralPath $prepared.Destination)) { throw 'Preparation installed or changed the wrong package.' }
foreach ($bad in @('isolated-v99', 'Startup', $null)) {
    $manifest.runtimeMode = $bad
    [IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    $rejected = $false
    try { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $target -StageDirectory (Join-Path $work ('bad-' + [Guid]::NewGuid().ToString('N'))) | Out-Null }
    catch { if ($_.Exception.Message -notmatch 'runtimeMode') { throw }; $rejected = $true }
    if (-not $rejected -or (Test-Path -LiteralPath (Join-Path $target 'isolated-contract'))) { throw 'Invalid runtimeMode accepted or installed.' }
}
$manifest.runtimeMode = 'isolated-v1'; $manifest.assembly = $null
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
$rejected = $false
try { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $target -StageDirectory (Join-Path $work 'no-dll') | Out-Null }
catch { if ($_.Exception.Message -notmatch 'runtimeMode') { throw }; $rejected = $true }
if (-not $rejected) { throw 'isolated-v1 without DLL was accepted.' }
$manifest.assembly = 'RuntimeFixture.dll'; $manifest.exports = @('assignment-guard')
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $target -StageDirectory (Join-Path $work 'guard-stage') | Out-Null
foreach ($bad in @(
    @{ mode='startup'; exports=@('assignment-guard') },
    @{ mode='isolated-v1'; exports=@('assignment-guard', 'assignment-guard') },
    @{ mode='isolated-v1'; exports=@('unsupported-capability') },
    @{ mode='isolated-v1'; exports=$null },
    @{ mode='isolated-v1'; exports='assignment-guard' }
)) {
    $manifest.runtimeMode = $bad.mode; $manifest.exports = $bad.exports
    [IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    $rejected = $false
    try { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $target -StageDirectory (Join-Path $work ('exports-' + [Guid]::NewGuid().ToString('N'))) | Out-Null }
    catch { if ($_.Exception.Message -notmatch 'exports') { throw }; $rejected = $true }
    if (-not $rejected) { throw 'Invalid exports were accepted.' }
}
Write-Host 'PASS package validator: isolated-v1 snapshot only, unknown/null/case modes and missing DLL rejected; nothing installed.'
Write-Host 'PASS exports snapshot validation: assignment-guard accepted, startup/unknown/duplicate/null/non-array refused; DLL never executed.'
