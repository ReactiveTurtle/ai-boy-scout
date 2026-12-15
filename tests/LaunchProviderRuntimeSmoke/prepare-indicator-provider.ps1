param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$original = [IO.Path]::GetFullPath('artifacts/quiescent-recovery-a7f29c/sm-provider-final')
$sourceManifest = 'C:/projects/service-management/.todograph/plugins/service-management-launch/plugin.json'
$sourceHash = (Get-FileHash $sourceManifest -Algorithm SHA256).Hash
$source = Get-Content $sourceManifest -Raw | ConvertFrom-Json
Assert-TodoGraphLaunchPresentation $source
$outputRoot = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $outputRoot
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
if ($outputRoot.StartsWith($installed,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path $outputRoot)) { throw 'Choose a new external output.' }
$manifest = Get-Content (Join-Path $original 'plugin.json') -Raw | ConvertFrom-Json
if ($manifest.id -cne 'service-management-launch' -or $manifest.version -cne '1.0.7' -or $manifest.api -or $manifest.runtimeMode -cne 'isolated-v1') { throw 'Unexpected clean original.' }
function Inventory([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -Recurse -Force | ForEach-Object {
        if (($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Link in package.' }
        if (-not $_.PSIsContainer) { [pscustomobject]@{Path=$_.FullName.Substring($Root.Length+1);Hash=(Get-FileHash $_.FullName -Algorithm SHA256).Hash} }
    } | Sort-Object Path)
}
$before = Inventory $original
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'service-management-launch'
Copy-Item -LiteralPath $original -Destination $target -Recurse
$manifest.version = '1.0.7.1'
$manifest | Add-Member -NotePropertyName launchPresentation -NotePropertyValue $source.launchPresentation
$manifest | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $target 'plugin.json') -Encoding utf8
Assert-TodoGraphLaunchPresentation $manifest
$after = Inventory $target
if ($before.Count -ne $after.Count) { throw 'Provider file inventory changed.' }
foreach ($file in $before) {
    $next = $after | Where-Object Path -ceq $file.Path
    if (-not $next -or ($file.Path -cne 'plugin.json' -and $file.Hash -cne $next.Hash)) { throw ('Executable/provider source changed: '+$file.Path) }
}
if (($before | ConvertTo-Json -Compress) -cne ((Inventory $original) | ConvertTo-Json -Compress) -or $sourceHash -cne (Get-FileHash $sourceManifest -Algorithm SHA256).Hash) { throw 'Preparation inputs changed.' }
[pscustomobject]@{Passed=$true;Original=$original;Package=$target;Version='1.0.7.1';ChangedFiles=@('plugin.json');BackendByteIdentical=$true;PendingSourceApiNotPublished=$true} | ConvertTo-Json | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host 'PASS provider metadata-only1.0.7.1; DLL/scripts unchanged; source1.0.8 API/worker excluded.'
