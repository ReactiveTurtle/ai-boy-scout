param([int]$ExpectedSharedPid = 4936)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
$stateHome = if ($env:XDG_STATE_HOME) { $env:XDG_STATE_HOME } else { Join-Path $env:USERPROFILE '.local\state' }
$registration = Get-Content (Join-Path $stateHome 'opencode\service.json') -Raw | ConvertFrom-Json
if ($registration.pid -ne $ExpectedSharedPid -or -not (Get-Process -Id $ExpectedSharedPid -ErrorAction SilentlyContinue)) { throw 'Shared service identity changed.' }
if (Get-ScheduledTask -TaskName 'TodoGraph.OpenCode' -ErrorAction SilentlyContinue) { throw 'Legacy watchdog task still exists.' }
$base = 'http://127.0.0.1:5207'
$health = Invoke-RestMethod "$base/api/health" -TimeoutSec 10
if ($health.status -ne 'ok') { throw 'TodoGraph API unhealthy.' }
$page = Invoke-WebRequest "$base/" -UseBasicParsing -TimeoutSec 10
if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'app-root') { throw 'Published UI unavailable.' }
$models = Invoke-RestMethod "$base/api/opencode/models" -TimeoutSec 15
if (-not ($models | Where-Object { $_.id -eq 'openai/gpt-6.1-sol' })) { throw 'Native model catalog unavailable through the deployed API.' }
$inbox = Invoke-RestMethod "$base/api/inbox" -TimeoutSec 15
Add-Type -AssemblyName System.Net.Http
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$client = [System.Net.Http.HttpClient]::new($handler)
try {
    $session = 'ses_e3a1a95f2ffe0higxExffXrm1A'
    $response = $client.GetAsync("$base/api/opencode/chat/$session").GetAwaiter().GetResult()
    try {
        if ([int]$response.StatusCode -ne 302 -or
            $response.Headers.Location.Authority -ne ([Uri]$registration.url).Authority -or
            -not $response.Headers.Location.AbsolutePath.EndsWith("/session/$session")) { throw 'Chat redirect does not use the discovered native service.' }
    } finally { $response.Dispose() }
} finally { $client.Dispose(); $handler.Dispose() }
"PASS: deployed API/UI, native model catalog ($($models.Count) entries), Inbox ($($inbox.Count) entries), migrated-chat redirect, no legacy watchdog and unchanged shared PID $ExpectedSharedPid"
