param(
    [Parameter(Mandatory=$true)][string]$PreviousPackagePath,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$ExpectedPreviousVersion = '2.3.15',
    [string]$ExpectedVersion = '2.3.16'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$previous = [IO.Path]::GetFullPath($PreviousPackagePath)
$outputPath = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $previous
Assert-TodoGraphPlainPluginPath $outputPath
if (Test-Path -LiteralPath $outputPath) { throw 'Use a new absent output.' }
$manifestPath = 'src/Plugins/GitWorktrees/plugin.json'
$old = [IO.File]::ReadAllText((Join-Path $previous 'plugin.json')) | ConvertFrom-Json
$next = [IO.File]::ReadAllText([IO.Path]::GetFullPath($manifestPath)) | ConvertFrom-Json
if ($old.id -cne 'git-worktrees' -or $next.id -cne 'git-worktrees' -or $old.version -cne $ExpectedPreviousVersion -or $next.version -cne $ExpectedVersion -or [Version]$next.version -le [Version]$old.version) { throw 'Unexpected release identity.' }
$old.version = $next.version
$old.releasedAt = $next.releasedAt
if (($old | ConvertTo-Json -Depth 60 -Compress) -cne ($next | ConvertTo-Json -Depth 60 -Compress)) { throw 'UI-only release must preserve the complete existing manifest contract.' }
$files = @(Get-TodoGraphPluginFiles $previous)
$originalHash = Get-TodoGraphPluginHash $previous $files
node scripts/build-plugin-ui.mjs (Join-Path $outputPath 'ui-build') --package src/Plugins/GitWorktrees
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$target = Join-Path $outputPath 'git-worktrees'
$unchanged = @()
foreach ($file in $files) {
    $relative = $file.Substring($previous.TrimEnd('\','/').Length + 1)
    $destination = Join-Path $target $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
    [IO.File]::Copy($file,$destination,$false)
}
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $target 'plugin.json')
Copy-Item -LiteralPath (Join-Path $outputPath 'ui-build/git-worktrees/ui/main.js') -Destination (Join-Path $target 'ui/main.js')
foreach ($file in $files) {
    $relative = $file.Substring($previous.TrimEnd('\','/').Length + 1).Replace('\','/')
    if ($relative -in @('plugin.json','ui/main.js')) { continue }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ((Get-FileHash -LiteralPath (Join-Path $target $relative) -Algorithm SHA256).Hash -cne $hash) { throw "Backend/package changed: $relative" }
    $unchanged += @{path=$relative;sha256=$hash}
}
if ((Get-TodoGraphPluginHash $previous @(Get-TodoGraphPluginFiles $previous)) -cne $originalHash) { throw 'Original changed.' }
Assert-TodoGraphPluginContributions $next
Assert-TodoGraphPluginPublicApi ([IO.File]::ReadAllText([IO.Path]::GetFullPath($manifestPath))) $next
$receipt = @{previousPackage=$previous;target=$target;version=$next.version;previousHash=$originalHash;packageHash=(Get-TodoGraphPluginHash $target @(Get-TodoGraphPluginFiles $target));unchanged=$unchanged;installed=$false}
[IO.File]::WriteAllText((Join-Path $outputPath 'preparation.json'),($receipt | ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))
Write-Output "Prepared UI-only $($next.id) $($next.version); original backend unchanged. Not installed: $target"
