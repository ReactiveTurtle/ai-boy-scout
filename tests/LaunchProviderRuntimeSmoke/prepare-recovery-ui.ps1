param([Parameter(Mandatory=$true)][string]$Original, [Parameter(Mandatory=$true)][string]$Output,
    [string]$OldVersion='1.3.4', [string]$NewVersion='1.3.5')
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$originalRoot=[IO.Path]::GetFullPath($Original); $outputRoot=[IO.Path]::GetFullPath($Output)
$installed=[IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
foreach($path in @($originalRoot,$outputRoot)) {
    Assert-TodoGraphPlainPluginPath $path
    if($path -eq $installed -or $path.StartsWith($installed+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Installed files are not original/package preparation inputs.' }
}
if(Test-Path -LiteralPath $outputRoot) { throw 'Choose a new immutable package output.' }
$old=Get-Content (Join-Path $originalRoot 'plugin.json') -Raw | ConvertFrom-Json
$next=Get-Content 'src/Plugins/Optional/ApplicationLaunch/plugin.json' -Raw | ConvertFrom-Json
if($old.id -cne 'application-launch' -or $old.version -cne $OldVersion -or $next.version -cne $NewVersion -or [version]$NewVersion -le [version]$OldVersion) { throw 'Unexpected original/new recovery UI package.' }
foreach($manifest in @($old,$next)) { $manifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('releasedAt') }
if(($old|ConvertTo-Json -Depth 50 -Compress) -cne ($next|ConvertTo-Json -Depth 50 -Compress)) { throw 'Recovery UI may not change managed exports/dependencies/slots or other package metadata.' }
function Inventory([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -Recurse -Force | ForEach-Object {
        if(($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Reparse package path.' }
        if(!$_.PSIsContainer) { [pscustomobject]@{Path=$_.FullName.Substring($Root.Length+1).Replace('\','/');Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} }
    } | Sort-Object Path)
}
function Inputs {
    @(@(Get-ChildItem src/Plugins/Optional/ApplicationLaunch/Web,src/Plugins/UI -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj|node_modules)[\\/]';
        Get-Item src/Plugins/Optional/ApplicationLaunch/plugin.json,src/TodoGraph.WebApp/package-lock.json,src/TodoGraph.WebApp/src/app/tokens.scss,src/ui/_typography.scss,scripts/build-plugin-ui.mjs) |
        Sort-Object FullName -Unique | ForEach-Object { [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} })
}
$before=Inputs; $originalFiles=Inventory $originalRoot
if(!($originalFiles|Where-Object Path -CEQ 'ApplicationLaunch.Plugin.dll')) { throw 'Clean original managed engine is missing.' }
[IO.Directory]::CreateDirectory($outputRoot)|Out-Null
$target=Join-Path $outputRoot 'application-launch'
Copy-Item -LiteralPath $originalRoot -Destination $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/Optional/ApplicationLaunch
if($LASTEXITCODE) { throw 'UI build failed; package not approved.' }
Copy-Item src/Plugins/Optional/ApplicationLaunch/plugin.json (Join-Path $target 'plugin.json')
if(($before|ConvertTo-Json -Depth 5 -Compress) -cne ((Inputs)|ConvertTo-Json -Depth 5 -Compress)) { throw 'UI build inputs changed during preparation.' }
if(($originalFiles|ConvertTo-Json -Compress) -cne ((Inventory $originalRoot)|ConvertTo-Json -Compress)) { throw 'Clean original changed during preparation.' }
$files=Inventory $target; $hashes=@{}; foreach($file in $files){$hashes[$file.Path]=$file.Hash}
if($files.Count -ne $originalFiles.Count) { throw 'Managed inventory changed.' }
$changed=@()
foreach($file in $originalFiles) {
    if(!$hashes.ContainsKey($file.Path)) { throw 'Original managed file disappeared.' }
    if($hashes[$file.Path] -ceq $file.Hash){continue}
    if($file.Path -cnotin @('plugin.json','ui/main.js')){throw ('Non-UI file changed: '+$file.Path)}
    $changed+=$file.Path
}
$before|ConvertTo-Json -Depth 5|Set-Content (Join-Path $outputRoot 'source-inputs.json') -Encoding utf8
[pscustomobject]@{passed=$true;package=$target;original=$originalRoot;version=$NewVersion;changedFiles=$changed;backendAndLicensesByteIdentical=$true;installed=$false} |
    ConvertTo-Json -Depth 5|Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host "PASS prepared recovery UI$NewVersion with unchanged original backend/licenses/contracts; not installed: $target"
