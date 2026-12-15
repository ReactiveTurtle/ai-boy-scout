param([string]$Root)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
$p = New-TodoGraphPluginUpdate -PackagePath (Join-Path (Get-Location) 'artifacts/plugin-update-fixtures/1.1.0') `
    -PreviousPackagePath (Join-Path (Get-Location) 'artifacts/plugin-update-fixtures/1.0.0') -ExpectedVersion '1.0.0' `
    -InstalledDirectory (Join-Path $Root 'plugins') -TransactionDirectory (Join-Path $Root 'disabled-case/transaction')
Install-TodoGraphPreparedPluginUpdate $p
