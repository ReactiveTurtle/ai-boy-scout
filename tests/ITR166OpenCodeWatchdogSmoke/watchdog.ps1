param([Parameter(Mandatory = $true)][string]$Repository)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.' }
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([System.Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'This Windows lifecycle probe requires an elevated verification shell.' }
$identity.Dispose()

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class WatchdogProcessProbe {
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);
    public static void Suspend(int pid, bool resume) {
        var process = OpenProcess(0x0800, false, pid);
        if (process == IntPtr.Zero) throw new Win32Exception();
        try {
            var status = resume ? NtResumeProcess(process) : NtSuspendProcess(process);
            if (status != 0) throw new Exception("Process probe status " + status.ToString("x8"));
        } finally { CloseHandle(process); }
    }
}
'@

$root = Join-Path $Repository "artifacts\itr166-watchdog-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $root | Out-Null
$data = Join-Path $root 'data'
$recordPath = Join-Path $data 'todo-graph-v2\opencode-server.json'
$historyPath = Join-Path $data 'todo-graph-v2\opencode-recovery.json'
$logPath = Join-Path $data 'todo-graph-v2\logs\opencode-watchdog.log'
$launchers = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()
$servers = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()
$api = $null
$suspended = $null

function Free-Port {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop(); return $port
}
function Start-TestProcess([string]$File, [string]$Arguments, [hashtable]$Environment) {
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $File; $start.Arguments = $Arguments; $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    foreach ($key in $Environment.Keys) { $start.EnvironmentVariables[$key] = $Environment[$key] }
    $process = [System.Diagnostics.Process]::Start($start)
    $null = $process.StandardOutput.ReadToEndAsync(); $null = $process.StandardError.ReadToEndAsync()
    return $process
}
function Wait-Condition([scriptblock]$Condition, [int]$Seconds, [string]$Failure) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Condition)) {
        if ($clock.Elapsed.TotalSeconds -gt $Seconds) { throw $Failure }
        Start-Sleep -Milliseconds 200
    }
}
function Read-Identity {
    try { return Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { return $null }
}
function Healthy([string]$Uri) {
    try { return (Invoke-RestMethod -Uri $Uri -TimeoutSec 1).healthy -eq $true } catch { return $false }
}
function Stop-TestProcess($Process) {
    if ($Process -and -not $Process.HasExited) { $Process.Kill(); $Process.WaitForExit(10000) | Out-Null }
}
function Check-Api {
    if ($api.HasExited -or (Invoke-RestMethod -Uri "http://127.0.0.1:$apiPort/api/health" -TimeoutSec 3).status -ne 'ok') { throw 'API was interrupted during server recovery.' }
}

try {
    $port = Free-Port
    if ($port -eq 4096) { throw 'Do not use the live OpenCode port.' }
    $runner = Join-Path $Repository 'scripts\run-todograph-opencode-background.ps1'
    $environment = @{ LOCALAPPDATA = $data; OPENCODE_DB = (Join-Path $root 'server.db') }
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$runner`" -Port $port"
    $launcher = Start-TestProcess 'powershell.exe' $arguments $environment; $launchers.Add($launcher)
    $healthUri = "http://127.0.0.1:$port/global/health"
    Wait-Condition { $row = Read-Identity; $row -and (Healthy $healthUri) } 45 'Test server did not start.'
    $originalPid = (Read-Identity).processId
    $server = [Diagnostics.Process]::GetProcessById($originalPid); $servers.Add($server)

    # Store data in the isolated OpenCode DB, with no model prompt or tool execution.
    $query = '?directory=' + [Uri]::EscapeDataString($root)
    $session = Invoke-RestMethod -Uri "http://127.0.0.1:$port/session$query" -Method Post -ContentType 'application/json' `
        -Body '{"title":"Isolated watchdog persistence probe"}' -TimeoutSec 30
    Invoke-RestMethod -Uri "http://127.0.0.1:$port/session/$($session.id)/message$query" -Method Post -ContentType 'application/json' `
        -Body '{"noReply":true,"parts":[{"type":"text","text":"Watchdog persistence marker"}]}' -TimeoutSec 30 | Out-Null

    $apiPort = Free-Port
    $dll = Join-Path $Repository 'artifacts\todo-graph\TodoGraph.Api.dll'
    $api = Start-TestProcess 'dotnet.exe' "`"$dll`" --contentRoot `"$root`" --urls http://127.0.0.1:$apiPort" @{
        TODO_GRAPH_DB = (Join-Path $root 'api.db'); OpenCode__Port = $port.ToString(); OpenCode__RequestTimeoutSeconds = '1'; Logging__LogLevel__Default = 'Error'
    }
    Wait-Condition { try { (Invoke-RestMethod "http://127.0.0.1:$apiPort/api/health" -TimeoutSec 1).status -eq 'ok' } catch { $false } } 30 'Isolated API did not become ready.'
    $apiId = $api.Id

    [WatchdogProcessProbe]::Suspend($originalPid, $false); $suspended = $server
    Start-Sleep -Seconds 20
    [WatchdogProcessProbe]::Suspend($originalPid, $true); $suspended = $null
    Wait-Condition { Healthy $healthUri } 15 'Transient stall did not recover.'
    Wait-Condition { (Get-Content -LiteralPath $logPath -Raw -Encoding UTF8) -like '*outage timer reset*' } 15 'A healthy probe did not reset the outage timer.'
    if ((Read-Identity).processId -ne $originalPid -or (Test-Path -LiteralPath $historyPath)) { throw 'A short stall triggered automatic restart.' }
    Check-Api
    'PASS: a twenty-second stall kept the original server PID and reset the outage window after health returned.'

    [WatchdogProcessProbe]::Suspend($originalPid, $false); $suspended = $server
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Wait-Condition { $row = Read-Identity; $row -and $row.processId -ne $originalPid } 100 'Continuous stall did not trigger automatic recovery.'
    $suspended = $null
    $newPid = (Read-Identity).processId
    $replacement = [Diagnostics.Process]::GetProcessById($newPid); $servers.Add($replacement)
    Wait-Condition { Healthy $healthUri } 40 'Replacement server did not become healthy.'
    if ($clock.Elapsed.TotalSeconds -lt 55) { throw 'Recovery fired before the continuous-failure grace window.' }
    $metadata = Invoke-RestMethod -Uri "http://127.0.0.1:$port/session/$($session.id)$query" -TimeoutSec 30
    $messages = Invoke-RestMethod -Uri "http://127.0.0.1:$port/session/$($session.id)/message$query" -TimeoutSec 30
    if ($metadata.id -ne $session.id -or ($messages | ConvertTo-Json -Depth 10) -notlike '*Watchdog persistence marker*') { throw 'Server recovery lost persisted session/message data.' }
    Check-Api
    if ($api.Id -ne $apiId -or @( (Get-Content $historyPath -Raw -Encoding UTF8 | ConvertFrom-Json).restarts ).Count -ne 1) { throw 'API changed or recovery attempt was not persisted once.' }
    "PASS: continuous stall recovered automatically after $([int]$clock.Elapsed.TotalSeconds)s; old PID=$originalPid, new PID=$newPid; API PID=$apiId unchanged and original chat/message readable."

    # Restart the monitor with a persisted exhausted budget; a cold monitor must not reset it.
    Stop-TestProcess $launcher
    $now = [DateTimeOffset]::UtcNow
    @{ restarts = @($now.AddMinutes(-5).ToString('o'), $now.AddMinutes(-4).ToString('o'), $now.AddMinutes(-3).ToString('o')) } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $historyPath -Encoding UTF8
    $monitor = Start-TestProcess 'powershell.exe' $arguments $environment; $launchers.Add($monitor)
    Wait-Condition { (Get-Content $logPath -Raw -Encoding UTF8) -like "*Monitoring existing PID $newPid*" } 30 'Replacement monitor did not adopt the existing server.'
    [WatchdogProcessProbe]::Suspend($newPid, $false); $suspended = $replacement
    Wait-Condition { (Get-Content $logPath -Raw -Encoding UTF8) -like '*Automatic recovery deferred*' } 100 'Persisted three-attempt budget was not enforced.'
    if ((Read-Identity).processId -ne $newPid -or $replacement.HasExited) { throw 'Exhausted recovery budget still replaced the server.' }
    [WatchdogProcessProbe]::Suspend($newPid, $true); $suspended = $null
    Wait-Condition { Healthy $healthUri } 15 'Budget-limited test server did not recover after resume.'
    Check-Api
    'PASS: persisted three-attempt/fifteen-minute budget survives launcher replacement, defers another recovery and preserves the API.'
} catch {
    if (Test-Path $logPath) { [Console]::Error.WriteLine([IO.File]::ReadAllText($logPath)) }
    throw
} finally {
    if ($suspended -and -not $suspended.HasExited) { try { [WatchdogProcessProbe]::Suspend($suspended.Id, $true) } catch { } }
    foreach ($launcher in $launchers) { Stop-TestProcess $launcher; $launcher.Dispose() }
    foreach ($server in $servers) {
        if (-not $server.HasExited) { & taskkill.exe /PID $server.Id /T /F | Out-Null; $server.WaitForExit(10000) | Out-Null }
        $server.Dispose()
    }
    Stop-TestProcess $api; if ($api) { $api.Dispose() }
    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        try { [IO.Directory]::Delete($root, $true); break }
        catch { if ($attempt -eq 9) { throw }; Start-Sleep -Milliseconds 300 }
    }
}
