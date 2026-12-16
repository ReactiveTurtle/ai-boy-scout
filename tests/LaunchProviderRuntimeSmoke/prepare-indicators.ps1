param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1' }
. ./scripts/todograph-plugin-installation.ps1
$old=[IO.Path]::GetFullPath('artifacts/launch-compact-card/dots-contours-8a3c91-r1/application-launch')
$out=[IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $out
if (Test-Path $out) { throw 'Use an absent output directory.' }
$files=@(Get-TodoGraphPluginFiles $old)
$original=Get-TodoGraphPluginHash $old $files
$source='src/Plugins/Optional/ApplicationLaunch'
$manifest=Get-Content "$source/plugin.json" -Raw | ConvertFrom-Json
$prior=Get-Content "$old/plugin.json" -Raw | ConvertFrom-Json
if ($prior.version -ne '1.3.2' -or $manifest.version -ne '1.3.3') {throw 'Expected 1.3.2 -> 1.3.3'}
$prior.version=$manifest.version
if (($prior | ConvertTo-Json -Depth 20) -cne ($manifest | Select-Object * -ExcludeProperty releasedAt | ConvertTo-Json -Depth 20)) {throw 'Manifest contract changed'}
node scripts/build-plugin-ui.mjs "$out/build" --package $source
if ($LASTEXITCODE) {throw 'UI build failed'}
$target=Join-Path $out 'application-launch'
Copy-Item -LiteralPath $old -Destination $target -Recurse
Copy-Item "$source/plugin.json" "$target/plugin.json" -Force
Copy-Item "$out/build/application-launch/ui/main.js" "$target/ui/main.js" -Force
foreach($file in $files){
    $name=$file.Substring($old.Length+1).Replace('\','/')
    if ($name -notin 'plugin.json','ui/main.js' -and (Get-FileHash $file).Hash -ne (Get-FileHash (Join-Path $target $name)).Hash){throw $name}
}
$next=@(Get-TodoGraphPluginFiles $target)
if($next.Count -ne $files.Count){throw 'Unexpected package inventory'}
[ordered]@{Original=$old;PreviousHash=$original;Package=$target;Hash=(Get-TodoGraphPluginHash $target $next);Version=$manifest.version;BackendByteIdentical=$true} | ConvertTo-Json | Tee-Object -FilePath "$out/preparation.json"
