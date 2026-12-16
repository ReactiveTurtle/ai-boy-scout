param([Parameter(Mandatory=$true)][string]$Cases, [string]$OwnerPackage)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. ./scripts/todograph-plugin-installation.ps1
foreach ($file in Get-ChildItem -LiteralPath $Cases -Filter '*.json') {
    $valid = $file.Name -ceq 'valid.json'
    $failed = $false
    try {
        $json = [IO.File]::ReadAllText($file.FullName); $manifest = $json | ConvertFrom-Json
        # Equivalent complete data-only entry points, no DLL execution/installation.
        Assert-TodoGraphPluginPublicApi $json $manifest
        foreach ($name in $manifest.PSObject.Properties.Name) { if ($name -ieq 'launchCommands' -and $name -cne 'launchCommands') { throw 'Use exact launchCommands spelling.' } }
        Assert-TodoGraphLaunchPresentation $manifest
        Assert-TodoGraphLaunchCommands $manifest
    } catch { $failed = $true; if ($valid) { throw } }
    if ($failed -eq $valid) { throw ('Installer metadata parity failed: ' + $file.Name) }
}
Write-Host 'PASS command-only installer metadata parity; no package code executed.'
if ($OwnerPackage) {
    $root = Join-Path (Split-Path $Cases -Parent) ('installer-' + [Guid]::NewGuid().ToString('N'))
    $source = Join-Path $root 'source'; New-Item -ItemType Directory -Path $source -Force | Out-Null
    Get-ChildItem -LiteralPath $OwnerPackage -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $source }
    $valid = [IO.File]::ReadAllText((Join-Path $Cases 'valid.json')); [IO.File]::WriteAllText((Join-Path $source 'plugin.json'), $valid)
    $prepared = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory (Join-Path $root 'not-installed') -StageDirectory (Join-Path $root 'prepared') -ProjectId ([Guid]::NewGuid()) -ProjectName 'Own command-only preparation'
    if (!$prepared -or (Test-Path -LiteralPath $prepared.Destination)) { throw 'Metadata fixture unexpectedly installed package code.' }
    $next = Join-Path $root 'next'; New-Item -ItemType Directory -Path $next | Out-Null
    $changed = $valid | ConvertFrom-Json; $changed.version = '1.1.0'; $changed.launchCommands.resultContract = 'fixture-control-v2'
    [IO.File]::WriteAllText((Join-Path $next 'plugin.json'), ($changed | ConvertTo-Json -Depth 24))
    Assert-TodoGraphUpdateRequiresHost -PreviousDirectory $source -NextDirectory $next
    Write-Host 'PASS actual command-only installation preparation and contract-change host path; package was NOT installed.'
}
