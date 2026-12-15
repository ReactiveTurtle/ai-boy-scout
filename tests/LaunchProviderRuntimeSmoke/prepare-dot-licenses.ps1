param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$original = [IO.Path]::GetFullPath('artifacts/launch-compact-card/dots-prepared-8a3c91-r1/application-launch')
$outputRoot = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $outputRoot
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
if ($outputRoot.StartsWith($installed,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path $outputRoot)) { throw 'Choose a new external output.' }
$old = Get-Content (Join-Path $original 'plugin.json') -Raw | ConvertFrom-Json
$next = Get-Content 'src/Plugins/Optional/ApplicationLaunch/plugin.json' -Raw | ConvertFrom-Json
if ($old.version -cne '1.3.0' -or $next.version -cne '1.3.1') { throw 'Unexpected versions.' }
$next.version = '1.3.0'
if (($old | ConvertTo-Json -Compress -Depth 20) -cne ($next | ConvertTo-Json -Compress -Depth 20)) { throw 'Only the version may change.' }
$next.version = '1.3.1'
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'application-launch'
Copy-Item -LiteralPath $original -Destination $target -Recurse
$next | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $target 'plugin.json') -Encoding utf8
$legalFiles = @()
$versions = @()
foreach ($name in @('dom','core','utils')) {
    $module = Join-Path 'src/TodoGraph.WebApp/node_modules/@floating-ui' $name
    $metadata = Get-Content (Join-Path $module 'package.json') -Raw | ConvertFrom-Json
    if ($metadata.license -cne 'MIT') { throw 'Unexpected Floating UI license.' }
    $versions += ('@floating-ui/'+$name+' '+$metadata.version)
    $source = Join-Path $module 'LICENSE'
    $relative = 'licenses/_floating-ui_'+$name+'-LICENSE'
    Copy-Item -LiteralPath $source -Destination (Join-Path $target $relative)
    if ((Get-FileHash $source -Algorithm SHA256).Hash -cne (Get-FileHash (Join-Path $target $relative) -Algorithm SHA256).Hash) { throw 'License copy mismatch.' }
    $legalFiles += $relative
}
Add-Content -LiteralPath (Join-Path $target 'THIRD-PARTY-NOTICES.md') -Encoding utf8 -Value ("`nNative popover positioning uses " + ($versions -join ', ') + " (Floating UI contributors), MIT. Full license texts are included in licenses/_floating-ui_*-LICENSE.")
$before = @(Get-ChildItem $original -File -Recurse)
foreach ($file in $before) {
    $relative = $file.FullName.Substring($original.Length+1)
    if ($relative -in @('plugin.json','THIRD-PARTY-NOTICES.md')) { continue }
    if ((Get-FileHash $file.FullName -Algorithm SHA256).Hash -cne (Get-FileHash (Join-Path $target $relative) -Algorithm SHA256).Hash) { throw ('Executable/UI changed: '+$relative) }
}
if (@(Get-ChildItem $target -File -Recurse).Count -ne $before.Count+3) { throw 'Unexpected package inventory change.' }
[pscustomobject]@{Passed=$true;Package=$target;Version='1.3.1';Original=$original;UiAndBackendByteIdentical=$true;AddedLicenseFiles=$legalFiles} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host 'PASS1.3.1 legal metadata only; bundled JS/backend byte-identical; MIT texts match locked dependencies.'
