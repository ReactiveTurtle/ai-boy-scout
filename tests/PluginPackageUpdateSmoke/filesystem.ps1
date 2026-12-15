param([string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
foreach ($file in @('../../scripts/install-todograph-autostart.ps1', '../../scripts/todograph-plugin-update.ps1')) {
    $parseTokens = $null; $parseErrors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $file), [ref]$parseTokens, [ref]$parseErrors)
    if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
}
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
if (-not $Output) { $Output = Join-Path (Get-Location) "artifacts/plugin-package-update/$([Guid]::NewGuid().ToString('N'))" }
$Output = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory($Output) | Out-Null
$script:checks = [Collections.Generic.List[string]]::new()
function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([scriptblock]$Action, [string]$Expected) {
    $rejected = $false
    try { $null = & $Action } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw "Unexpected refusal: $($_.Exception.Message); expected $Expected" }
        $rejected = $true
    }
    Check $rejected "Unsafe operation accepted; expected $Expected"
    $script:checks.Add($Expected)
}
function Package([string]$Path, [string]$Version, [string]$Id = 'update-proof') {
    [IO.Directory]::CreateDirectory((Join-Path $Path 'ui')) | Out-Null
    @{ id = $Id; name = 'Package update fixture'; version = $Version; apiVersion = 1; contributions = @(@{ slot = 'page'; entry = 'ui/main.js'; element = 'update-proof' }) } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Path 'plugin.json') -Encoding UTF8
    [IO.File]::WriteAllText((Join-Path $Path 'ui/main.js'), "// executable fixture $Version; never evaluated by filesystem checks")
}
function Fixture([string]$Name, [switch]$Disabled, [switch]$Project) {
    $root = Join-Path $Output $Name; $old = Join-Path $root 'old'; $new = Join-Path $root 'new'; $installed = Join-Path $root 'installed'
    [IO.Directory]::CreateDirectory($installed) | Out-Null
    Package $old '1.0.0'; Package $new '1.1.0'
    [IO.File]::WriteAllText((Join-Path $old 'obsolete.js'), 'old managed executable')
    $owner = if ($Project) { [Guid]::NewGuid() } else { $null }
    $original = New-TodoGraphPluginInstallation -PackagePath $old -InstalledDirectory $installed -StageDirectory (Join-Path $root 'first/package') -ProjectId $owner -ProjectName $(if ($owner) { 'Original fixture project' } else { $null })
    Install-TodoGraphPreparedPlugin $original
    [IO.Directory]::CreateDirectory((Join-Path $original.Destination 'state/empty')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $original.Destination 'state/user.json'), '{"pending":"must survive"}')
    if ($Disabled) { [IO.File]::WriteAllText((Join-Path $original.Destination 'disabled'), 'Disabled by human. Preserve exact bytes.') }
    return [PSCustomObject]@{ Root = $root; Old = $old; New = $new; Installed = $installed; Destination = $original.Destination; Owner = $owner }
}
function Prepare($Fixture, [string]$Suffix = 'transaction') {
    New-TodoGraphPluginUpdate -PackagePath $Fixture.New -PreviousPackagePath $Fixture.Old -ExpectedVersion '1.0.0' `
        -InstalledDirectory $Fixture.Installed -TransactionDirectory (Join-Path $Fixture.Root $Suffix)
}
function Hash([string]$Path) { Get-TodoGraphPluginHash $Path @(Get-TodoGraphPluginFiles $Path) }

foreach ($scope in @('global', 'project')) {
    $f = Fixture $scope -Project:($scope -eq 'project') -Disabled:($scope -eq 'project')
    $original = Hash $f.Destination
    $metadata = [IO.File]::ReadAllText((Join-Path $f.Destination '.todograph-installation.json'))
    $p = Prepare $f
    Check ((Hash $f.Destination) -eq $original) 'Preparation changed installed files.'
    Check (-not (Test-Path -LiteralPath $p.Backup)) 'Preparation moved installed files.'
    Install-TodoGraphPreparedPluginUpdate $p
    Check ((Get-Content -LiteralPath (Join-Path $f.Destination 'plugin.json') -Raw | ConvertFrom-Json).version -eq '1.1.0') 'New version not published.'
    Check (-not (Test-Path -LiteralPath (Join-Path $f.Destination 'obsolete.js'))) 'Obsolete managed executable survived.'
    Check ([IO.File]::ReadAllText((Join-Path $f.Destination 'state/user.json')) -eq '{"pending":"must survive"}') 'User data changed.'
    Check ([IO.Directory]::Exists((Join-Path $f.Destination 'state/empty'))) 'Empty data directory lost.'
    Check ([IO.File]::ReadAllText((Join-Path $f.Destination '.todograph-installation.json')) -eq $metadata) 'Ownership metadata changed.'
    Check ([IO.File]::Exists((Join-Path $f.Destination 'disabled')) -eq ($scope -eq 'project')) 'Disabled state changed.'
    Check ((Hash $p.Backup) -eq $original) 'Original backup changed.'
    Refuses { Install-TodoGraphPreparedPluginUpdate $p } 'already applied'
    $restored = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal
    Check ($restored.Version -eq '1.0.0' -and (Hash $f.Destination) -eq $original) 'Explicit restore lost original bytes.'
    $null = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal
    $script:checks.Add("$scope update/data/ownership/disabled/restore")
}
$f = Fixture 'stale-installed'; $p = Prepare $f
[IO.File]::WriteAllText((Join-Path $f.Destination 'state/user.json'), 'changed while application still running')
Refuses { Install-TodoGraphPreparedPluginUpdate $p } 'snapshot changed'
Check (-not (Test-Path -LiteralPath $p.Backup)) 'Refused stale update moved old files.'
$f = Fixture 'tampered-stage'; $p = Prepare $f
[IO.File]::WriteAllText((Join-Path $p.Directory 'ui/main.js'), 'modified staging')
Refuses { Install-TodoGraphPreparedPluginUpdate $p } 'snapshot changed'
$f = Fixture 'managed-modification'
[IO.File]::WriteAllText((Join-Path $f.Destination 'ui/main.js'), 'local modification must not be lost')
Refuses { Prepare $f } 'managed file differs'
$f = Fixture 'data-collision'
[IO.Directory]::CreateDirectory((Join-Path $f.New 'state')) | Out-Null
[IO.File]::WriteAllText((Join-Path $f.New 'state/user.json'), 'new code must not overwrite local data')
Refuses { Prepare $f } 'collides with preserved data'
$f = Fixture 'wrong-version'
Refuses { New-TodoGraphPluginUpdate -PackagePath $f.New -PreviousPackagePath $f.Old -ExpectedVersion '0.9.0' -InstalledDirectory $f.Installed -TransactionDirectory (Join-Path $f.Root 'transaction') } 'expected previous version'
$f = Fixture 'downgrade'; Package $f.New '0.9.0'
Refuses { Prepare $f } 'strictly newer'
$f = Fixture 'different-id'; Package $f.New '1.1.0' 'another-plugin'
Refuses { Prepare $f } 'cannot change the plugin ID'
$f = Fixture 'forged-binding'
[IO.File]::WriteAllText((Join-Path $f.New '.todograph-installation.json'), '{"projectId":null}')
Refuses { Prepare $f } 'cannot supply host installation'
$f = Fixture 'forged-disable'
[IO.File]::WriteAllText((Join-Path $f.New 'disabled'), 'source cannot control availability')
Refuses { Prepare $f } 'cannot supply the host disabled'
$f = Fixture 'broken-binding'
[IO.File]::WriteAllText((Join-Path $f.Destination '.todograph-installation.json'), '{"projectId":"broken"}')
Refuses { Prepare $f } 'Invalid project ownership'
$f = Fixture 'reparse-data'
New-Item -ItemType Junction -Path (Join-Path $f.Destination 'linked') -Target $f.Old | Out-Null
Refuses { Prepare $f } 'Reparse point'
$f = Fixture 'new-data-after-publication'; $p = Prepare $f; Install-TodoGraphPreparedPluginUpdate $p
[IO.File]::WriteAllText((Join-Path $f.Destination 'state/user.json'), 'new durable result')
Refuses { Restore-TodoGraphPluginUpdate -JournalPath $p.Journal } 'would lose changes'
Check ([IO.File]::ReadAllText((Join-Path $f.Destination 'state/user.json')) -eq 'new durable result') 'Refused rollback lost new data.'
$f = Fixture 'external-data-compatibility'; $p = Prepare $f; Install-TodoGraphPreparedPluginUpdate $p
$p.ExecutionPossible = $true; Save-TodoGraphPluginUpdate $p 'Starting'
Refuses { Restore-TodoGraphPluginUpdate -JournalPath $p.Journal -CheckOnly } 'ConfirmPluginDataCompatible'
$checked = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal -CheckOnly -ConfirmDataCompatible
Check ($checked.Version -eq '1.0.0' -and (Get-Content -LiteralPath (Join-Path $f.Destination 'plugin.json') -Raw | ConvertFrom-Json).version -eq '1.1.0') 'Compatibility preflight mutated code.'
$null = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal -ConfirmDataCompatible

# Fault injection replaces only the filesystem primitive in this owned fixture process, not a production flag.
function Move-TodoGraphPluginDirectory([string]$From, [string]$To) {
    $script:moveCount++
    if ($script:moveCount -eq 2 -or ($script:moveCount -eq 3 -and $script:failRestore)) { throw 'Owned injected directory move failure' }
    [IO.Directory]::Move($From, $To)
}
$f = Fixture 'failed-second-move'; $p = Prepare $f; $original = Hash $f.Destination; $script:moveCount = 0; $script:failRestore = $false
Refuses { Install-TodoGraphPreparedPluginUpdate $p } 'original package was restored'
Check ((Hash $f.Destination) -eq $original) 'Second-move failure did not restore original.'
$f = Fixture 'interrupted-swap'; $p = Prepare $f; $original = Hash $f.Destination; $script:moveCount = 0; $script:failRestore = $true
Refuses { Install-TodoGraphPreparedPluginUpdate $p } 'Owned injected directory move failure'
Check (-not (Test-Path -LiteralPath $f.Destination) -and [IO.Directory]::Exists($p.Backup)) 'Interrupted fixture did not retain recoverable copies.'
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
$checked = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal -CheckOnly
Check (-not (Test-Path -LiteralPath $f.Destination) -and $checked.Version -eq '1.0.0') 'Recovery preflight performed a mutation.'
$null = Restore-TodoGraphPluginUpdate -JournalPath $p.Journal
Check ((Hash $f.Destination) -eq $original) 'Journal recovery did not restore original.'

$f = Fixture 'compatible-still-scoped'
foreach ($directory in @($f.Old, $f.New)) {
    $manifestPath = Join-Path $directory 'plugin.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest | Add-Member -NotePropertyName runtimeMode -NotePropertyValue 'isolated-v1'
    $manifest | Add-Member -NotePropertyName assembly -NotePropertyValue 'proof.dll'
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
Refuses { Assert-TodoGraphUpdateRequiresHost $f.Old $f.New } 'requires update:todo-graph-plugin'

@{ passed = $true; checks = @($script:checks); output = $Output } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Output 'filesystem-result.json') -Encoding UTF8
Write-Host "PASS external package update filesystem operations: $($script:checks.Count) guards/scenarios. $Output"
