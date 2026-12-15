param()
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Real installed OpenCode, but only fresh owned locations, no native sessions,
# prompts, global configuration writes, real-location eviction or process kills.
$root = Join-Path (Get-Location) ('artifacts/worktree-locking-processes/location-' + [Guid]::NewGuid().ToString('N'))
$fixture = Join-Path $env:LOCALAPPDATA ('Temp/opencode/worktree-location-' + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $fixture 'disposable-target'
$sibling = Join-Path $fixture 'independent-sibling'
New-Item -ItemType Directory -Path $root, $target, $sibling -Force | Out-Null
$opencode = (Get-Command opencode -ErrorAction Stop).Source
function Api([string]$method, [string]$path) {
    $value = & $opencode api $method $path
    if ($LASTEXITCODE -ne 0) { throw "OpenCode API failed: $method $path" }
    return $value
}
function Query([string]$path) { return '?location[directory]=' + [Uri]::EscapeDataString($path) }
function Children([int]$parent) {
    $ids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$parent AND Name='dotnet.exe'" | Select-Object -ExpandProperty ProcessId)
    if ($ids.Count -eq 0) { return @() }
    $json = & "$PSScriptRoot/inspect-process-cwd.ps1" -ProcessIds $ids
    $parsed = ConvertFrom-Json -InputObject ($json -join [Environment]::NewLine)
    foreach ($entry in $parsed) { Write-Output $entry }
}
function WaitExited([int]$processId) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
        if ([DateTime]::UtcNow -ge $deadline) { throw "Owned MCP $processId did not exit within 15 seconds." }
        Start-Sleep -Milliseconds 100
    }
}
$loaded = @()
try {
    $info = Api 'get' '/api/info' | ConvertFrom-Json
    $serverPid = [int]$info.pid
    if ($serverPid -le 4) { throw 'No server PID.' }
    $serverStart = (Get-Process -Id $serverPid).StartTime.ToUniversalTime()
    $targetMcp = Api 'get' ('/api/mcp' + (Query $target)) | ConvertFrom-Json
    $loaded += $target
    $siblingMcp = Api 'get' ('/api/mcp' + (Query $sibling)) | ConvertFrom-Json
    $loaded += $sibling
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $children = @(Children $serverPid)
        $targetChild = @($children | Where-Object { $_.WorkingDirectory -and $_.WorkingDirectory.TrimEnd('\') -eq $target })
        $siblingChild = @($children | Where-Object { $_.WorkingDirectory -and $_.WorkingDirectory.TrimEnd('\') -eq $sibling })
        if ($targetChild.Count -eq 1 -and $siblingChild.Count -eq 1) { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    [pscustomobject]@{ target = $target; sibling = $sibling; targetMcp = $targetMcp; siblingMcp = $siblingMcp; children = $children } | ConvertTo-Json -Depth 9 | Set-Content -Encoding UTF8 (Join-Path $root 'before.json')
    if ($targetChild.Count -ne 1 -or $siblingChild.Count -ne 1) { throw 'Expected exact one configured dotnet MCP per owned location.' }
    $blocked = $false
    try { [IO.Directory]::Delete($target, $false) }
    catch [IO.IOException] { $blocked = $true }
    if (-not $blocked) { throw 'Did not reproduce empty-directory deletion failure.' }
    Api 'post' ('/api/experimental/mcp/boy-scout/disconnect' + (Query $target)) | Out-Null
    WaitExited ([int]$targetChild[0].Pid)
    $targetGone = -not (Get-Process -Id $targetChild[0].Pid -ErrorAction SilentlyContinue)
    $removedAfterDisconnect = $false
    try { [IO.Directory]::Delete($target, $false); $removedAfterDisconnect = $true }
    catch [IO.IOException] { }
    Api 'delete' ('/api/debug/location' + (Query $target)) | Out-Null
    $loaded = @($loaded | Where-Object { $_ -ne $target })
    if (-not $removedAfterDisconnect) { [IO.Directory]::Delete($target, $false) }
    if (Test-Path -LiteralPath $target) { throw 'Owned folder still exists after eviction.' }
    $after = Api 'get' ('/api/mcp' + (Query $sibling)) | ConvertFrom-Json
    $sameServer = (Get-Process -Id $serverPid).StartTime.ToUniversalTime() -eq $serverStart
    $sameSibling = (Get-Process -Id $siblingChild[0].Pid).StartTime.ToUniversalTime().ToFileTimeUtc() -eq $siblingChild[0].CreationFileTime
    if (-not $sameServer -or -not $sameSibling) { throw 'Independent sibling MCP or shared service changed.' }
    $result = [pscustomobject]@{
        passed = $true; target = $target; sibling = $sibling; serverPid = $serverPid
        targetMcpPid = $targetChild[0].Pid; siblingMcpPid = $siblingChild[0].Pid
        emptyDeletionBlockedBefore = $blocked; targetMcpExited = $targetGone; folderRemovedAfterEvict = $true
        folderRemovedAfterMcpDisconnect = $removedAfterDisconnect
        sharedServiceUnchanged = $sameServer; independentMcpUnchanged = $sameSibling
        targetMcp = $targetMcp; siblingMcp = $after
        limitations = 'Owned idle locations only; no active sessions/clients reloading target, no real worktree action.'
    }
    $result | ConvertTo-Json -Depth 9 | Set-Content -Encoding UTF8 (Join-Path $root 'result.json')
    Write-Output "PASS empty folder blocked by location MCP, exact-location eviction releases folder; shared service and sibling MCP unchanged. $root/result.json"
}
finally {
    foreach ($location in $loaded) { Api 'delete' ('/api/debug/location' + (Query $location)) | Out-Null }
    if ($siblingChild -and $siblingChild.Count -eq 1) { WaitExited ([int]$siblingChild[0].Pid) }
    foreach ($path in @($target, $sibling)) { if (Test-Path -LiteralPath $path) { [IO.Directory]::Delete($path, $false) } }
    if (Test-Path -LiteralPath $fixture) { [IO.Directory]::Delete($fixture, $false) }
}
