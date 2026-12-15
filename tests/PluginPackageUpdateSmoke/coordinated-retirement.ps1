param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-retirement.ps1')
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Use a new own fixture output.' }
New-Item -ItemType Directory -Path $root | Out-Null
$savedMode = $env:BOY_SCOUT_UPDATE_MODE
$env:BOY_SCOUT_UPDATE_MODE = 'Exclusive' # Own filesystem model, never a production admission.
$script:MoveCount = 0; $script:FailMove = 0
function Move-TodoGraphPluginDirectory([string]$From,[string]$To) {
    $script:MoveCount++
    if ($script:MoveCount -eq $script:FailMove) { throw 'Owned injected move failure.' }
    [IO.Directory]::Move($From,$To)
}
function Check([bool]$Value,[string]$Message) { if (-not $Value) { throw $Message } }
function Refused([scriptblock]$Action) { $accepted=$true; try { & $Action } catch { $accepted=$false }; if ($accepted) { throw 'Expected refusal did not occur.' } }
function Package([string]$Path,[string]$Id,[string]$Version,[string[]]$Exports,[string[]]$Dependencies) {
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $Path 'fixture.dll'), 'Own nonexecutable filesystem fixture '+$Id+' '+$Version)
    [ordered]@{id=$Id;name='Own filesystem fixture';version=$Version;apiVersion=1;runtimeMode='isolated-v1';assembly='fixture.dll';exports=$Exports;dependencies=$Dependencies;contributions=@()} |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Path 'plugin.json') -Encoding utf8
}
function Fixture([string]$Name,[switch]$Dependent) {
    $case = Join-Path $root $Name; $installed = Join-Path $case 'installed'
    New-Item -ItemType Directory -Path $installed -Force | Out-Null
    $engine = Join-Path $case 'original-engine'; $provider = Join-Path $case 'original-provider'; $next = Join-Path $case 'next-provider'
    Package $engine 'retired-proof' '1.0.0' @('application-launch-engine') @()
    Package $provider 'replacement-proof' '1.0.0' @('application-launch-provider') @('retired-proof')
    Package $next 'replacement-proof' '2.0.0' @('application-launch-engine','application-launch-provider') @()
    $project = [guid]'11111111-1111-1111-1111-111111111111'
    foreach ($source in @($engine,$provider)) {
        $staged = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory $installed -StageDirectory (Join-Path $case ('stage-'+(Split-Path -Leaf $source))) -ProjectId $project -ProjectName 'Owned project'
        Install-TodoGraphPreparedPlugin $staged
        [IO.Directory]::CreateDirectory((Join-Path $staged.Destination 'runtime')) | Out-Null
        [IO.File]::WriteAllText((Join-Path $staged.Destination 'runtime/intent.data'), 'Original UUID/history '+$staged.Id)
    }
    if ($Dependent) {
        $peer = Join-Path $case 'peer-package'; Package $peer 'dependent-proof' '1.0.0' @() @('retired-proof')
        $staged = New-TodoGraphPluginInstallation -PackagePath $peer -InstalledDirectory $installed -StageDirectory (Join-Path $case 'peer-stage')
        Install-TodoGraphPreparedPlugin $staged
    }
    $replacement = New-TodoGraphPluginUpdate -PackagePath $next -PreviousPackagePath $provider -ExpectedVersion '1.0.0' -InstalledDirectory $installed -TransactionDirectory (Join-Path $case 'transaction')
    return [pscustomobject]@{Replacement=$replacement;Engine=$engine;Installed=$installed;Case=$case}
}
function Pair($Fixture) {
    return New-TodoGraphCoordinatedRetirement -Replacement $Fixture.Replacement -RetiredId 'retired-proof' -ExpectedRetiredVersion '1.0.0' -RetiredOriginalPackage $Fixture.Engine
}
function Originals($Fixture) {
    foreach ($id in @('retired-proof','replacement-proof')) {
        $path = Join-Path $Fixture.Installed $id
        Check ([IO.Directory]::Exists($path)) ('Original missing: '+$id)
        $manifest = Get-Content -LiteralPath (Join-Path $path 'plugin.json') -Raw | ConvertFrom-Json
        Check ($manifest.version -ceq '1.0.0') 'Original version not restored.'
        Check ([IO.File]::ReadAllText((Join-Path $path 'runtime/intent.data')) -ceq ('Original UUID/history '+$id)) 'Original UUID/history changed.'
    }
}
try {
    $f=Fixture 'success'; $p=Pair $f; $script:MoveCount=0
    Install-TodoGraphCoordinatedRetirement $p
    Check (-not (Test-Path -LiteralPath $p.Destination)) 'Old engine remains in installed catalog.'
    Check ($p.State -ceq 'Published') 'Pair was not published.'
    Check ([IO.File]::ReadAllText((Join-Path $p.Backup 'runtime/intent.data')) -ceq 'Original UUID/history retired-proof') 'Retired data not preserved.'
    Check ([IO.File]::ReadAllText((Join-Path $p.Replacement.Destination 'runtime/intent.data')) -ceq 'Original UUID/history replacement-proof') 'Replacement data not preserved.'
    Refused { Install-TodoGraphCoordinatedRetirement $p }
    $reopened = Read-TodoGraphCoordinatedRetirement -JournalPath $p.Journal -InstalledDirectory $f.Installed
    Restore-TodoGraphCoordinatedRetirement $reopened; Originals $f
    Refused { Read-TodoGraphCoordinatedRetirement -JournalPath $p.Journal -InstalledDirectory (Join-Path $f.Case 'foreign-installed') }
    foreach ($move in 1..3) {
        $f=Fixture ('move-failure-'+$move); $p=Pair $f; $script:MoveCount=0; $script:FailMove=$move
        Refused { Install-TodoGraphCoordinatedRetirement $p }; $script:FailMove=0; Originals $f
    }
    $f=Fixture 'dependent' -Dependent
    Refused { Pair $f }; Originals $f
    $f=Fixture 'changed-original'
    [IO.File]::AppendAllText((Join-Path $f.Installed 'retired-proof/fixture.dll'), 'changed')
    Refused { Pair $f }
    $f=Fixture 'changed-retired-data'; $p=Pair $f
    [IO.File]::AppendAllText((Join-Path $p.Destination 'runtime/intent.data'), 'new')
    Refused { Install-TodoGraphCoordinatedRetirement $p }
    Check ([IO.File]::ReadAllText((Join-Path $p.Destination 'runtime/intent.data')).EndsWith('new')) 'New user data discarded.'
    $f=Fixture 'changed-disabled'; $p=Pair $f
    [IO.File]::WriteAllText((Join-Path $f.Installed 'replacement-proof/disabled'), '')
    Refused { Install-TodoGraphCoordinatedRetirement $p }; Originals $f
    $f=Fixture 'execution-possible'; $p=Pair $f; $script:MoveCount=0
    Install-TodoGraphCoordinatedRetirement $p
    $stale = $p | ConvertTo-Json -Depth 8 | ConvertFrom-Json
    Set-TodoGraphRetirementExecutionPossible $p
    Refused { Restore-TodoGraphCoordinatedRetirement $p }
    Refused { Restore-TodoGraphCoordinatedRetirement $stale }
    $reopened = Read-TodoGraphCoordinatedRetirement -JournalPath $p.Journal -InstalledDirectory $f.Installed
    Refused { Restore-TodoGraphCoordinatedRetirement $reopened }
    Check ($p.ExecutionPossible -and (Test-Path -LiteralPath $p.Backup)) 'Execution fence or retained copy lost.'
    $f=Fixture 'changed-backup'; $p=Pair $f; $script:MoveCount=0
    Install-TodoGraphCoordinatedRetirement $p
    [IO.File]::AppendAllText((Join-Path $p.Backup 'runtime/intent.data'), 'new')
    Refused { Restore-TodoGraphCoordinatedRetirement $p }
    Check (Test-Path -LiteralPath $p.Backup) 'Changed backup discarded.'
    [pscustomobject]@{passed=$true;ownFilesystemFixturesOnly=$true;publicationAndPreexecutionRollback=$true;faultedMoves=3;dependencyAndOriginalGuards=$true;dataAndDisabledChangesRefused=$true;executionPossibleBlocksRollback=$true;productionChanged=$false} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding utf8
    Write-Host "PASS internal coordinated retirement filesystem fixtures; no executable code loaded, no production changes: $root"
} finally { $env:BOY_SCOUT_UPDATE_MODE=$savedMode }
