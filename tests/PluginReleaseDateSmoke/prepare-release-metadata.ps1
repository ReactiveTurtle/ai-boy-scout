param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$original = [IO.Path]::GetFullPath('artifacts/worktree-changed-files/prepared-inline-copy-8a3c91-r1/git-worktrees')
$outputRoot = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $original
Assert-TodoGraphPlainPluginPath $outputRoot
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
if ($outputRoot.StartsWith($installed,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path $outputRoot)) { throw 'Choose a new external output.' }
$sourceManifest = [IO.Path]::GetFullPath('src/Plugins/GitWorktrees/plugin.json')
$sourceHash = (Get-FileHash $sourceManifest -Algorithm SHA256).Hash
$old = Get-Content (Join-Path $original 'plugin.json') -Raw | ConvertFrom-Json
$next = Get-Content $sourceManifest -Raw | ConvertFrom-Json
if ($old.id -cne 'git-worktrees' -or $old.version -cne '2.3.7' -or $next.version -cne '2.3.8') { throw 'Unexpected source/original release.' }
Assert-TodoGraphReleaseMetadata $next
if (-not $next.releasedAt) { throw 'New release must declare its own date.' }
$date = $next.releasedAt
$old.PSObject.Properties.Remove('version'); $next.PSObject.Properties.Remove('version'); $next.PSObject.Properties.Remove('releasedAt')
if (($old | ConvertTo-Json -Compress -Depth 50) -cne ($next | ConvertTo-Json -Compress -Depth 50)) { throw 'Only version/releasedAt may change.' }
$files = @(Get-TodoGraphPluginFiles $original)
$originalHash = Get-TodoGraphPluginHash $original $files
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
$target = Join-Path $outputRoot 'git-worktrees'
Copy-Item -LiteralPath $original -Destination $target -Recurse
Copy-Item -LiteralPath $sourceManifest -Destination (Join-Path $target 'plugin.json')
foreach ($file in $files) {
    $relative = $file.Substring($original.Length+1)
    if ($relative -ceq 'plugin.json') { continue }
    if ((Get-FileHash $file -Algorithm SHA256).Hash -cne (Get-FileHash (Join-Path $target $relative) -Algorithm SHA256).Hash) { throw ('Executable/UI changed: '+$relative) }
}
if (@(Get-TodoGraphPluginFiles $target).Count -ne $files.Count -or
    (Get-TodoGraphPluginHash $original @(Get-TodoGraphPluginFiles $original)) -cne $originalHash -or
    (Get-FileHash $sourceManifest -Algorithm SHA256).Hash -cne $sourceHash) { throw 'Preparation inputs/inventory changed.' }
[pscustomobject]@{Passed=$true;Package=$target;Version='2.3.8';ReleasedAt=$date;Original=$original;ChangedFiles=@('plugin.json');UiAndBackendByteIdentical=$true} | ConvertTo-Json | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host 'PASS new2.3.8 release metadata; all UI/backend bytes unchanged. No legacy date backfill.'
