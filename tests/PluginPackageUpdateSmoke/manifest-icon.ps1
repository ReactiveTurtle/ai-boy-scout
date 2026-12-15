param([string]$TasksNextPackage)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
. (Join-Path $repo 'scripts/todograph-plugin-installation.ps1')
. (Join-Path $repo 'scripts/todograph-plugin-update.ps1')
$artifacts = Join-Path $repo 'artifacts'
$root = Join-Path $artifacts ('ITR-043-icon-smoke-' + [guid]::NewGuid().ToString('N'))
Assert-TodoGraphPlainPluginPath $root
New-Item -ItemType Directory -Path $root | Out-Null
Write-Host "Owned fixture output: $root"
$oldValidator = Join-Path $artifacts 'ITR-043-icon-validator-4802c0b3000645d4a7e8917dbc50e21e/before.ps1'
$oldValidatorHash = '1ff51e49838587e88e4d6c6540d20508a6e668addab3831d78616ffdc9b466c2'
if ((Get-FileHash -LiteralPath $oldValidator -Algorithm SHA256).Hash -ine $oldValidatorHash) { throw 'Not the exact prior validator.' }

function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([string]$Case, [scriptblock]$Action, [string]$Message) {
    try { $null = & $Action } catch {
        if ($_.Exception.Message -cne $Message) { throw "$($Case): expected '$Message', got '$($_.Exception.Message)'" }
        Write-Host "PASS $($Case): $Message"
        return
    }
    throw "$($Case): unexpectedly prepared."
}
function PackageHash([string]$Path) { Get-TodoGraphPluginHash $Path @(Get-TodoGraphPluginFiles $Path) }
function Fixture([string]$Name, [string]$Version, [string]$Extra = '') {
    $path = Join-Path $root $Name
    New-Item -ItemType Directory -Path $path | Out-Null
    [IO.File]::WriteAllText((Join-Path $path 'plugin.json'), ('{"id":"icon-proof","name":"Icon regression","version":"' + $Version + '","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"fixture.dll","contributions":[]' + $Extra + '}'))
    [IO.File]::WriteAllText((Join-Path $path 'fixture.dll'), 'Non-executable fixture bytes.')
    return $path
}
function SimulateInstallation([string]$Package, [string]$Catalog, [string]$Id) {
    $destination = Join-Path $Catalog $Id
    New-Item -ItemType Directory -Path $destination | Out-Null
    foreach ($file in Get-TodoGraphPluginFiles $Package) {
        $target = Join-Path $destination $file.Substring($Package.Length + 1)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        [IO.File]::Copy($file, $target, $false)
    }
    Check ((PackageHash $Package) -ceq (PackageHash $destination)) 'Simulated package copy differs from original.'
    [IO.File]::WriteAllText((Join-Path $destination '.todograph-installation.json'), '{"projectId":null,"projectName":null}')
    return $destination
}
function CheckPrepared($Update, [string]$Destination, [string]$Before) {
    $journal = [IO.File]::ReadAllText($Update.Journal) | ConvertFrom-Json
    foreach ($state in @($Update, $journal)) {
        Check ($state.State -ceq 'Prepared' -and $state.ExecutionPossible -is [bool] -and -not $state.ExecutionPossible) 'Update is not Prepared with ExecutionPossible=false.'
        Check ($state.Destination -ceq $Destination -and $state.OriginalHash -ceq $Before) 'Wrong simulated destination or original snapshot.'
    }
    Check (-not (Test-Path -LiteralPath $Update.Backup)) 'Preparation created a backup of the simulated installation.'
    Check ((PackageHash $Update.Directory) -ceq $Update.InstallationHash) 'Prepared hash differs from journal.'
    Write-Host "PASS $($Update.Id) $($Update.PreviousVersion) -> $($Update.Version): Prepared, ExecutionPossible=false"
}

$empty = Join-Path $root 'never-published'
$catalog = Join-Path $root 'simulated-catalog'
$previous = Fixture 'previous' '1.0.0'
$destination = SimulateInstallation $previous $catalog 'icon-proof'
$installedHash = PackageHash $destination
$previousHash = PackageHash $previous
$valid = Fixture 'valid' '1.1.0' ',"icon":"view_kanban"'
& {
    # Scope the exact historical script so the corrected functions remain in use outside this block.
    . $oldValidator
    Refuses 'exact previous validator' {
        New-TodoGraphPluginInstallation $valid $empty (Join-Path $root 'old-rejection')
    } 'Unknown manifest field: icon'
}

$invalidIcon = 'icon must be a lowercase local Material Symbols name up to 64 characters, not a URL or HTML.'
$cases = @(
    @{ Name = 'valid'; Path = $valid }
    @{ Name = 'no-icon'; Extra = '' }
    @{ Name = '64-chars'; Extra = ',"icon":"' + ('a' * 64) + '"' }
    @{ Name = 'field-case'; Extra = ',"Icon":"view_kanban"'; Error = 'Unknown manifest field: Icon' }
    @{ Name = 'value-case'; Extra = ',"icon":"View_kanban"'; Error = $invalidIcon }
    @{ Name = 'number'; Extra = ',"icon":42'; Error = $invalidIcon }
    @{ Name = 'array'; Extra = ',"icon":["view_kanban"]'; Error = $invalidIcon }
    @{ Name = 'null'; Extra = ',"icon":null'; Error = $invalidIcon }
    @{ Name = 'url'; Extra = ',"icon":"https://example.invalid/icon.svg"'; Error = $invalidIcon }
    @{ Name = 'html'; Extra = ',"icon":"<svg></svg>"'; Error = $invalidIcon }
    @{ Name = '65-chars'; Extra = ',"icon":"' + ('a' * 65) + '"'; Error = $invalidIcon }
    @{ Name = 'newline'; Extra = ',"icon":"view_kanban\n"'; Error = $invalidIcon }
    @{ Name = 'unknown'; Extra = ',"icon":"view_kanban","unknownField":true'; Error = 'Unknown manifest field: unknownField' }
    @{ Name = 'duplicate'; Extra = ',"icon":"view_kanban","icon":"view_list"'; Error = 'Duplicate JSON property: icon' }
    @{ Name = 'release-guard'; Extra = ',"icon":"view_kanban","releasedAt":"yesterday"'; Error = 'releasedAt must be an ISO 8601 UTC timestamp of this version, not an installation date.' }
)
foreach ($case in $cases) {
    $name = $case.Name
    $source = if ($case.Path) { $case.Path } else { Fixture $name '1.1.0' $case.Extra }
    $sourceHash = PackageHash $source
    $stage = Join-Path $root "install-$name"
    $transaction = Join-Path $root "update-$name"
    try {
        if ($case.Error) {
            Refuses "install/$name" { New-TodoGraphPluginInstallation $source $empty $stage } $case.Error
            Refuses "update/$name" { New-TodoGraphPluginUpdate $source $previous '1.0.0' $catalog $transaction } $case.Error
            Check (-not (Test-Path -LiteralPath (Join-Path $transaction 'update-state.json'))) 'Rejected update recorded a journal.'
        } else {
            $install = New-TodoGraphPluginInstallation $source $empty $stage
            Check ($install.Sha256 -ceq $sourceHash -and (PackageHash $stage) -ceq $install.InstallationHash) 'Install preparation snapshot mismatch.'
            Check (-not (Test-Path -LiteralPath $install.Destination)) 'Install preparation wrote a destination.'
            $update = New-TodoGraphPluginUpdate $source $previous '1.0.0' $catalog $transaction
            CheckPrepared $update $destination $installedHash
            Write-Host "PASS install/update/$name"
        }
    } finally {
        Check ((PackageHash $source) -ceq $sourceHash -and (PackageHash $previous) -ceq $previousHash -and (PackageHash $destination) -ceq $installedHash) "Input changed in $name."
    }
}
Refuses 'compatible route control' { Assert-TodoGraphUpdateRequiresHost $previous $valid } 'Compatible isolated backend update requires update:todo-graph-plugin, not a host restart. Build/check the package separately and use explicit Info/Update/Status with its original baseline. No application stop was performed.'

if ($TasksNextPackage) {
    $oldTasks = Join-Path $artifacts 'tasks-plugin/prepared-039-7d3e61bf-02/tasks'
    $newTasks = (Resolve-Path -LiteralPath $TasksNextPackage).Path
    $buildRoot = Split-Path -Parent $newTasks
    Check ((Split-Path -Parent $buildRoot) -ieq $artifacts -and (Split-Path -Leaf $buildRoot) -like 'ITR-043-tasks-build-*' -and (Split-Path -Leaf $newTasks) -ceq 'tasks') 'Use a fresh artifacts/ITR-043-tasks-build-*/tasks package, never an installed package.'
    $tasksCatalog = Join-Path $root 'simulated-tasks-catalog'
    $oldHash = PackageHash $oldTasks
    $nextHash = PackageHash $newTasks
    $simulatedTasks = SimulateInstallation $oldTasks $tasksCatalog 'tasks'
    $simulatedHash = PackageHash $simulatedTasks
    try {
        & {
            . $oldValidator
            Refuses 'exact previous validator with exact Tasks 0.1.21' {
                New-TodoGraphPluginInstallation $oldTasks $empty (Join-Path $root 'old-rejection-tasks')
            } 'Unknown manifest field: icon'
        }
        foreach ($package in @(@{ Path = $oldTasks; Version = '0.1.21'; Hash = $oldHash }, @{ Path = $newTasks; Version = '0.1.22'; Hash = $nextHash })) {
            Write-Host "STEP exact Tasks install preparation $($package.Version): $($package.Path)"
            $prepared = New-TodoGraphPluginInstallation $package.Path $empty (Join-Path $root ('install-tasks-' + $package.Version))
            $manifest = [IO.File]::ReadAllText((Join-Path $prepared.Directory 'plugin.json')) | ConvertFrom-Json
            Check ($prepared.Id -ceq 'tasks' -and $prepared.Version -ceq $package.Version -and $prepared.Sha256 -ceq $package.Hash -and
                $manifest.runtimeMode -ceq 'isolated-v1' -and $manifest.icon -ceq 'view_kanban' -and -not (Test-Path -LiteralPath $prepared.Destination)) 'Exact Tasks package mismatch or destination written.'
        }
        $transaction = Join-Path $root 'update-tasks'
        Write-Host 'STEP exact Tasks update preparation 0.1.21 -> 0.1.22'
        $update = New-TodoGraphPluginUpdate $newTasks $oldTasks '0.1.21' $tasksCatalog $transaction
        CheckPrepared $update $simulatedTasks $simulatedHash
        Write-Host 'STEP exact Tasks host-route assertion (read-only)'
        Assert-TodoGraphUpdateRequiresHost (Join-Path $transaction 'previous-package') $update.Directory
        Write-Host 'PASS exact Tasks pair is admitted by the host-route preflight, not the compatible isolated route.'
    } finally {
        Check ((PackageHash $oldTasks) -ceq $oldHash -and (PackageHash $newTasks) -ceq $nextHash -and (PackageHash $simulatedTasks) -ceq $simulatedHash) 'Exact Tasks package or simulated installation changed.'
        Write-Host "Unchanged Tasks SHA256: original=$oldHash next=$nextHash simulated=$simulatedHash"
    }
}
Write-Host 'PASS manifest icon preparation regression (no package code executed or installed).'
