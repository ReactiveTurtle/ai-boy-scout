param(
    [Parameter(Mandatory=$true)][string]$SessionId,
    [Parameter(Mandatory=$true)][string]$MessageId,
    [Parameter(Mandatory=$true)][guid]$ProjectId,
    [Parameter(Mandatory=$true)][guid]$TaskId,
    [Parameter(Mandatory=$true)][guid]$RunId,
    [Parameter(Mandatory=$true)][guid]$ExecutionId,
    [string]$BaseUrl = 'http://127.0.0.1:5207'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
function Native([string]$Path) {
    $output = opencode api get $Path
    if ($LASTEXITCODE -ne 0) { throw "Native GET failed: $Path" }
    return ($output | ConvertFrom-Json)
}
$session = (Native "/api/session/$SessionId").data
$message = (Native "/api/session/$SessionId/message/$MessageId").data
if ($session.id -ne $SessionId -or $message.id -ne $MessageId -or $message.type -ne 'assistant') {
    throw 'The specified message/session identity does not match.'
}
$tool = @($message.content | Where-Object {
    $_.type -eq 'tool' -and $_.name -eq 'execute' -and $_.state.status -eq 'completed' -and
    $_.state.input.code -eq "return search({namespace:'tl_browser_playwright',limit:100});"
})
if ($tool.Count -ne 1) { throw 'No unique completed Playwright catalog lookup in the actual task session.' }
$catalog = @($tool[0].state.content | Where-Object type -eq 'text' | ForEach-Object { $_.text | ConvertFrom-Json })
if ($catalog.Count -ne 1) { throw 'Expected one native catalog response.' }
$paths = @($catalog[0].items | ForEach-Object path)
if ($paths.Count -eq 0 -or @($paths | Where-Object { -not $_.StartsWith('tools.tl_browser_playwright.') }).Count -gt 0) {
    throw 'The task session catalog does not contain actual Playwright tool schemas.'
}
$directory = $session.location.directory
$servers = Native ('/api/mcp?location[directory]=' + [uri]::EscapeDataString($directory))
if (($servers.data | Where-Object name -eq 'tl_browser_playwright').status.status -ne 'connected') {
    throw 'Playwright is no longer connected in the actual session Location.'
}
$run = Invoke-RestMethod "$BaseUrl/api/projects/$ProjectId/tasks/$TaskId/process-run" -TimeoutSec 20
if ($run.id -ne $RunId.ToString() -or $run.currentStageExecutionId -ne $ExecutionId.ToString() -or
    -not @($run.stageExecutions | Where-Object { $_.executionId -eq $ExecutionId.ToString() -and $_.chatUrl -eq "/api/opencode/chat/$SessionId" }).Count) {
    throw 'The original task execution/session binding changed.'
}
$root = Join-Path 'artifacts/inbox-integration' ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
[pscustomobject]@{
    status = 'PASS'; sourceSessionId = $SessionId; sourceMessageId = $MessageId; directory = $directory;
    projectId = $ProjectId; taskId = $TaskId; runId = $RunId; executionId = $ExecutionId;
    runStatus = $run.status; toolCount = $paths.Count; paths = $paths;
    note = 'Read-only verification of a completed catalog lookup performed by the original task session. No permission, browser, task control, or source session writes by this verifier. No E2E/runtime success claimed.'
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 (Join-Path $root 'task-mcp-discovery.json')
Write-Host "PASS: original task session returned $($paths.Count) Playwright tool schemas; original run/execution/session retained, task status=$($run.status)."
Write-Host "Evidence: $root"
