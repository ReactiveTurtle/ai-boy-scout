param([Parameter(Mandatory=$true)][string]$Output,
    [string]$Baseline='artifacts/worktree-incremental-2.3.14-8a3c91',
    [string]$Version='2.3.15', [switch]$UiOnly)
$ErrorActionPreference='Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1. Preparation does not install.' }
$root=(Get-Location).Path
$prior=[IO.Path]::GetFullPath($Baseline)
$original=Join-Path $prior 'git-worktrees'
$outputRoot=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $outputRoot) { throw 'Use a new absent output.' }
. ./scripts/todograph-plugin-installation.ps1
Assert-TodoGraphPlainPluginPath $original
Assert-TodoGraphPlainPluginPath $outputRoot
$originalHash=Get-TodoGraphPluginHash $original @(Get-TodoGraphPluginFiles $original)
$priorReceipt=Get-Content "$prior/preparation.json" -Raw | ConvertFrom-Json
if ($priorReceipt.Passed -ne $true -or $priorReceipt.Package -cne $original -or $originalHash -cne $priorReceipt.CandidateTreeSha256) { throw 'Selected original fingerprint changed.' }
$manifest=Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($manifest.version -cne $Version -or [Version]$Version -le [Version]$priorReceipt.Version) { throw 'Expected strictly newer selected release.' }
$approved=Get-Content "$prior/source-after.json" -Raw | ConvertFrom-Json -AsHashtable
$allowed=@('plugin.json','WorktreeCatalog.cs','WorktreesPlugin.cs','Web/catalog.mjs','Web/catalog-model.mjs','Web/catalog.scss','Web/main.mjs') | ForEach-Object { Join-Path $root "src/Plugins/GitWorktrees/$_" }
function Sha($path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
foreach ($path in $approved.Keys) {
    if ((Sha $path) -cne $approved[$path] -and $allowed -cnotcontains $path) { throw "Unrelated build input changed: $path" }
}
$backend=@(Get-ChildItem 'src/Plugins/GitWorktrees' -File -Filter '*.cs')
$newSource=Join-Path $root 'src/Plugins/GitWorktrees/WorktreeCatalog.Progress.cs'
foreach($file in $backend) { if (!$approved.ContainsKey($file.FullName) -and $file.FullName -cne $newSource) { throw "Unexpected new backend source: $($file.Name)" } }
$allPaths=@($approved.Keys)+@($newSource)
function Sources { $map=[ordered]@{};foreach($path in $allPaths | Sort-Object -Unique) { $map[$path]=Sha $path };$map }
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$before=Sources
$before | ConvertTo-Json | Set-Content "$outputRoot/source-before.json" -Encoding utf8
foreach($path in @($allowed)+$newSource) {
    $relative=$path.Substring($root.Length+1)
    $destination=Join-Path "$outputRoot/source" $relative
    New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
    Copy-Item -LiteralPath $path -Destination $destination
}
node scripts/build-plugin-ui.mjs "$outputRoot/ui-build" --package src/Plugins/GitWorktrees
if($LASTEXITCODE -ne 0) { throw 'UI build failed.' }
if (-not $UiOnly) {
$source=Join-Path $outputRoot 'backend-source'
New-Item -ItemType Directory -Path $source | Out-Null
foreach($file in $backend) { Copy-Item -LiteralPath $file.FullName -Destination $source }
$escaped=[Security.SecurityElement]::Escape($original)
@"
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>GitWorktrees.Plugin</AssemblyName></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /><Reference Include="ModuleContracts"><HintPath>$escaped/ModuleContracts.dll</HintPath></Reference><Reference Include="PluginSupport"><HintPath>$escaped/PluginSupport.dll</HintPath></Reference></ItemGroup></Project>
"@ | Set-Content "$source/GitWorktrees.Plugin.csproj" -Encoding utf8
dotnet publish "$source/GitWorktrees.Plugin.csproj" -c Release -o "$outputRoot/backend-build"
if($LASTEXITCODE -ne 0) { throw 'Backend build failed against original shared binaries.' }
} else {
    foreach($file in $backend) { if ((Sha $file.FullName) -cne $approved[$file.FullName]) { throw "UI-only release changed backend source: $($file.Name)" } }
}
$target=Join-Path $outputRoot 'git-worktrees'
Copy-Item -LiteralPath $original -Destination $target -Recurse
if (-not $UiOnly) { foreach($file in @('GitWorktrees.Plugin.dll','GitWorktrees.Plugin.pdb','GitWorktrees.Plugin.deps.json')) { Copy-Item "$outputRoot/backend-build/$file" "$target/$file" -Force } }
Copy-Item 'src/Plugins/GitWorktrees/plugin.json' "$target/plugin.json" -Force
Copy-Item "$outputRoot/ui-build/git-worktrees/ui/main.js" "$target/ui/main.js" -Force
$after=Sources
if(($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'Source changed during preparation.' }
$after | ConvertTo-Json | Set-Content "$outputRoot/source-after.json" -Encoding utf8
$allowedPackage=if($UiOnly) { @('plugin.json','ui/main.js') } else { @('plugin.json','ui/main.js','GitWorktrees.Plugin.dll','GitWorktrees.Plugin.pdb','GitWorktrees.Plugin.deps.json') }
$changed=@(Get-TodoGraphPluginFiles $original | ForEach-Object {
    $relative=$_.Substring($original.Length+1).Replace('\','/')
    if((Sha $_) -cne (Sha (Join-Path $target $relative))) {
        if($allowedPackage -cnotcontains $relative) { throw "Unrelated package file changed: $relative" };$relative
    }
})
if(@(Get-TodoGraphPluginFiles $original).Count -ne @(Get-TodoGraphPluginFiles $target).Count) { throw 'Unexpected package inventory.' }
if((Get-TodoGraphPluginHash $original @(Get-TodoGraphPluginFiles $original)) -cne $originalHash) { throw 'Original changed.' }
if (-not $UiOnly) {
    dotnet run --project tests/WorktreeCatalogSmoke/Incremental "-p:PluginPackagePath=$target"
    if($LASTEXITCODE -ne 0) { throw 'Prepared-binary fixture failed.' }
}
[ordered]@{Passed=$true;Published=$false;Original=$original;Package=$target;Version=$manifest.version;ReleasedAt=$manifest.releasedAt;ChangedFiles=$changed;SharedBinariesByteIdentical=$true;UiOnly=[bool]$UiOnly;OriginalTreeSha256=$originalHash;CandidateTreeSha256=(Get-TodoGraphPluginHash $target @(Get-TodoGraphPluginFiles $target));Test=$(if($UiOnly){'Not run: UI-only package, backend byte-identical; installed browser check follows publication'}else{'Incremental with prepared binary and original shared contracts'})} | ConvertTo-Json | Set-Content "$outputRoot/preparation.json" -Encoding utf8
Get-Content "$outputRoot/preparation.json" -Raw
