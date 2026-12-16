param([Parameter(Mandatory=$true)][string]$ToolchainRoot,[Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$target=[IO.Path]::GetFullPath($Output)
if ((Split-Path $target -Leaf) -cne 'wishes' -or (Test-Path -LiteralPath $target)) { throw 'Choose a new immutable package output ending in wishes.' }
dotnet publish (Join-Path $PSScriptRoot 'Wishes.Plugin.csproj') -c Release -o $target
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Push-Location $ToolchainRoot
try {
    node scripts/build-plugin-ui.mjs (Split-Path $target) --package $PSScriptRoot
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    Copy-Item src/Plugins/THIRD-PARTY-NOTICES.md (Join-Path $target 'THIRD-PARTY-NOTICES.md')
    [IO.Directory]::CreateDirectory((Join-Path $target 'licenses'))|Out-Null
    foreach($dependency in @('lit','lit-element','lit-html','@lit/reactive-element')) {
        $directory=Join-Path 'src/TodoGraph.WebApp/node_modules' $dependency
        foreach($file in Get-ChildItem -LiteralPath $directory -File|Where-Object {$_.Name -match '^(LICENSE|LICENCE|COPYING)'}) {
            Copy-Item $file.FullName (Join-Path $target ('licenses/'+($dependency -replace '[/@]','_')+'-'+$file.Name))
        }
    }
} finally { Pop-Location }
$version=(Get-Content (Join-Path $PSScriptRoot 'plugin.json') -Raw|ConvertFrom-Json).version
Write-Host ('Prepared wishes'+$version+' only, not installed: '+$target)
