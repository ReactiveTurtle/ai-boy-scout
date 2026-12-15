$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$root=Join-Path (Get-Location) ('artifacts/plugin-startup-cutover/' + [Guid]::NewGuid().ToString('N'))
$checks=[Collections.Generic.List[string]]::new()
function Check([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
function Refuses([string]$Label, [scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch { if ($_.Exception.Message -notmatch $Expected) { throw "Wrong refusal for ${Label}: $($_.Exception.Message)" }; $checks.Add($Label); return }
    throw "Accepted unsafe legacy path: $Label"
}
function Package([string]$Name, [string]$Version, [string]$Mode, [bool]$Backend=$true) {
    $path=Join-Path $root $Name; [IO.Directory]::CreateDirectory($path) | Out-Null
    $manifest=[ordered]@{ id='cutover-proof'; name='Owned cutover fixture'; version=$Version; apiVersion=1; contributions=@() }
    if ($Mode) { $manifest.runtimeMode=$Mode }
    if ($Backend) { $manifest.assembly='proof.dll'; [IO.File]::WriteAllText((Join-Path $path 'proof.dll'), 'Owned filesystem fixture only. Never executed.') }
    else { $manifest.contributions=@(@{slot='page';entry='main.js';element='cutover-proof'}); [IO.File]::WriteAllText((Join-Path $path 'main.js'), '// owned UI-only source') }
    [IO.File]::WriteAllText((Join-Path $path 'plugin.json'), ($manifest | ConvertTo-Json -Depth 8))
    return $path
}
foreach ($mode in @('startup','')) {
    $name=if ($mode) {'explicit-startup'} else {'default-startup'}
    $source=Package $name '1.0.0' $mode
    $prepared=New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory (Join-Path $root "$name-installed") -StageDirectory (Join-Path $root "$name-stage/package")
    Refuses "$name snapshot cannot install backend" { Install-TodoGraphPreparedPlugin $prepared } 'startup/root-DI installation is no longer supported'
    Check (-not [IO.Directory]::Exists($prepared.Destination)) 'Rejected startup backend was published.'
}
$ui=Package 'ui-only' '1.0.0' '' $false
$prepared=New-TodoGraphPluginInstallation -PackagePath $ui -InstalledDirectory (Join-Path $root 'ui-installed') -StageDirectory (Join-Path $root 'ui-stage/package')
[IO.Directory]::CreateDirectory((Join-Path $root 'ui-installed')) | Out-Null
Install-TodoGraphPreparedPlugin $prepared
Check ([IO.File]::Exists((Join-Path $prepared.Destination 'main.js'))) 'UI-only packages were removed by backend cutover.'
$checks.Add('UI-only default installation preserved')
$previous=Package 'isolated-original' '1.0.0' 'isolated-v1'
$next=Package 'isolated-compatible' '1.1.0' 'isolated-v1'
Refuses 'compatible backend cannot restart host' { Assert-TodoGraphUpdateRequiresHost $previous $next } 'requires update:todo-graph-plugin'
$manifest=[IO.File]::ReadAllText((Join-Path $next 'plugin.json')) | ConvertFrom-Json
$manifest | Add-Member -NotePropertyName dependencies -NotePropertyValue @()
$manifest | Add-Member -NotePropertyName exports -NotePropertyValue @()
[IO.File]::WriteAllText((Join-Path $next 'plugin.json'), ($manifest | ConvertTo-Json -Depth 8))
Refuses 'absent vs empty arrays are still compatible' { Assert-TodoGraphUpdateRequiresHost $previous $next } 'requires update:todo-graph-plugin'
$manifest.exports=@('assignment-guard'); [IO.File]::WriteAllText((Join-Path $next 'plugin.json'), ($manifest | ConvertTo-Json -Depth 8))
Assert-TodoGraphUpdateRequiresHost $previous $next
$checks.Add('root export contract change still requires explicit host path')
$catalog=[IO.File]::ReadAllText((Join-Path (Get-Location) 'src/Plugins/Host/PluginCatalog.cs'))
Check (-not $catalog.Contains('PluginLoader.CreateFromAssemblyFile') -and -not $catalog.Contains('plugin.Instance')) 'Root-DI loader/router still exists.'
Check (-not [IO.File]::Exists((Join-Path (Get-Location) 'scripts/workshop-smoke.cs'))) 'Replaced startup-only verifier remains.'
$checks.Add('removed root loader and old startup-only verifier source')
[IO.File]::WriteAllText((Join-Path $root 'result.json'), (@{ passed=$true; checks=@($checks); executablePackageCodeLoaded=$false; productionUnchanged=$true } | ConvertTo-Json -Depth 5))
Write-Output "PASS backend startup install/restart bypass refused; UI-only and explicit host-contract changes preserved: $root"
