param([Parameter(Mandatory = $true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1. Preparation is not installation.' }
$baseline = [IO.Path]::GetFullPath('artifacts/known-retry-release-8a3c91-r1')
$original = Join-Path $baseline 'git-worktrees'
$outputRoot = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $outputRoot) { throw 'Use a new absent output.' }
$inputs = Get-Content "$baseline/source-after.json" -Raw | ConvertFrom-Json
$allowed = @([IO.Path]::GetFullPath('src/Plugins/GitWorktrees/plugin.json'), [IO.Path]::GetFullPath('src/Plugins/GitWorktrees/Web/main.mjs'), [IO.Path]::GetFullPath('src/Plugins/GitWorktrees/Web/removal-queue.mjs'))
foreach ($input in $inputs) {
    if ((Get-FileHash -LiteralPath $input.Path).Hash -cne $input.Hash -and $allowed -cnotcontains $input.Path) { throw "Unrelated release input changed: $($input.Path)" }
}
$manifest = Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($manifest.version -cne '2.3.11' -or (Get-Content "$original/plugin.json" -Raw | ConvertFrom-Json).version -cne '2.3.10') { throw 'Release versions changed.' }
function Snapshot { @($inputs.Path | Sort-Object -Unique | ForEach-Object { [pscustomobject]@{ Path = $_; Hash = (Get-FileHash -LiteralPath $_).Hash } }) }
$before = Snapshot
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'git-worktrees'
Copy-Item -LiteralPath $original -Destination $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/GitWorktrees
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath 'src/Plugins/GitWorktrees/plugin.json' -Destination "$target/plugin.json" -Force
$after = Snapshot
if (($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'Release inputs changed during preparation.' }
$changed = @(Get-ChildItem -LiteralPath $original -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($original.Length + 1).Replace('\', '/')
    if ((Get-FileHash -LiteralPath $_.FullName).Hash -cne (Get-FileHash -LiteralPath (Join-Path $target $relative)).Hash) {
        if (@('plugin.json', 'ui/main.js') -cnotcontains $relative) { throw "Non-UI package file changed: $relative" }
        $relative
    }
})
$after | ConvertTo-Json | Set-Content -LiteralPath "$outputRoot/source-after.json" -Encoding UTF8
[pscustomobject]@{ Passed = $true; Original = $original; Package = $target; Version = $manifest.version; ReleasedAt = $manifest.releasedAt; ChangedFiles = $changed; BackendByteIdentical = $true } |
    ConvertTo-Json | Set-Content -LiteralPath "$outputRoot/preparation.json" -Encoding UTF8
Write-Host "Prepared UI-only2.3.11 on2.3.10 exact backend (not installed): $target"
