# Shared ownership checks for the independent OpenCode launcher and installation/removal.
function Remove-TodoGraphLegacyOpenCode {
    param([Parameter(Mandatory = $true)][string]$RepositoryRoot)

    $task = Get-ScheduledTask -TaskName 'TodoGraph.OpenCode' -ErrorAction SilentlyContinue
    if (-not $task) { return }
    # The ownership helper checks the exact runner path, listener command and saved creation time.
    $legacy = Get-TodoGraphManagedOpenCodeProcess -RepositoryRoot $RepositoryRoot
    if ($task.State -eq 'Running') { Stop-ScheduledTask -TaskName 'TodoGraph.OpenCode' }
    Unregister-ScheduledTask -TaskName 'TodoGraph.OpenCode' -Confirm:$false
    if ($legacy) {
        $current = Get-CimInstance Win32_Process -Filter "ProcessId = $($legacy.ProcessId)"
        if ($current) {
            if ($current.CreationDate -ne $legacy.CreationDate -or $current.CommandLine -ne $legacy.CommandLine) {
                throw 'Legacy OpenCode identity changed; the replacement process was left untouched.'
            }
            & taskkill.exe /PID $legacy.ProcessId /T /F | Out-Null
            if ($LASTEXITCODE -ne 0 -and (Get-Process -Id $legacy.ProcessId -ErrorAction SilentlyContinue)) {
                throw 'Could not stop the verified legacy OpenCode server.'
            }
        }
    }
    'Retired the TodoGraph-owned v1 watchdog; the native shared OpenCode service was left untouched.'
}

function Get-TodoGraphOpenCodeProcess {
    param([int]$Port = 4096)

    $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue)
    $owners = @($listeners | ForEach-Object { $_.OwningProcess } | Sort-Object -Unique)
    if ($owners.Count -eq 0) { return $null }
    if ($owners.Count -ne 1) { throw "Port $Port has unexpected listener owners; they were left untouched." }
    $process = Get-CimInstance Win32_Process -Filter "ProcessId = $($owners[0])"
    $portPattern = [Regex]::Escape($Port.ToString())
    if (-not $process -or $process.Name -ine 'opencode.exe' -or
        $process.CommandLine -notmatch "(?:^|\s)serve\s+--hostname\s+127\.0\.0\.1\s+--port\s+$portPattern(?:\s|$)") {
        throw "Port $Port is occupied by an unexpected process; it was left untouched."
    }
    return $process
}

function Get-TodoGraphManagedOpenCodeProcess {
    param([Parameter(Mandatory = $true)][string]$RepositoryRoot)

    $task = Get-ScheduledTask -TaskName 'TodoGraph.OpenCode' -ErrorAction SilentlyContinue
    if (-not $task) { return $null }
    $runner = Join-Path $RepositoryRoot 'scripts\run-todograph-opencode-background.ps1'
    if ($task.Actions.Arguments -notlike "*$runner*") {
        throw 'TodoGraph.OpenCode belongs to another installation; it was left untouched.'
    }
    $process = Get-TodoGraphOpenCodeProcess
    if (-not $process) { return $null }
    $recordPath = Join-Path $env:LOCALAPPDATA 'todo-graph-v2\opencode-server.json'
    if (-not (Test-Path -LiteralPath $recordPath)) { throw 'Managed OpenCode identity is missing; the listener was left untouched.' }
    $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
    if ($record.repositoryRoot -ne $RepositoryRoot -or $record.processId -ne $process.ProcessId -or
        $record.creationTime -ne $process.CreationDate.ToUniversalTime().ToString('o')) {
        throw 'Managed OpenCode identity changed; the listener was left untouched.'
    }
    return $process
}
