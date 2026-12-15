param([ValidateRange(1, 65535)][int]$Port = 4096)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'todograph-administrator.ps1')
Invoke-TodoGraphAdministrator -ScriptPath $PSCommandPath -ScriptArguments @('-Port', $Port.ToString())
. (Join-Path $PSScriptRoot 'todograph-opencode.ps1')

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$dataDirectory = Join-Path $env:LOCALAPPDATA 'todo-graph-v2'
$logDirectory = Join-Path $dataDirectory 'logs'
$logFile = Join-Path $logDirectory 'opencode-watchdog.log'
$identityPath = Join-Path $dataDirectory 'opencode-server.json'
$recoveryPath = Join-Path $dataDirectory 'opencode-recovery.json'
New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null

function Write-Lifecycle([string]$Message) {
    "[$([DateTimeOffset]::UtcNow.ToString('o'))] $Message" | Add-Content -LiteralPath $logFile -Encoding UTF8
}

function Save-Identity($Server) {
    @{ repositoryRoot = $repositoryRoot; processId = $Server.ProcessId; creationTime = $Server.CreationDate.ToUniversalTime().ToString('o') } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $identityPath -Encoding UTF8
}

function Start-IndependentServer {
    if (Get-TodoGraphOpenCodeProcess -Port $Port) { throw 'Listener ownership changed before launch; it was left untouched.' }
    $executable = (Get-Command opencode.exe -ErrorAction Stop).Source
    foreach ($name in @('opencode.stdout.log', 'opencode.stderr.log')) {
        $path = Join-Path $logDirectory $name
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination "$path.previous" -Force }
    }
    Write-Lifecycle "Starting independent OpenCode on port $Port."
    $script:child = Start-Process -FilePath $executable -ArgumentList @('serve', '--hostname', '127.0.0.1', '--port', $Port.ToString()) `
        -WorkingDirectory $repositoryRoot -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $logDirectory 'opencode.stdout.log') `
        -RedirectStandardError (Join-Path $logDirectory 'opencode.stderr.log')
    $server = Get-CimInstance Win32_Process -Filter "ProcessId = $($script:child.Id)"
    if (-not $server) { throw 'Independent OpenCode exited before its identity could be recorded.' }
    Save-Identity $server
    Write-Lifecycle "Started PID $($server.ProcessId), created $($server.CreationDate.ToUniversalTime().ToString('o'))."
    return $server
}

$history = @()
if (Test-Path -LiteralPath $recoveryPath) {
    $record = Get-Content -LiteralPath $recoveryPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $history = @($record.restarts | ForEach-Object { [DateTimeOffset]::Parse($_) })
}
$script:child = $null
$server = Get-TodoGraphOpenCodeProcess -Port $Port
if ($server) {
    if (-not (Test-TodoGraphProcessElevated -ProcessId $server.ProcessId)) { throw 'Existing OpenCode is not elevated; it was left untouched.' }
    Save-Identity $server
    Write-Lifecycle "Monitoring existing PID $($server.ProcessId) on port $Port without restarting it."
} else { $server = Start-IndependentServer }

$unavailableSince = $null
$deferred = $false
try {
    while ($true) {
        $current = Get-CimInstance Win32_Process -Filter "ProcessId = $($server.ProcessId)"
        $reason = 'process exited'
        if ($current) {
            if ($current.CreationDate -ne $server.CreationDate -or $current.CommandLine -ne $server.CommandLine) {
                throw 'Monitored PID was reused or changed; the process was left untouched.'
            }
            $probeStarted = [DateTimeOffset]::UtcNow
            $healthy = $false
            try {
                $healthy = (Invoke-RestMethod -Uri "http://127.0.0.1:$Port/global/health" -TimeoutSec 3).healthy -eq $true
            } catch { }
            if ($healthy) {
                if ($null -ne $unavailableSince) { Write-Lifecycle "HTTP health restored for PID $($server.ProcessId); outage timer reset." }
                $unavailableSince = $null; $deferred = $false
                Start-Sleep -Seconds 5
                continue
            }
            if ($null -eq $unavailableSince) {
                $unavailableSince = $probeStarted
                Write-Lifecycle "HTTP health unavailable for PID $($server.ProcessId); starting a 60-second recovery window."
            }
            if (([DateTimeOffset]::UtcNow - $unavailableSince).TotalSeconds -lt 60) { Start-Sleep -Seconds 5; continue }
            $reason = 'HTTP health continuously unavailable for at least 60 seconds'
        }

        $now = [DateTimeOffset]::UtcNow
        $history = @($history | Where-Object { $_ -gt $now.AddMinutes(-15) })
        $coolingDown = $history.Count -gt 0 -and ($now - $history[-1]).TotalMinutes -lt 2
        if ($history.Count -ge 3 -or $coolingDown) {
            if (-not $deferred) { Write-Lifecycle "Automatic recovery deferred for PID $($server.ProcessId): attempts=$($history.Count)/3 in 15 minutes; minimum interval=2 minutes; reason=$reason." }
            $deferred = $true
            Start-Sleep -Seconds 5
            continue
        }

        # Persist the attempt before touching a process. A launcher restart must not erase the budget.
        $history += $now
        @{ restarts = @($history | ForEach-Object { $_.ToUniversalTime().ToString('o') }) } |
            ConvertTo-Json -Compress | Set-Content -LiteralPath $recoveryPath -Encoding UTF8
        Write-Lifecycle "Automatic recovery attempt $($history.Count)/3: PID $($server.ProcessId); reason=$reason. Saved chats are retained; no prompt is sent."
        $target = Get-CimInstance Win32_Process -Filter "ProcessId = $($server.ProcessId)"
        if ($target) {
            if ($target.CreationDate -ne $server.CreationDate -or $target.CommandLine -ne $server.CommandLine) {
                throw 'Server identity changed before recovery; the process was left untouched.'
            }
            & taskkill.exe /PID $server.ProcessId /T /F | Out-Null
            Wait-Process -Id $server.ProcessId -Timeout 15 -ErrorAction SilentlyContinue
            if (Get-Process -Id $server.ProcessId -ErrorAction SilentlyContinue) { throw 'Owned server did not exit; replacement was not started.' }
        }
        if ($script:child) { $script:child.Dispose(); $script:child = $null }
        $server = Start-IndependentServer
        $unavailableSince = $null; $deferred = $false
    }
} catch {
    Write-Lifecycle "Launcher stopped after error: $($_.Exception.GetType().Name). Check server identity and the dedicated output logs."
    throw
} finally { if ($script:child) { $script:child.Dispose() } }
