param(
    [switch]$PreserveOpenCodeServer,
    [ValidatePattern('^[a-zA-Z0-9_.:-]+$')]
    [string]$SessionId = "local-remove-$([Guid]::NewGuid().ToString('N'))"
)

$ErrorActionPreference = "Stop"
if ($env:BOY_SCOUT_UPDATE_SESSION -and $env:BOY_SCOUT_UPDATE_MODE -eq 'Shared') {
    throw 'Stopping/removing the host requires Exclusive deployment admission; Shared must not terminate active workshop tools.'
}
if ($env:BOY_SCOUT_VERIFY_SESSION -and -not $env:BOY_SCOUT_UPDATE_SESSION) {
    throw "Run removal outside invoke-verify; it acquires the update lock first."
}

. (Join-Path $PSScriptRoot "todograph-administrator.ps1")
$elevationArguments = @("-SessionId `"$SessionId`"")
if ($PreserveOpenCodeServer) { $elevationArguments += "-PreserveOpenCodeServer" }
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments $elevationArguments

if (-not $env:BOY_SCOUT_UPDATE_SESSION) {
    $command = "& './scripts/remove-todograph-autostart.ps1' -SessionId '$SessionId'"
    if ($PreserveOpenCodeServer) { $command += ' -PreserveOpenCodeServer' }
    & (Join-Path $PSScriptRoot 'invoke-update.ps1') -SessionId $SessionId -Command $command
    exit $LASTEXITCODE
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$apiDebugApp = Join-Path $repositoryRoot "src\AppHost\bin\Debug\net10.0\TodoGraph.Api.exe"
$apiLegacyDebugApp = Join-Path $repositoryRoot "src\TodoGraph.Api\bin\Debug\net10.0\TodoGraph.Api.exe"
$apiPublishedDll = Join-Path $repositoryRoot "artifacts\todo-graph-api\TodoGraph.Api.dll"
$apiBuiltDll = Join-Path $repositoryRoot "artifacts\todo-graph\TodoGraph.Api.dll"
$apiProject = Join-Path $repositoryRoot "src\AppHost\AppHost.csproj"
$apiLegacyProject = Join-Path $repositoryRoot "src\TodoGraph.Api\TodoGraph.Api.csproj"
$webAppRoot = Join-Path $repositoryRoot "src\TodoGraph.WebApp\node_modules"
$apiProcessIds = [System.Collections.Generic.HashSet[int]]::new()
. (Join-Path $PSScriptRoot 'todograph-opencode.ps1')
if (-not $PreserveOpenCodeServer) {
    Remove-TodoGraphLegacyOpenCode -RepositoryRoot $repositoryRoot
}

foreach ($process in Get-CimInstance Win32_Process) {
    $commandLine = $process.CommandLine
    if ([string]::IsNullOrWhiteSpace($commandLine)) { continue }
    $isTodoGraphApi =
        ($process.Name -ieq "TodoGraph.Api.exe" -and ($commandLine.IndexOf($apiDebugApp, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $commandLine.IndexOf($apiLegacyDebugApp, [StringComparison]::OrdinalIgnoreCase) -ge 0)) -or
        ($process.Name -ieq "dotnet.exe" -and (
            $commandLine.IndexOf($apiPublishedDll, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $commandLine.IndexOf($apiBuiltDll, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $commandLine.IndexOf($apiProject, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $commandLine.IndexOf($apiLegacyProject, [StringComparison]::OrdinalIgnoreCase) -ge 0))
    if ($isTodoGraphApi) { $apiProcessIds.Add([int]$process.ProcessId) | Out-Null }
}

$taskNames = @('TodoGraph.Api', 'TodoGraph.WebApp')
foreach ($taskName in $taskNames) {
    $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($null -eq $task) { continue }

    if ($task.State -eq "Running") {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    }
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

$targets = [System.Collections.Generic.List[object]]::new()

foreach ($process in Get-CimInstance Win32_Process) {
    $commandLine = $process.CommandLine
    if ([string]::IsNullOrWhiteSpace($commandLine)) { continue }

    $isTodoGraphApi =
        ($process.Name -ieq "TodoGraph.Api.exe" -and ($commandLine.IndexOf($apiDebugApp, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $commandLine.IndexOf($apiLegacyDebugApp, [StringComparison]::OrdinalIgnoreCase) -ge 0)) -or
        ($process.Name -ieq "dotnet.exe" -and (
            $commandLine.IndexOf($apiPublishedDll, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $commandLine.IndexOf($apiBuiltDll, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $commandLine.IndexOf($apiProject, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $commandLine.IndexOf($apiLegacyProject, [StringComparison]::OrdinalIgnoreCase) -ge 0))
    $isTodoGraphWebApp = $process.Name -ieq "node.exe" -and
        $commandLine.IndexOf($webAppRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
        $commandLine.IndexOf("ng.js", [StringComparison]::OrdinalIgnoreCase) -ge 0

    if ($isTodoGraphApi -or $isTodoGraphWebApp) {
        $targets.Add([PSCustomObject]@{ ProcessId = [int]$process.ProcessId; CreationDate = $process.CreationDate })
    }
}

. (Join-Path $PSScriptRoot 'todograph-process-stop.ps1')
Stop-TodoGraphOwnedProcesses -Targets $targets.ToArray()

"Removed the TodoGraph background startup tasks."
