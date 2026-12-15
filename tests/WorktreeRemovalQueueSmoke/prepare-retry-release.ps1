param([Parameter(Mandatory = $true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1. Preparation does not install.' }
$original = [IO.Path]::GetFullPath('artifacts/pinned-ui-64c9ab/prepared-r1/git-worktrees')
$outputRoot = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $outputRoot) { throw 'Use a new absent output.' }
$manifest = Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($manifest.version -cne '2.3.10' -or (Get-Content "$original/plugin.json" -Raw | ConvertFrom-Json).version -cne '2.3.9') { throw 'Release baseline changed.' }
$allowedUi = @('src/Plugins/GitWorktrees/plugin.json', 'src/Plugins/GitWorktrees/Web/catalog.mjs', 'src/Plugins/GitWorktrees/Web/catalog.scss', 'src/Plugins/GitWorktrees/Web/main.mjs', 'src/Plugins/GitWorktrees/Web/removal-queue.mjs')
$inputs = Get-Content 'artifacts/pinned-ui-64c9ab/prepared-r1/source-after.json' -Raw | ConvertFrom-Json
foreach ($input in $inputs) {
    $relative = $input.Path.Replace(([IO.Path]::GetFullPath('.')).TrimEnd('\') + '\', '').Replace('\', '/')
    if ((Get-FileHash -LiteralPath $input.Path).Hash -cne $input.Hash -and $allowedUi -cnotcontains $relative) { throw "Unrelated UI build input changed: $relative" }
}
$backend = @(Get-ChildItem 'src/Plugins/GitWorktrees' -File -Filter '*.cs')
$allPaths = @($inputs.Path) + @($backend.FullName)
function Snapshot { @($allPaths | Sort-Object -Unique | ForEach-Object { [pscustomobject]@{ Path = $_; Hash = (Get-FileHash -LiteralPath $_).Hash } }) }
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$before = Snapshot; $before | ConvertTo-Json | Set-Content -LiteralPath "$outputRoot/source-before.json" -Encoding UTF8
dotnet run --project tests/WorktreeRemovalQueueSmoke -- --retry-source-baseline "$original/GitWorktrees.Plugin.pdb"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/GitWorktrees
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$source = Join-Path $outputRoot 'backend-source'
New-Item -ItemType Directory -Path $source | Out-Null
foreach ($file in $backend) { Copy-Item -LiteralPath $file.FullName -Destination $source }
# Compile against the clean installed contract/support baseline, not unpublished
# shared-library work from another iteration. The package keeps those exact bytes.
$escaped = [Security.SecurityElement]::Escape($original)
@"
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>GitWorktrees.Plugin</AssemblyName></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /><Reference Include="ModuleContracts"><HintPath>$escaped/ModuleContracts.dll</HintPath></Reference><Reference Include="PluginSupport"><HintPath>$escaped/PluginSupport.dll</HintPath></Reference></ItemGroup></Project>
"@ | Set-Content -LiteralPath "$source/GitWorktrees.Plugin.csproj" -Encoding UTF8
$target = Join-Path $outputRoot 'git-worktrees'
dotnet publish "$source/GitWorktrees.Plugin.csproj" -c Release -o $target
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($name in @('ModuleContracts.dll', 'ModuleContracts.pdb', 'PluginSupport.dll', 'PluginSupport.pdb', 'THIRD-PARTY-NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $original $name) -Destination $target -Force
}
Copy-Item -LiteralPath (Join-Path $original 'licenses') -Destination $target -Recurse
Copy-Item -LiteralPath 'src/Plugins/GitWorktrees/plugin.json' -Destination "$target/plugin.json" -Force
$after = Snapshot
if (($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'Source changed during release preparation.' }
$after | ConvertTo-Json | Set-Content -LiteralPath "$outputRoot/source-after.json" -Encoding UTF8
$allowedPackage = @('plugin.json', 'ui/main.js', 'GitWorktrees.Plugin.dll', 'GitWorktrees.Plugin.pdb', 'GitWorktrees.Plugin.deps.json')
$changed = @(Get-ChildItem -LiteralPath $original -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($original.Length + 1).Replace('\', '/')
    $next = Join-Path $target $relative
    if (-not (Test-Path -LiteralPath $next)) { throw "Missing original package file: $relative" }
    if ((Get-FileHash -LiteralPath $_.FullName).Hash -cne (Get-FileHash -LiteralPath $next).Hash) {
        if ($allowedPackage -cnotcontains $relative) { throw "Unrelated package file changed: $relative" }
        $relative
    }
})
[pscustomobject]@{ Passed = $true; Original = $original; Package = $target; Version = $manifest.version; ReleasedAt = $manifest.releasedAt; ChangedFiles = $changed; SharedBinariesByteIdentical = $true } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$outputRoot/preparation.json" -Encoding UTF8
Write-Host "Prepared git-worktrees 2.3.10 against clean 2.3.9 shared binaries: $target (not installed)."
