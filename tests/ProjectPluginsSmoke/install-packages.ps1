param([Guid]$ProjectId, [string]$PackageDirectory, [string]$InstalledDirectory, [string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$stageRoot = Join-Path $Output 'installation-staging'
$source = Join-Path $Output 'external-project-package'
[IO.Directory]::CreateDirectory($source) | Out-Null
# Copy explicit children, preserving the fixture package's bytes.
foreach ($entry in Get-ChildItem -LiteralPath $PackageDirectory -Force) { Copy-Item -LiteralPath $entry.FullName -Destination $source -Recurse -Force }
$prepared = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $InstalledDirectory `
    -StageDirectory (Join-Path $stageRoot 'project') -ProjectId $ProjectId -ProjectName 'Owned project installation fixture'
if (Test-Path -LiteralPath $prepared.Destination) { throw 'Preparing a package must not install or execute it.' }
$before = Get-TodoGraphPluginHash $source @(Get-TodoGraphPluginFiles $source)
Install-TodoGraphPreparedPlugin $prepared
if ($before -ne (Get-TodoGraphPluginHash $source @(Get-TodoGraphPluginFiles $source))) { throw 'Installer changed project-owned sources.' }
$binding = Get-Content -LiteralPath (Join-Path $prepared.Destination '.todograph-installation.json') -Raw | ConvertFrom-Json
if ($binding.projectId -ne $ProjectId.ToString()) { throw 'Installed ownership not preserved.' }
function Refuses([scriptblock]$Action, [string]$Expected) {
    $rejected = $false
    try { & $Action } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw "Unexpected refusal: $($_.Exception.Message); expected $Expected" }
        $rejected = $true
    }
    if (-not $rejected) { throw 'Unsafe installation was accepted.' }
}
Refuses { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'duplicate') -ProjectId $ProjectId } 'already installed'
Refuses { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $source 'nested') -ProjectId $ProjectId } 'must not be inside'
[IO.File]::WriteAllText((Join-Path $source '.todograph-installation.json'), '{"projectId":null}')
Refuses { New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'forged') } 'cannot supply host installation'
[IO.File]::Delete((Join-Path $source '.todograph-installation.json'))
$globalSource = Join-Path $Output 'external-global-package'
[IO.Directory]::CreateDirectory($globalSource) | Out-Null
[IO.File]::WriteAllText((Join-Path $globalSource 'plugin.json'), '{"id":"global-proof","name":"Global installation proof","version":"1.0.0","apiVersion":1,"contributions":[]}')
Refuses { New-TodoGraphPluginInstallation -PackagePath $globalSource -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'empty-project') -ProjectId ([Guid]::Empty) } 'must not be empty'
$tampered = New-TodoGraphPluginInstallation -PackagePath $globalSource -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'tampered')
[IO.File]::WriteAllText((Join-Path $tampered.Directory '.todograph-installation.json'), '{"projectId":"00000000-0000-0000-0000-000000000001"}')
Refuses { Install-TodoGraphPreparedPlugin $tampered } 'metadata changed'
$junction = Join-Path $Output 'reparse-package'
New-Item -ItemType Junction -Path $junction -Target $globalSource | Out-Null
Refuses { New-TodoGraphPluginInstallation -PackagePath $junction -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'reparse') } 'Reparse points'
$global = New-TodoGraphPluginInstallation -PackagePath $globalSource -InstalledDirectory $InstalledDirectory -StageDirectory (Join-Path $stageRoot 'global')
Install-TodoGraphPreparedPlugin $global
if ($null -ne (Get-Content -LiteralPath (Join-Path $global.Destination '.todograph-installation.json') -Raw | ConvertFrom-Json).projectId) { throw 'Global installation incorrectly scoped.' }
Write-Host 'PASS explicit new package installation: global/project, snapshot, immutable source, duplicate/reserved metadata/nested-stage refusal.'
