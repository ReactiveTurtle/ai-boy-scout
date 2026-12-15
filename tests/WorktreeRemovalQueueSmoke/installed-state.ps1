param(
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Parameter(Mandatory = $true)][Guid]$RequestId,
    [Parameter(Mandatory = $true)][string]$Directory,
    [Parameter(Mandatory = $true)][string]$ExpectedHead,
    [string]$BaseUrl = 'http://127.0.0.1:5207',
    [string]$Output = 'artifacts/worktree-ignored-inventory/installed-state.json'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
# Read-only: never submit, acknowledge, cancel, or replay a deletion request.
$health = Invoke-RestMethod -Uri "$BaseUrl/api/health" -TimeoutSec 10
$page = Invoke-WebRequest -Uri "$BaseUrl/" -UseBasicParsing -TimeoutSec 10
if ($health.status -ne 'ok' -or $page.StatusCode -ne 200) { throw 'API/UI not ready.' }
$catalog = Invoke-RestMethod -Uri "$BaseUrl/api/plugins" -TimeoutSec 10
if (@($catalog.plugins | Where-Object { $_.id -eq 'git-worktrees' }).Count -ne 1) { throw 'Worktree plugin not confirmed loaded.' }
$prefix = "$BaseUrl/api/plugins/git-worktrees/projects/$ProjectId"
$queue = Invoke-RestMethod -Uri "$prefix/removal-queue" -TimeoutSec 10
$items = @($queue.items | Where-Object { $_.requestId -eq $RequestId.ToString() })
if ($items.Count -ne 1 -or $items[0].state -ne 'Unknown') { throw 'Original request state changed; inspect without replay.' }
if (-not [IO.Path]::GetFullPath($items[0].directory).Equals([IO.Path]::GetFullPath($Directory), [StringComparison]::OrdinalIgnoreCase)) { throw 'Request points to another directory.' }
if (-not (Test-Path -LiteralPath (Join-Path $Directory '.git'))) { throw 'Worktree directory missing.' }
$head = & git.exe --no-optional-locks -C $Directory rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $head.Trim() -ne $ExpectedHead) { throw 'Worktree HEAD changed.' }
$receiptMissing = $false
try { $null = Invoke-WebRequest -Uri "$prefix/receipts/$RequestId" -UseBasicParsing -TimeoutSec 10 }
catch {
    if ($null -ne $_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $receiptMissing = $true }
    else { throw }
}
if (-not $receiptMissing) { throw 'A mutation receipt exists; inspect it without replay.' }
$result = [ordered]@{
    passed = $true; observedAt = [DateTimeOffset]::UtcNow.ToString('o')
    apiReady = $true; uiReady = $true; pluginLoaded = $true
    requestId = $RequestId.ToString(); state = $items[0].state
    directory = $Directory; directoryExists = $true; head = $head.Trim()
    mutationReceiptAbsent = $true; readOnly = $true
}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Output))) | Out-Null
$json = $result | ConvertTo-Json
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Output), $json, [Text.UTF8Encoding]::new($false))
$json
