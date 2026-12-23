param(
    [Parameter(Mandatory=$true)][string]$Original,
    [Parameter(Mandatory=$true)][string]$Source,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$originalRoot=[IO.Path]::GetFullPath($Original)
$sourceRoot=[IO.Path]::GetFullPath($Source)
$outputRoot=[IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $originalRoot
Assert-TodoGraphPlainPluginPath $outputRoot
if (Test-Path $outputRoot) { throw 'Choose a fresh output.' }
$old=Get-Content (Join-Path $originalRoot 'plugin.json') -Raw | ConvertFrom-Json
$next=Get-Content (Join-Path $sourceRoot 'plugin.json') -Raw | ConvertFrom-Json
if ($old.id -cne 'service-management-launch' -or $next.id -cne $old.id -or $old.version -cne '2.0.1' -or $next.version -cne '2.0.2') { throw 'Unexpected release identity.' }
foreach($manifest in @($old,$next)) { $manifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('releasedAt') }
if (($old | ConvertTo-Json -Depth 60 -Compress) -cne ($next | ConvertTo-Json -Depth 60 -Compress)) { throw 'The package contract changed.' }
function Inputs {
    $files=@(Get-Item (Join-Path $sourceRoot 'plugin.json'),'scripts/build-plugin-ui.mjs','src/TodoGraph.WebApp/package-lock.json','src/TodoGraph.WebApp/src/app/tokens.scss') +
        @(Get-ChildItem (Join-Path $sourceRoot 'Web'),'src/Plugins/UI','src/ui' -File -Recurse)
    $result=@{}
    foreach($file in $files | Sort-Object FullName) { $result[$file.FullName]=(Get-FileHash $file.FullName).Hash }
    $result | ConvertTo-Json -Compress
}
$before=Inputs
$files=@(Get-TodoGraphPluginFiles $originalRoot)
$hash=Get-TodoGraphPluginHash $originalRoot $files
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target=Join-Path $outputRoot 'service-management-launch'
Copy-Item $originalRoot $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package $sourceRoot
if ($LASTEXITCODE) { throw 'UI build failed.' }
Copy-Item (Join-Path $sourceRoot 'plugin.json') (Join-Path $target 'plugin.json')
if ($before -cne (Inputs)) { throw 'Build inputs changed during preparation.' }
if ($hash -cne (Get-TodoGraphPluginHash $originalRoot @(Get-TodoGraphPluginFiles $originalRoot))) { throw 'Original changed.' }
$relative=@($files | ForEach-Object { $_.Substring($originalRoot.Length+1).Replace('\','/') })
$newRelative=@(Get-TodoGraphPluginFiles $target | ForEach-Object { $_.Substring($target.Length+1).Replace('\','/') })
if (($relative | ConvertTo-Json -Compress) -cne ($newRelative | ConvertTo-Json -Compress)) { throw 'Package inventory changed.' }
foreach($file in $relative) {
    if ($file -cnotin @('plugin.json','ui/main.js') -and (Get-FileHash (Join-Path $originalRoot $file)).Hash -cne (Get-FileHash (Join-Path $target $file)).Hash) { throw "Backend/non-UI file changed: $file" }
}
@{ PluginId='service-management-launch'; Version='2.0.2'; Original=$originalRoot; OriginalHash=$hash; Source=$sourceRoot;
    SourceBase='ed8809b77503b85abd4fb4aac48a9112d4dc1592'; Package=$target; BackendByteIdentical=$true; Inputs=($before | ConvertFrom-Json) } |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host "Prepared service-management-launch2.0.2, backend unchanged: $target"
