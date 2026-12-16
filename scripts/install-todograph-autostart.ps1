param(
    [ValidatePattern('^[a-zA-Z0-9_.:-]+$')]
    [string]$SessionId = "local-update-$([Guid]::NewGuid().ToString('N'))",
    [string]$PluginPackagePath,
    [Nullable[Guid]]$PluginProjectId,
    [switch]$UpdatePlugin,
    [ValidatePattern('^\d+\.\d+(\.\d+){0,2}$')]
    [string]$ExpectedPluginVersion,
    [string]$PreviousPluginPackagePath,
    [Guid]$RestartRecoveredPluginUpdate = [Guid]::Empty,
    [string]$RecoverPluginUpdate,
    [switch]$ConfirmPluginDataCompatible,
    [ValidateSet('repository-review-v1')]
    [string]$ImportLegacyData,
    [Guid]$ImportOperationId = [Guid]::NewGuid(),
    [switch]$RemoveLegacyApiLog,
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')][string]$RestartPluginId,
    [ValidatePattern('^\d+\.\d+(\.\d+){0,2}$')][string]$RestartPluginVersion,
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')][string]$RestartDependencyId,
    [ValidatePattern('^\d+\.\d+(\.\d+){0,2}$')][string]$RestartDependencyVersion,
    [Guid]$RestartOperationId = [Guid]::Empty,
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')][string]$RetirePluginId,
    [ValidatePattern('^\d+\.\d+(\.\d+){0,2}$')][string]$ExpectedRetiredPluginVersion,
    [string]$RetiredPreviousPluginPackagePath,
    [string]$RecoverCoordinatedRetirement
)

$ErrorActionPreference = "Stop"
$retirementRequested = $RetirePluginId -or $ExpectedRetiredPluginVersion -or $RetiredPreviousPluginPackagePath
if ($retirementRequested -and (!$RetirePluginId -or !$ExpectedRetiredPluginVersion -or !$RetiredPreviousPluginPackagePath -or
    !$UpdatePlugin -or !$PluginPackagePath -or $RecoverPluginUpdate -or $RecoverCoordinatedRetirement -or $ImportLegacyData -or $RestartRecoveredPluginUpdate -ne [Guid]::Empty -or
    $RetirePluginId -cne $RestartDependencyId -or $ExpectedRetiredPluginVersion -cne $RestartDependencyVersion -or $ExpectedPluginVersion -cne $RestartPluginVersion -or $RestartOperationId -eq [Guid]::Empty)) {
    throw 'Coordinated retirement requires explicit replacement update, exact retired original/version and matching original restart pair/UUID. No import or single-package recovery.'
}
if ($RecoverCoordinatedRetirement -and ($PluginPackagePath -or $UpdatePlugin -or $RecoverPluginUpdate -or $ImportLegacyData -or $ConfirmPluginDataCompatible -or $null -ne $PluginProjectId -or $RestartOperationId -ne [Guid]::Empty -or $RestartPluginId -or $RestartPluginVersion -or $RestartDependencyId -or $RestartDependencyVersion)) {
    throw 'Pair recovery takes only its original journal and SessionId. Restart identity is derived from that checked journal; replacement or post-execution rollback is separate.'
}
$restartRequested = $RestartPluginId -or $RestartPluginVersion -or $RestartDependencyId -or $RestartDependencyVersion -or $RestartOperationId -ne [Guid]::Empty
if ($restartRequested -and (!$RestartPluginId -or !$RestartPluginVersion -or !$RestartDependencyId -or !$RestartDependencyVersion -or
    $RestartPluginId -ceq $RestartDependencyId -or $RestartOperationId -eq [Guid]::Empty -or
    (!$retirementRequested -and ($PluginPackagePath -or $UpdatePlugin)) -or $RecoverPluginUpdate -or $ImportLegacyData)) {
    throw 'Host-only guarded restart requires two exact different plugin IDs/versions and one saved RestartOperationId; package replacement/import is separate.'
}
if ($env:BOY_SCOUT_UPDATE_SESSION -and $env:BOY_SCOUT_UPDATE_MODE -eq 'Shared') {
    throw 'Full host installation/update requires Exclusive deployment admission; Shared is only for non-stopping static publication.'
}
if ($env:BOY_SCOUT_VERIFY_SESSION -and -not $env:BOY_SCOUT_UPDATE_SESSION) {
    throw "Run npm.cmd run update:todo-graph outside invoke-verify; it acquires both locks itself."
}

. (Join-Path $PSScriptRoot "todograph-administrator.ps1")
$elevationArguments = @("-SessionId `"$SessionId`"")
if ($restartRequested) {
    $elevationArguments += @("-RestartPluginId $RestartPluginId", "-RestartPluginVersion $RestartPluginVersion",
        "-RestartDependencyId $RestartDependencyId", "-RestartDependencyVersion $RestartDependencyVersion", "-RestartOperationId $RestartOperationId")
}
if ($retirementRequested) { $elevationArguments += @("-RetirePluginId $RetirePluginId", "-ExpectedRetiredPluginVersion $ExpectedRetiredPluginVersion") }
if ($RemoveLegacyApiLog) {
    if ($PluginPackagePath -or $RecoverPluginUpdate -or $UpdatePlugin -or $RecoverCoordinatedRetirement) { throw 'Legacy log cleanup must be a host-only update.' }
    $elevationArguments += '-RemoveLegacyApiLog'
}
if ($ImportLegacyData) {
    if (-not $PluginPackagePath -or $RecoverPluginUpdate -or $null -ne $PluginProjectId -or $ImportOperationId -eq [Guid]::Empty) {
        throw 'ImportLegacyData requires an explicitly selected global new/update package and a non-empty operation UUID; recovery/project assignment is not allowed.'
    }
    $elevationArguments += "-ImportLegacyData `"$ImportLegacyData`""
    $elevationArguments += "-ImportOperationId `"$ImportOperationId`""
}
if ($UpdatePlugin -and (-not $PluginPackagePath -or -not $PreviousPluginPackagePath -or -not $ExpectedPluginVersion -or $null -ne $PluginProjectId)) {
    throw 'UpdatePlugin requires PluginPackagePath, PreviousPluginPackagePath and ExpectedPluginVersion; project ownership cannot be changed.'
}
if (-not $UpdatePlugin -and ($PreviousPluginPackagePath -or $ExpectedPluginVersion)) { throw 'Previous package/version require the explicit UpdatePlugin switch.' }
if ($RecoverPluginUpdate -and ($PluginPackagePath -or $UpdatePlugin -or $null -ne $PluginProjectId)) { throw 'Recovery cannot be combined with installation/update or ownership changes.' }
if ($ConfirmPluginDataCompatible -and -not $RecoverPluginUpdate) { throw 'ConfirmPluginDataCompatible applies only to explicit journal recovery.' }
if ($RestartRecoveredPluginUpdate -ne [Guid]::Empty) {
    if (-not $UpdatePlugin -or $RecoverPluginUpdate -or $ImportLegacyData) { throw 'RestartRecoveredPluginUpdate requires explicit UpdatePlugin only; no import or rollback.' }
    $elevationArguments += "-RestartRecoveredPluginUpdate `"$($RestartRecoveredPluginUpdate.ToString('D'))`""
}
if ($ConfirmPluginDataCompatible) { $elevationArguments += '-ConfirmPluginDataCompatible' }
foreach ($name in @('PreviousPluginPackagePath', 'RecoverPluginUpdate', 'RetiredPreviousPluginPackagePath', 'RecoverCoordinatedRetirement')) {
    $value = Get-Variable -Name $name -ValueOnly
    if ($value) {
        $value = [IO.Path]::GetFullPath($value)
        if ($value.Contains('"') -or $value.Contains("`r") -or $value.Contains("`n")) { throw 'Invalid package/recovery path.' }
        Set-Variable -Name $name -Value $value
        $elevationArguments += "-$name `"$value`""
    }
}
if ($UpdatePlugin) { $elevationArguments += '-UpdatePlugin'; $elevationArguments += "-ExpectedPluginVersion `"$ExpectedPluginVersion`"" }
if ($PluginPackagePath) {
    $PluginPackagePath = [IO.Path]::GetFullPath($PluginPackagePath)
    if ($PluginPackagePath.Contains('"') -or $PluginPackagePath.Contains("`r") -or $PluginPackagePath.Contains("`n")) { throw 'Invalid package path.' }
    $elevationArguments += "-PluginPackagePath `"$PluginPackagePath`""
}
if ($null -ne $PluginProjectId) {
    if (-not $PluginPackagePath -or $PluginProjectId -eq [Guid]::Empty) { throw 'PluginProjectId requires a package and a non-empty project ID.' }
    $elevationArguments += "-PluginProjectId `"$PluginProjectId`""
}
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments $elevationArguments

if (-not $env:BOY_SCOUT_UPDATE_SESSION) {
    $command = "& './scripts/install-todograph-autostart.ps1' -SessionId '$SessionId'"
    if ($restartRequested) {
        $command += " -RestartPluginId '$RestartPluginId' -RestartPluginVersion '$RestartPluginVersion' -RestartDependencyId '$RestartDependencyId' -RestartDependencyVersion '$RestartDependencyVersion' -RestartOperationId '$RestartOperationId'"
    }
    if ($retirementRequested) {
        $command += " -RetirePluginId '$RetirePluginId' -ExpectedRetiredPluginVersion '$ExpectedRetiredPluginVersion' -RetiredPreviousPluginPackagePath '" + $RetiredPreviousPluginPackagePath.Replace("'", "''") + "'"
    }
    if ($RecoverCoordinatedRetirement) { $command += " -RecoverCoordinatedRetirement '" + $RecoverCoordinatedRetirement.Replace("'", "''") + "'" }
    if ($RemoveLegacyApiLog) { $command += ' -RemoveLegacyApiLog' }
    if ($PluginPackagePath) { $command += " -PluginPackagePath '" + $PluginPackagePath.Replace("'", "''") + "'" }
    if ($null -ne $PluginProjectId) { $command += " -PluginProjectId '$PluginProjectId'" }
    if ($UpdatePlugin) { $command += " -UpdatePlugin -ExpectedPluginVersion '$ExpectedPluginVersion'" }
    if ($PreviousPluginPackagePath) { $command += " -PreviousPluginPackagePath '" + $PreviousPluginPackagePath.Replace("'", "''") + "'" }
    if ($RecoverPluginUpdate) { $command += " -RecoverPluginUpdate '" + $RecoverPluginUpdate.Replace("'", "''") + "'" }
    if ($ConfirmPluginDataCompatible) { $command += ' -ConfirmPluginDataCompatible' }
    if ($RestartRecoveredPluginUpdate -ne [Guid]::Empty) { $command += " -RestartRecoveredPluginUpdate '$($RestartRecoveredPluginUpdate.ToString('D'))'" }
    if ($ImportLegacyData) { $command += " -ImportLegacyData '$ImportLegacyData' -ImportOperationId '$ImportOperationId'" }
    & (Join-Path $PSScriptRoot 'invoke-update.ps1') -SessionId $SessionId -Command $command
    exit $LASTEXITCODE
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$removeScript = Join-Path $PSScriptRoot "remove-todograph-autostart.ps1"
$apiRunner = Join-Path $PSScriptRoot "run-todograph-api-background.ps1"
$apiProject = Join-Path $repositoryRoot "src\AppHost\AppHost.csproj"
$preparedPlugin = $null
$preparedRetirement = $null
if ($PluginPackagePath -or $RecoverPluginUpdate -or $RecoverCoordinatedRetirement) {
    $defaultPluginDirectory = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'artifacts\todo-graph\plugins'))
    if ($env:TODOGRAPH_PLUGINS -and [IO.Path]::GetFullPath($env:TODOGRAPH_PLUGINS).TrimEnd('\', '/') -ne $defaultPluginDirectory) {
        throw 'External package installation currently supports the standard plugin directory only. The custom TODOGRAPH_PLUGINS directory was left unchanged.'
    }
    $projectName = $null
    if ($null -ne $PluginProjectId) {
        # Validate ownership against the existing registered project before stopping the application.
        $projects = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/projects' -TimeoutSec 10
        $matches = @($projects | Where-Object { $_.id -eq $PluginProjectId.ToString() })
        if ($matches.Count -ne 1 -or [string]::IsNullOrWhiteSpace($matches[0].name)) { throw 'Registered plugin project was not confirmed.' }
        $project = $matches[0]
        $projectName = $project.name
    }
    . (Join-Path $PSScriptRoot 'todograph-plugin-installation.ps1')
    . (Join-Path $PSScriptRoot 'todograph-plugin-update.ps1')
    . (Join-Path $PSScriptRoot 'todograph-plugin-retirement.ps1')
    $transactionId = if ($retirementRequested) { $RestartOperationId.ToString('N') } elseif ($ImportLegacyData) { $ImportOperationId.ToString('N') } else { [Guid]::NewGuid().ToString('N') }
    $transaction = Join-Path $repositoryRoot "artifacts\plugin-installation\$transactionId"
    if ($RecoverCoordinatedRetirement) {
        $preparedRetirement = Read-TodoGraphCoordinatedRetirement -JournalPath $RecoverCoordinatedRetirement -InstalledDirectory $defaultPluginDirectory
        $canonicalPairJournal = Join-Path $repositoryRoot ('artifacts/plugin-installation/' + $preparedRetirement.OperationId + '/retirement-state.json')
        if ($preparedRetirement.Journal -cne $canonicalPairJournal) { throw 'Pair recovery journal is not the standard updater transaction for this original operation.' }
        if ($preparedRetirement.ExecutionPossible -or $preparedRetirement.Replacement.ExecutionPossible -or $preparedRetirement.State -notin @('Prepared','RetiredMoved','Published')) { throw 'Pair recovery is pre-execution only. Preserve both journals/backups and agree a data-compatible plan; no automatic rollback.' }
        $preparedPlugin = $preparedRetirement.Replacement
        $RestartOperationId = [Guid]::ParseExact($preparedRetirement.OperationId,'N')
        $RestartPluginId = $preparedPlugin.Id; $RestartPluginVersion = $preparedPlugin.PreviousVersion
        $RestartDependencyId = $preparedRetirement.Id; $RestartDependencyVersion = $preparedRetirement.PreviousVersion
        $restartRequested = $true
    } elseif ($RecoverPluginUpdate) {
        $preparedPlugin = Restore-TodoGraphPluginUpdate -JournalPath $RecoverPluginUpdate -CheckOnly -ConfirmDataCompatible:$ConfirmPluginDataCompatible
        if ([IO.Path]::GetDirectoryName($preparedPlugin.Destination) -ne $defaultPluginDirectory) { throw 'Recovery journal belongs to another installation.' }
    } elseif ($UpdatePlugin) {
        $preparedPlugin = New-TodoGraphPluginUpdate -PackagePath $PluginPackagePath -PreviousPackagePath $PreviousPluginPackagePath `
            -ExpectedVersion $ExpectedPluginVersion -InstalledDirectory $defaultPluginDirectory -TransactionDirectory $transaction
        if ($RestartRecoveredPluginUpdate -eq [Guid]::Empty) {
            Assert-TodoGraphUpdateRequiresHost (Join-Path $transaction 'previous-package') $preparedPlugin.Directory
        } else {
            # Build only the trusted host proof command, under the already held update -> verify
            # locks, before stopping the app. It reuses authoritative C# journal/tree validators.
            & dotnet.exe build $apiProject --configuration Release
            if ($LASTEXITCODE -ne 0) { throw 'Restart recovery proof host build failed; application was not stopped.' }
            $restartProofDll = Join-Path $repositoryRoot 'src/AppHost/bin/Release/net10.0/TodoGraph.Api.dll'
            $assertRestartRecovery = {
                param([string]$HostDll)
                & dotnet.exe $HostDll plugin-restart-recovery $defaultPluginDirectory $preparedPlugin.Id $RestartRecoveredPluginUpdate.ToString('D') $ExpectedPluginVersion $PreviousPluginPackagePath $PluginPackagePath
                if ($LASTEXITCODE -ne 0) { throw 'Addressed restart recovery proof failed; package was not replaced.' }
            }
            & $assertRestartRecovery $restartProofDll
            $preparedPlugin | Add-Member -NotePropertyName RestartRecoveredOperationId -NotePropertyValue $RestartRecoveredPluginUpdate.ToString('D')
            Save-TodoGraphPluginUpdate $preparedPlugin 'Prepared'
        }
    } else {
        $preparedPlugin = New-TodoGraphPluginInstallation -PackagePath $PluginPackagePath `
            -InstalledDirectory $defaultPluginDirectory -StageDirectory (Join-Path $transaction 'package') -ProjectId $PluginProjectId -ProjectName $projectName
        Assert-TodoGraphPreparedBackendLifecycle $preparedPlugin.Directory
    }
    if ($retirementRequested) {
        if ($preparedPlugin.Id -cne $RestartPluginId) { throw 'Prepared replacement differs from the original restart participant.' }
        $preparedRetirement = New-TodoGraphCoordinatedRetirement -Replacement $preparedPlugin -RetiredId $RetirePluginId `
            -ExpectedRetiredVersion $ExpectedRetiredPluginVersion -RetiredOriginalPackage $RetiredPreviousPluginPackagePath -OperationId $RestartOperationId
    }
    # All package IDs use the same explicit publisher; host publish never overwrites bundled files.
    if ($ImportLegacyData -and $null -ne $preparedPlugin.ProjectId) { throw 'A global historical archive cannot be assigned to a project-owned package.' }
}

foreach ($path in @($removeScript, $apiRunner, $apiProject)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required TodoGraph background-runner path was not found: $path"
    }
}

# Keep the existing installation running throughout UI build and host publish.
# Both update/build locks remain held until the later stop/copy/start/readiness completes.
$hostStage = Join-Path $repositoryRoot ('artifacts\todograph-host-prepared\' + [Guid]::NewGuid().ToString('N'))
$npm = (Get-Command npm.cmd -ErrorAction Stop).Source
Push-Location $repositoryRoot
try {
    & $npm run publish:todo-graph -- -Output $hostStage
    if ($LASTEXITCODE -ne 0) { throw 'TodoGraph preparation failed; the installed application was not stopped or replaced.' }
} finally { Pop-Location }
foreach ($file in @('TodoGraph.Api.dll', 'TodoGraph.Api.deps.json', 'TodoGraph.Api.runtimeconfig.json', 'wwwroot/index.html')) {
    if (-not (Test-Path -LiteralPath (Join-Path $hostStage $file) -PathType Leaf)) { throw "Prepared host file is missing: $file. Application was not stopped." }
}
if (Test-Path -LiteralPath (Join-Path $hostStage 'plugins')) { throw 'Prepared host must not contain plugins. Application was not stopped.' }

# Check the published requirements with the same dotnet command as the launcher, before stop.
$runtimeConfig = Get-Content -LiteralPath (Join-Path $hostStage 'TodoGraph.Api.runtimeconfig.json') -Raw | ConvertFrom-Json
$frameworks = @($runtimeConfig.runtimeOptions.frameworks)
$core = @($frameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
if ($core.Count -ne 1 -or [version]$core[0].version -lt [version]'10.0.16') {
    throw 'Prepared TodoGraph requires a CoreCLR minimum of 10.0.16 or later. Application was not stopped.'
}
$installedRuntimes = @(dotnet.exe --list-runtimes)
if ($LASTEXITCODE -ne 0) { throw 'Could not list installed .NET runtimes. Application was not stopped.' }
foreach ($framework in $frameworks) {
    $minimum = [version]$framework.version
    $pattern = '^' + [regex]::Escape($framework.name) + ' (\d+\.\d+\.\d+) '
    $compatible = $installedRuntimes | Where-Object {
        $_ -match $pattern -and ([version]$Matches[1]).Major -eq $minimum.Major -and
            ([version]$Matches[1]).Minor -eq $minimum.Minor -and [version]$Matches[1] -ge $minimum
    }
    if (-not $compatible) {
        throw "Install $($framework.name) $minimum or a newer patch of the same version line, then retry. Application was not stopped."
    }
}

$powerShell = Join-Path $PSHOME "powershell.exe"
. (Join-Path $PSScriptRoot 'todograph-opencode.ps1')
# TodoGraph does not own the native shared v2 service. Retire only this installation's v1 watchdog.
Remove-TodoGraphLegacyOpenCode -RepositoryRoot $repositoryRoot
$currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -StartWhenAvailable -Hidden -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
    -ExecutionTimeLimit ([TimeSpan]::Zero)

$apiAction = New-ScheduledTaskAction `
    -Execute $powerShell `
    -Argument "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$apiRunner`"" `
    -WorkingDirectory $repositoryRoot

$registerApplication = {
    Register-ScheduledTask -TaskName "TodoGraph.Api" -Action $apiAction -Trigger $trigger -Settings $settings -Principal $principal `
        -Description "Start the built local TodoGraph app (API and WebApp) in the background at user logon." -Force | Out-Null
}
$startRegisteredApplication = { Start-ScheduledTask -TaskName 'TodoGraph.Api' }
$startApplication = { & $registerApplication; & $startRegisteredApplication }
$waitApplication = {
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(90)
    do {
        $ready = $false
        try {
            $health = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/health' -TimeoutSec 3
            $page = Invoke-WebRequest -Uri 'http://127.0.0.1:5207/' -UseBasicParsing -TimeoutSec 3
            $ready = $health.status -eq 'ok' -and $page.StatusCode -eq 200
        } catch { $ready = $false }
        if ($ready) { return }
        Start-Sleep -Seconds 1
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "TodoGraph did not become ready within 90 seconds. See host-*.log and launcher*.log in $env:LOCALAPPDATA\todo-graph-v2\logs."
}
$applicationStopped = $false
$stopAttempted = $false
$packageApplied = $false
$restartAttempted = $false
$restartHostDll = Join-Path $repositoryRoot 'artifacts/todo-graph/TodoGraph.Api.dll'
. (Join-Path $PSScriptRoot 'todograph-restart-admission.ps1')
try {
    if ($restartRequested) {
        Write-Host "Checking exact restart admission $RestartOperationId; live handles/callbacks must refuse before Stop."
        $restartAttempted = $true
        Enter-TodoGraphRestartAdmission -HostDll $restartHostDll -SessionId $SessionId -OperationId $RestartOperationId `
            -PluginId $RestartPluginId -Version $RestartPluginVersion -SecondPluginId $RestartDependencyId -SecondVersion $RestartDependencyVersion -RetirementRecovery:([bool]$RecoverCoordinatedRetirement)
    }
    Write-Host 'TodoGraph preparation verified. Stopping application for ready host publication.'
    $stopAttempted = $true # Removal can already unregister tasks/terminate the process before throwing.
    & $removeScript -PreserveOpenCodeServer -SessionId $SessionId
    $applicationStopped = $true
    $apiPort = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 5207)
    try { $apiPort.Start(); $apiPort.Stop() } catch { throw 'Port 5207 is occupied by another process; it was left untouched.' }

    # No compilation after stop: publish only the already prepared host, never plugins.
    Write-Host 'TodoGraph host prepared. Publishing ready files during the application restart.'
    $hostDestination = Join-Path $repositoryRoot 'artifacts\todo-graph'
    [IO.Directory]::CreateDirectory($hostDestination) | Out-Null
    foreach ($entry in Get-ChildItem -LiteralPath $hostStage -Force) {
        Copy-Item -LiteralPath $entry.FullName -Destination $hostDestination -Recurse -Force
    }
    $apiDll = Join-Path $repositoryRoot 'artifacts\todo-graph\TodoGraph.Api.dll'
    if (-not (Test-Path -LiteralPath $apiDll)) { throw 'Published TodoGraph.Api.dll was not found.' }
    if ($ImportLegacyData) {
        if ($env:BOY_SCOUT_UPDATE_SESSION -ne $SessionId -or $env:BOY_SCOUT_VERIFY_SESSION -ne $SessionId -or $env:BOY_SCOUT_UPDATE_MODE -ne 'Exclusive' -or -not $applicationStopped) {
            throw 'Offline import requires confirmed application stop and both standard Exclusive update/build locks.'
        }
        # Host-owned short-lived admission; a CLI flag or manifest never grants archive access.
        # The held CreateNew file binds the exact operation, prepared identity and configured DB.
        $database = if ([string]::IsNullOrWhiteSpace($env:TODO_GRAPH_DB)) { Join-Path $env:LOCALAPPDATA 'todo-graph-v2\todo-graph.db' } else { [IO.Path]::GetFullPath($env:TODO_GRAPH_DB) }
        $admissionPath = Join-Path $transaction 'import-admission.json'
        $admission = $null
        try {
            $env:TODOGRAPH_IMPORT_ADMISSION_SECRET = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
            $admission = [IO.File]::Open($admissionPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
            $bytes = [Text.Encoding]::UTF8.GetBytes((([ordered]@{
                operationId = $ImportOperationId.ToString('D'); recipient = $preparedPlugin.Id; ownerProjectId = $preparedPlugin.ProjectId
                source = $ImportLegacyData; database = $database; packageDirectory = $preparedPlugin.Directory
                sessionId = $SessionId; processId = $PID; applicationStopped = $true; secret = $env:TODOGRAPH_IMPORT_ADMISSION_SECRET
            }) | ConvertTo-Json -Compress))
            $admission.Write($bytes, 0, $bytes.Length); $admission.Flush($true)
            & dotnet.exe $apiDll plugin-import prepare --source $ImportLegacyData --recipient $preparedPlugin.Id --operation-id $ImportOperationId.ToString('D') --database $database
            if ($LASTEXITCODE -ne 0) { throw "Explicit legacy import preparation failed. Source/partial snapshot and transaction retained: $transaction" }
        } finally {
            if ($null -ne $admission) { $admission.Dispose() }
            Remove-Item Env:TODOGRAPH_IMPORT_ADMISSION_SECRET -ErrorAction SilentlyContinue
        }
    }
    if ($null -ne $preparedRetirement) {
        if ($RecoverCoordinatedRetirement) { Restore-TodoGraphCoordinatedRetirement $preparedRetirement }
        else { Install-TodoGraphCoordinatedRetirement $preparedRetirement; $packageApplied = $true }
    } elseif ($RecoverPluginUpdate) {
        $preparedPlugin = Restore-TodoGraphPluginUpdate -JournalPath $RecoverPluginUpdate -ConfirmDataCompatible:$ConfirmPluginDataCompatible
    } elseif ($UpdatePlugin) {
        if ($RestartRecoveredPluginUpdate -ne [Guid]::Empty) { & $assertRestartRecovery $apiDll }
        Install-TodoGraphPreparedPluginUpdate $preparedPlugin
        $packageApplied = $true
    } elseif ($null -ne $preparedPlugin) { Install-TodoGraphPreparedPlugin $preparedPlugin }
    & (Join-Path $PSScriptRoot 'migrate-workshop.ps1') -RepositoryRoot $repositoryRoot
    if ($retirementRequested) {
        Set-TodoGraphRetirementExecutionPossible $preparedRetirement
    } elseif ($UpdatePlugin) {
        # DLLs can write databases outside their package tree as soon as host starts.
        # Persist that uncertainty BEFORE start: never infer rollback safety from package hashes.
        $preparedPlugin.ExecutionPossible = $true
        Save-TodoGraphPluginUpdate $preparedPlugin 'Starting'
    }
    $boundedLoggingStartedAfter = [datetime]::UtcNow
    & $startApplication
    & $waitApplication
    if ($null -ne $preparedPlugin) {
        $expectedLoadedVersion = if ($RecoverCoordinatedRetirement) { $preparedPlugin.PreviousVersion } else { $preparedPlugin.Version }
        $catalog = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/plugins' -TimeoutSec 10
        $loaded = @($catalog.plugins | Where-Object { $_.id -eq $preparedPlugin.Id })
        if (($UpdatePlugin -or $RecoverPluginUpdate -or $RecoverCoordinatedRetirement) -and $preparedPlugin.Disabled) {
            $disabled = @($catalog.errors | Where-Object { $_.id -eq $preparedPlugin.Id -and $_.state -eq 'Disabled' })
            $disk = [IO.File]::ReadAllText((Join-Path $preparedPlugin.Destination 'plugin.json')) | ConvertFrom-Json
            if ($loaded.Count -or $disabled.Count -ne 1 -or $disk.version -ne $expectedLoadedVersion) { throw 'Disabled updated plugin state/version was not confirmed.' }
        } elseif ($loaded.Count -ne 1 -or $loaded[0].version -ne $expectedLoadedVersion -or
            $loaded[0].ownerProjectId -ne $(if ($preparedPlugin.ProjectId) { $preparedPlugin.ProjectId.ToString() } else { $null })) {
            throw "Plugin '$($preparedPlugin.Id)' was not confirmed loaded with the requested version/ownership. Inspect /plugins; no installation success is claimed."
        }
        if ($UpdatePlugin) { Save-TodoGraphPluginUpdate $preparedPlugin 'Confirmed' }
        if ($retirementRequested) {
            if ((Test-Path -LiteralPath $preparedRetirement.Destination) -or @($catalog.plugins | Where-Object id -CEQ $preparedRetirement.Id).Count -or @($catalog.errors | Where-Object id -CEQ $preparedRetirement.Id).Count) { throw 'Retired participant remains in the active catalog; pair is not confirmed.' }
            Save-TodoGraphPluginUpdate $preparedRetirement 'Confirmed'
        }
    }
} catch {
    $failure = $_
    if ($restartAttempted -and -not $stopAttempted) {
        try { Undo-TodoGraphRestartAdmission -HostDll $restartHostDll -SessionId $SessionId -OperationId $RestartOperationId }
        catch { throw "Host was not stopped. Original failure: $($failure.Exception.Message) Restart admission needs addressed recovery: $($_.Exception.Message)" }
    }
    if ($stopAttempted -and -not $applicationStopped) {
        . (Join-Path $PSScriptRoot 'todograph-process-stop.ps1')
        try {
            Repair-TodoGraphInterruptedStop -Stop { & $removeScript -PreserveOpenCodeServer -SessionId $SessionId } `
                -Register $registerApplication -Start $startRegisteredApplication -WaitReady $waitApplication
        } catch {
            throw "Update failed before publish: $($failure.Exception.Message) Stop recovery needs attention: $($_.Exception.Message) Installed files were not replaced."
        }
        throw "Update was not performed: $($failure.Exception.Message) Stop was rechecked and the unchanged installed application is ready again."
    }
    # Keep the existing new-ID updater failure semantics unchanged. External replacement gains
    # guarded package recovery; it must never silently roll back data written by new code.
    if ($applicationStopped -and ($UpdatePlugin -or $RecoverPluginUpdate -or $RecoverCoordinatedRetirement)) {
        try {
            & $removeScript -PreserveOpenCodeServer -SessionId $SessionId
            if ($null -ne $preparedRetirement) {
                if ($preparedRetirement.ExecutionPossible -or $preparedPlugin.ExecutionPossible) { throw "New pair code may have executed. No automatic file rollback. Preserve original retirement journal '$($preparedRetirement.Journal)' and backups for an addressed data-compatible decision." }
                if ($packageApplied -or (Test-Path -LiteralPath $preparedRetirement.FencePath) -or (Test-Path -LiteralPath $preparedRetirement.FenceArchive)) { Restore-TodoGraphCoordinatedRetirement $preparedRetirement }
            } elseif ($UpdatePlugin -and $preparedPlugin.ExecutionPossible) {
                throw "New plugin code may have executed. Automatic code/data rollback is not authorized or provably safe. Inspect package-owned data/schema, then use -RecoverPluginUpdate '$($preparedPlugin.Journal)' -ConfirmPluginDataCompatible only after a compatibility decision."
            }
            if ($null -eq $preparedRetirement -and ($packageApplied -or ($UpdatePlugin -and ($preparedPlugin.State -in @('BackupMoved', 'Published', 'Confirmed') -or (Test-Path -LiteralPath $preparedPlugin.Backup))))) {
                $null = Restore-TodoGraphPluginUpdate -JournalPath $preparedPlugin.Journal
            }
            & $startApplication
            & $waitApplication
        } catch {
            throw "Update failed: $($failure.Exception.Message) Recovery/restart also needs attention: $($_.Exception.Message) Copies retained. Journal: $($preparedPlugin.Journal)"
        }
        throw "Update was not confirmed; the application was restarted (original package restored when safely possible). $($failure.Exception.Message) Journal: $($preparedPlugin.Journal)"
    }
    throw
}

if ($RemoveLegacyApiLog) {
    . (Join-Path $PSScriptRoot 'todograph-launcher-log.ps1')
    . (Join-Path $PSScriptRoot 'todograph-legacy-log-cleanup.ps1')
    Remove-TodoGraphLegacyApiLog -Directory (Get-TodoGraphLogDirectory) -StartedAfter $boundedLoggingStartedAfter
}
"Updated TodoGraph as administrator for $currentUser. API and UI are ready at http://127.0.0.1:5207."
