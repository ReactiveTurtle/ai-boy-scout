param(
    [Parameter(Mandatory=$true)][string]$Original,
    [Parameter(Mandatory=$true)][string]$SourceCommit,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$originalRoot = [IO.Path]::GetFullPath($Original)
$outputRoot = [IO.Path]::GetFullPath($Output)
Assert-TodoGraphPlainPluginPath $originalRoot
Assert-TodoGraphPlainPluginPath $outputRoot
if (Test-Path -LiteralPath $outputRoot) { throw 'Choose a fresh output.' }
$old = Get-Content (Join-Path $originalRoot 'plugin.json') -Raw | ConvertFrom-Json
$next = Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($old.id -cne 'git-worktrees' -or $old.version -cne '2.3.17' -or $next.version -cne '2.3.18') { throw 'Unexpected release identity.' }
foreach ($manifest in @($old,$next)) { $manifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('releasedAt') }
if (($old | ConvertTo-Json -Depth 50 -Compress) -cne ($next | ConvertTo-Json -Depth 50 -Compress)) { throw 'The package contract changed.' }
function Inputs {
    $files = @(Get-Item 'src/Plugins/GitWorktrees/plugin.json','scripts/build-plugin-ui.mjs','src/TodoGraph.WebApp/package-lock.json','src/TodoGraph.WebApp/src/app/tokens.scss') +
        @(Get-ChildItem 'src/Plugins/GitWorktrees/Web','src/Plugins/UI','src/ui' -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj|node_modules)[\\/]')
    $result = @{}
    foreach ($file in $files) {
        $relative = $file.FullName.Substring((Get-Location).Path.Length + 1).Replace('\','/')
        $text = [IO.File]::ReadAllText($file.FullName).Replace("`r`n","`n")
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $result[$relative] = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text)))).Replace('-','') } finally { $sha.Dispose() }
    }
    $result
}
$before = Inputs
$commit = git rev-parse --verify "$SourceCommit^{commit}"
if ($LASTEXITCODE -ne 0) { throw 'The verified source commit is unavailable.' }
$allowed = @('src/Plugins/GitWorktrees/plugin.json','src/Plugins/GitWorktrees/Web/catalog.mjs','src/Plugins/GitWorktrees/Web/catalog.scss',
    'src/Plugins/UI/contributions.mjs','src/Plugins/UI/contribution-slot.mjs','src/Plugins/UI/contribution-status.mjs','src/Plugins/UI/contribution-boundary.mjs')
foreach ($key in $before.Keys) {
    if ($key -cin $allowed) { continue }
    $expected = git rev-parse "${commit}:$key"
    if ($LASTEXITCODE -ne 0) { throw "Unexpected UI input: $key" }
    $actual = git hash-object -- $key
    if ($LASTEXITCODE -ne 0 -or $actual -cne $expected) { throw "Unrelated UI build input changed: $key" }
}
$originalFiles = @(Get-TodoGraphPluginFiles $originalRoot)
$originalHash = Get-TodoGraphPluginHash $originalRoot $originalFiles
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'git-worktrees'
Copy-Item -LiteralPath $originalRoot -Destination $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/GitWorktrees
if ($LASTEXITCODE -ne 0) { throw 'UI build failed.' }
Copy-Item 'src/Plugins/GitWorktrees/plugin.json' (Join-Path $target 'plugin.json')
$after = Inputs
if (($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'Inputs changed while building.' }
if ((Get-TodoGraphPluginHash $originalRoot @(Get-TodoGraphPluginFiles $originalRoot)) -cne $originalHash) { throw 'Original changed.' }
$nextFiles = @(Get-TodoGraphPluginFiles $target)
$originalRelative = @($originalFiles | ForEach-Object { $_.Substring($originalRoot.Length + 1).Replace('\','/') })
$nextRelative = @($nextFiles | ForEach-Object { $_.Substring($target.Length + 1).Replace('\','/') })
if (($originalRelative | ConvertTo-Json -Compress) -cne ($nextRelative | ConvertTo-Json -Compress)) { throw 'Package inventory changed.' }
$changed = @()
foreach ($file in $originalRelative) {
    if ((Get-FileHash (Join-Path $originalRoot $file)).Hash -cne (Get-FileHash (Join-Path $target $file)).Hash) {
        if ($file.Replace('\','/') -cnotin @('plugin.json','ui/main.js')) { throw "Backend/non-UI file changed: $file" }
        $changed += $file
    }
}
@{ Version='2.3.18'; Original=$originalRoot; SourceCommit=$commit; Package=$target; Changed=$changed; BackendByteIdentical=$true; Inputs=$before } |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host "Prepared git-worktrees2.3.18; backend unchanged. $target"
