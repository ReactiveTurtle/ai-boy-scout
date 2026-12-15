param(
    [Parameter(Mandatory=$true)][string]$PreviousPackagePath,
    [Parameter(Mandatory=$true)][string]$UiPackagePath,
    [Parameter(Mandatory=$true)][string]$Output,
    [ValidateSet('git-worktrees','application-launch')][string]$PluginId = 'git-worktrees',
    [string]$UiManifestPath,
    [string]$ExpectedVersion = '2.0.7.2',
    [string]$ExpectedUiVersion = '2.0.9',
    [string]$Version = '2.0.10',
    [string[]]$RequiredUiMarkers
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1. Preparation does not install code.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $root 'scripts/todograph-plugin-installation.ps1')
$previous = [IO.Path]::GetFullPath($PreviousPackagePath)
$ui = [IO.Path]::GetFullPath($UiPackagePath)
$outputPath = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $previous
Assert-TodoGraphPlainPluginPath $ui
Assert-TodoGraphPlainPluginPath $outputPath
if (-not $UiManifestPath) { $UiManifestPath = Join-Path $ui 'plugin.json' }
Assert-TodoGraphPlainPluginPath ([IO.Path]::GetFullPath($UiManifestPath))
if (Test-Path -LiteralPath $outputPath) { throw 'Use a new absent release output; never overwrite a prepared or installed package.' }
$old = [IO.File]::ReadAllText((Join-Path $previous 'plugin.json')) | ConvertFrom-Json
$uiManifest = [IO.File]::ReadAllText([IO.Path]::GetFullPath($UiManifestPath)) | ConvertFrom-Json
if ($old.id -cne $PluginId -or $uiManifest.id -cne $old.id -or $old.version -cne $ExpectedVersion -or $uiManifest.version -cne $ExpectedUiVersion) { throw 'Exact approved original/UI package identity was not confirmed.' }
if ([Version]$Version -le [Version]$ExpectedVersion -or [Version]$Version -le [Version]$ExpectedUiVersion) { throw 'The combined UI-only release needs its own newer version.' }
foreach ($name in @('runtimeMode','apiVersion','assembly','dependencies','exports','contributions')) {
    $a = $old.$name | ConvertTo-Json -Compress -Depth 30
    $b = $uiManifest.$name | ConvertTo-Json -Compress -Depth 30
    if ($a -cne $b) { throw "UI release changes the scoped package contract: $name" }
}
if ($old.runtimeMode -cne 'isolated-v1') { throw 'Only the approved existing isolated-v1 package is supported.' }
$files = @(Get-TodoGraphPluginFiles $previous)
$previousHash = Get-TodoGraphPluginHash $previous $files
$uiPath = Join-Path $ui 'ui/main.js'
$uiHash = (Get-FileHash -LiteralPath $uiPath -Algorithm SHA256).Hash
$bundle = [IO.File]::ReadAllText($uiPath)
$markers = if ($RequiredUiMarkers) { $RequiredUiMarkers } elseif ($PluginId -eq 'git-worktrees') { @('row-information','information-values','open-action','pin-action','repository.row-tags','repository.row-details') } else { @('path-unavailable','component-status','folder_off') }
foreach ($marker in $markers) {
    if (-not $bundle.Contains($marker)) { throw "The approved UI marker is missing: $marker" }
}
[IO.Directory]::CreateDirectory($outputPath) | Out-Null
$target = Join-Path $outputPath $old.id
[IO.Directory]::CreateDirectory($target) | Out-Null
foreach ($file in $files) {
    $relative = $file.Substring($previous.TrimEnd('\','/').Length + 1)
    $destination = Join-Path $target $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
    [IO.File]::Copy($file,$destination,$false)
}
[IO.File]::Copy($uiPath,(Join-Path $target 'ui/main.js'),$true)
$old.version = $Version
$json = $old | ConvertTo-Json -Depth 30
Assert-TodoGraphPluginContributions $old
Assert-TodoGraphPluginPublicApi $json $old
[IO.File]::WriteAllText((Join-Path $target 'plugin.json'),$json,[Text.UTF8Encoding]::new($false))
$unchanged = @()
foreach ($file in $files) {
    $relative = $file.Substring($previous.TrimEnd('\','/').Length + 1).Replace('\','/')
    if ($relative -in @('plugin.json','ui/main.js')) { continue }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ((Get-FileHash -LiteralPath (Join-Path $target $relative) -Algorithm SHA256).Hash -cne $hash) { throw "A backend/package file changed: $relative" }
    $unchanged += [ordered]@{ path=$relative; sha256=$hash }
}
if (@(Get-TodoGraphPluginFiles $target).Count -ne $files.Count) { throw 'Unexpected release file inventory.' }
if ((Get-FileHash -LiteralPath (Join-Path $target 'ui/main.js') -Algorithm SHA256).Hash -cne $uiHash) { throw 'UI bytes changed during preparation.' }
if ((Get-TodoGraphPluginHash $previous @(Get-TodoGraphPluginFiles $previous)) -cne $previousHash) { throw 'The original package changed during preparation.' }
$receipt = [ordered]@{ sessionId=$env:BOY_SCOUT_VERIFY_SESSION; preparedAt=[DateTimeOffset]::UtcNow.ToString('o'); pluginId=$PluginId; version=$Version; previousVersion=$ExpectedVersion; uiVersion=$ExpectedUiVersion; uiManifestPath=[IO.Path]::GetFullPath($UiManifestPath); previousPackage=$previous; uiPackage=$ui; target=$target; previousHash=$previousHash; packageHash=(Get-TodoGraphPluginHash $target @(Get-TodoGraphPluginFiles $target)); uiSha256=$uiHash; unchangedBackendAndOtherFiles=$unchanged; changedFiles=@('plugin.json','ui/main.js'); installed=$false; browserVerified=$false }
[IO.File]::WriteAllText((Join-Path $outputPath 'release-preparation.json'),($receipt | ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))
Write-Output "PASS prepared $PluginId ${Version}: exact backend/package files from $ExpectedVersion; exact UI from $ExpectedUiVersion. NOT installed: $target"
