param([ValidateSet('install', 'prepare', 'apply', 'restore', 'mark-started')][string]$Action, [string]$Root)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
$installed = Join-Path $Root 'plugins'
$transaction = Join-Path $Root 'update'
switch ($Action) {
    'install' {
        [IO.Directory]::CreateDirectory($installed) | Out-Null
        $prepared = New-TodoGraphPluginInstallation -PackagePath (Join-Path (Get-Location) 'artifacts/plugin-update-fixtures/1.0.0') `
            -InstalledDirectory $installed -StageDirectory (Join-Path $Root 'install/package')
        Install-TodoGraphPreparedPlugin $prepared
    }
    'prepare' {
        $null = New-TodoGraphPluginUpdate -PackagePath (Join-Path (Get-Location) 'artifacts/plugin-update-fixtures/1.1.0') `
            -PreviousPackagePath (Join-Path (Get-Location) 'artifacts/plugin-update-fixtures/1.0.0') -ExpectedVersion '1.0.0' `
            -InstalledDirectory $installed -TransactionDirectory $transaction
    }
    'apply' {
        $prepared = Get-Content -LiteralPath (Join-Path $transaction 'update-state.json') -Raw | ConvertFrom-Json
        Install-TodoGraphPreparedPluginUpdate $prepared
    }
    'mark-started' {
        $p = Get-Content -LiteralPath (Join-Path $transaction 'update-state.json') -Raw | ConvertFrom-Json
        $p.ExecutionPossible = $true; Save-TodoGraphPluginUpdate $p 'Starting'
    }
    'restore' { $null = Restore-TodoGraphPluginUpdate -JournalPath (Join-Path $transaction 'update-state.json') -ConfirmDataCompatible }
}
