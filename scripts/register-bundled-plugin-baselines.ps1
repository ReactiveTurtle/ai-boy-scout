param(
    [Parameter(Mandatory=$true)][string]$OriginalPackagesPath,
    [ValidatePattern('^[a-zA-Z0-9_.:-]{1,160}$')][string]$SessionId = "bundled-baselines-$([Guid]::NewGuid().ToString('N'))"
)
$ErrorActionPreference = 'Stop'
$OriginalPackagesPath = [IO.Path]::GetFullPath($OriginalPackagesPath)
if ($OriginalPackagesPath.Contains('"') -or $OriginalPackagesPath.Contains("`r") -or $OriginalPackagesPath.Contains("`n")) { throw 'Invalid original packages path.' }
. (Join-Path $PSScriptRoot 'todograph-administrator.ps1')
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments @("-OriginalPackagesPath `"$OriginalPackagesPath`"", "-SessionId `"$SessionId`"")
if (-not $env:BOY_SCOUT_UPDATE_SESSION -or -not $env:BOY_SCOUT_VERIFY_SESSION) {
    if ($env:BOY_SCOUT_UPDATE_SESSION -or $env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_PLUGIN_UPDATE_SESSION) { throw 'Do not nest registration in another maintenance wrapper.' }
    $command = "& '$($PSCommandPath.Replace("'", "''"))' -OriginalPackagesPath '$($OriginalPackagesPath.Replace("'", "''"))' -SessionId '$SessionId'"
    & (Join-Path $PSScriptRoot 'invoke-update.ps1') -SessionId $SessionId -Command $command
    exit $LASTEXITCODE
}
if ($env:BOY_SCOUT_UPDATE_SESSION -cne $SessionId -or $env:BOY_SCOUT_VERIFY_SESSION -cne $SessionId) { throw 'Registration lock session mismatch.' }
. (Join-Path $PSScriptRoot 'todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot 'todograph-plugin-update.ps1')
. (Join-Path $PSScriptRoot 'todograph-plugin-baseline.ps1')
$repository = Split-Path -Parent $PSScriptRoot
foreach ($source in Get-ChildItem (Join-Path $repository 'src/Plugins/*/plugin.json')) {
    $id = ([IO.File]::ReadAllText($source.FullName) | ConvertFrom-Json).id
    $result = Register-TodoGraphBundledBaseline -PluginId $id -PackagePath (Join-Path $OriginalPackagesPath $id) `
        -InstalledDirectory (Join-Path $repository 'artifacts/todo-graph/plugins') -BaselineDirectory (Join-Path $repository 'artifacts/plugin-baselines')
    Write-Output "Registered existing global package $id $($result.version), original: $($result.package). Code/data/settings/disabled preserved."
}
