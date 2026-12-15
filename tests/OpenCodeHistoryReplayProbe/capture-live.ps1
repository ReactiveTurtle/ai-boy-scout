param(
    [Parameter(Mandatory=$true)][string]$Root,
    [int]$Seconds=180
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not (Test-Path -LiteralPath (Split-Path -Parent $Root))) { throw 'Capture parent is missing.' }
if (Test-Path -LiteralPath $Root) { throw 'Use a new capture directory.' }
[System.IO.Directory]::CreateDirectory($Root) | Out-Null
$session = 'opencode-afd-9f7c-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$trace = Join-Path $Root 'sockets.etl'
$started = $false
try {
    & logman.exe start $session -ets -o $trace -p 'Microsoft-Windows-Winsock-AFD' '0xffffffffffffffff' 5 -bs 64 -nb 8 64 -f bincirc -max 64
    if ($LASTEXITCODE -ne 0) { throw 'Could not start the owned ETW session.' }
    $started = $true
    & python.exe tests/OpenCodeHistoryReplayProbe/live_probe.py --root $Root --seconds $Seconds
    if ($LASTEXITCODE -ne 0) { throw 'Live probe failed.' }
} finally {
    if ($started) {
        & logman.exe stop $session -ets
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not stop own ETW session $session." }
    }
}

# Decode ETW metadata, not packet contents. Preserve exact field names and endpoints.
$metadata = [System.IO.File]::ReadAllText((Join-Path $Root 'probe-meta.json')) | ConvertFrom-Json
$processIds = @($metadata.server_pids) + @($metadata.probe_pid)
$writer = [System.IO.StreamWriter]::new((Join-Path $Root 'socket-events.jsonl'), $false, [System.Text.UTF8Encoding]::new($false))
$total = 0
$kept = 0
try {
    Get-WinEvent -Path $trace -Oldest | ForEach-Object {
        $total++
        $event = $_
        $xml = [xml]$event.ToXml()
        $data = @{}
        foreach ($field in $xml.Event.EventData.Data) { $data[$field.Name] = [string]$field.'#text' }
        $payloadProcess = 0L
        if ($data.ContainsKey('Process')) {
            try { $payloadProcess = [Convert]::ToInt64($data['Process'], $(if ($data['Process'].StartsWith('0x')) { 16 } else { 10 })) } catch { }
        }
        if ($event.ProcessId -in $processIds -or $payloadProcess -in $processIds) {
            $kept++
            $writer.WriteLine((@{time=$event.TimeCreated.ToUniversalTime().ToString('o'); id=$event.Id; pid=$event.ProcessId; tid=$event.ThreadId; provider=$event.ProviderName; data=$data} | ConvertTo-Json -Depth 8 -Compress))
        }
    }
} finally { $writer.Dispose() }
@{events=$total; retained=$kept; serverPids=@($metadata.server_pids); probePid=$metadata.probe_pid; trace=$trace} | ConvertTo-Json -Compress
