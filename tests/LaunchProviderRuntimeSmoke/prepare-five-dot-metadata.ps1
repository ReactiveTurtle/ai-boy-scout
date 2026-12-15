param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$original = [IO.Path]::GetFullPath('artifacts/launch-compact-card/dots-provider-8a3c91-r1/service-management-launch')
$root = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $original
Assert-TodoGraphPlainPluginPath $root
if ((Test-Path -LiteralPath $root) -or $root.StartsWith([IO.Path]::GetFullPath('artifacts/todo-graph'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Use a new external output.' }
$files = @(Get-TodoGraphPluginFiles $original)
$fingerprint = Get-TodoGraphPluginHash $original $files
$manifest = [IO.File]::ReadAllText((Join-Path $original 'plugin.json')) | ConvertFrom-Json
if ($manifest.id -cne 'service-management-launch' -or $manifest.version -cne '1.0.7.1' -or $manifest.dependencies.Count -ne 1 -or $manifest.dependencies[0] -cne 'application-launch') { throw 'Unexpected immutable original.' }
$nginx = @($manifest.launchPresentation | Where-Object component -CEQ 'nginx')
if ($manifest.launchPresentation.Count -ne 5 -or $nginx.Count -ne 1 -or $nginx[0].infrastructure -ne $true) { throw 'Unexpected original presentation.' }
$manifest.version = '1.0.7.2'
$manifest | Add-Member -NotePropertyName releasedAt -NotePropertyValue '2026-12-14T12:09:02Z'
$nginx[0].PSObject.Properties.Remove('infrastructure')
Assert-TodoGraphLaunchPresentation $manifest
Assert-TodoGraphReleaseMetadata $manifest
$target = Join-Path $root 'service-management-launch'
New-Item -ItemType Directory -Path $root | Out-Null
Copy-Item -LiteralPath $original -Destination $target -Recurse
$manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $target 'plugin.json') -Encoding utf8
Assert-TodoGraphPreparedBackendLifecycle $target
foreach ($file in $files) {
    $relative = $file.Substring($original.Length+1)
    if ($relative -ceq 'plugin.json') { continue }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath (Join-Path $target $relative) -Algorithm SHA256).Hash) { throw ('Executable/script changed: '+$relative) }
}
if (@(Get-TodoGraphPluginFiles $target).Count -ne $files.Count -or $fingerprint -cne (Get-TodoGraphPluginHash $original @(Get-TodoGraphPluginFiles $original))) { throw 'Original or package inventory changed.' }
[pscustomobject]@{passed=$true;version='1.0.7.2';package=$target;original=$original;backendAndScriptsByteIdentical=$true;fiveIndicators=$true;standaloneMigrationInstalled=$false} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding utf8
Write-Host 'PASS five-dot provider metadata only: backend/scripts/dependencies/exports unchanged. No SM commands.'
