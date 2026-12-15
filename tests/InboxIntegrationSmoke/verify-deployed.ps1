param(
    [Parameter(Mandatory = $true)]
    [string]$BaseUrl,
    [Guid]$ProcessId
)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your SessionId.' }
$address = [Uri]$BaseUrl
if (-not $address.IsAbsoluteUri -or $address.Scheme -ne 'http' -or -not $address.IsLoopback) { throw 'Pass the local HTTP application address.' }
$base = $BaseUrl.TrimEnd('/')
$health = Invoke-RestMethod "$base/api/health" -TimeoutSec 10
if ($health.status -ne 'ok') { throw 'API health failed.' }
$notifications = Invoke-RestMethod "$base/api/inbox/notifications?limit=1" -TimeoutSec 10
if (-not ($notifications.PSObject.Properties.Name -contains 'items')) { throw 'Inbox module API is not installed.' }
$feed = Invoke-RestMethod "$base/api/inbox/entries" -TimeoutSec 20
$invalidNativeCards = @($feed.items | Where-Object { $_.id -like 'v2_*' -and [string]::IsNullOrWhiteSpace($_.projectDirectory) })
if ($invalidNativeCards.Count -ne 0) { throw 'Native Inbox request lost its origin directory.' }
$page = Invoke-WebRequest "$base/inbox" -UseBasicParsing -TimeoutSec 10
if ($page.StatusCode -ne 200) { throw 'UI is not HTTP-ready.' }
$main = [regex]::Match($page.Content, 'src="(main-[^"/]+\.js)"').Groups[1].Value
if (-not $main) { throw 'Main UI asset not found.' }
$asset = Invoke-WebRequest "$base/$main" -UseBasicParsing -TimeoutSec 10
if (-not $asset.Content.Contains('inbox/entries')) { throw 'Installed UI does not use the module feed.' }
$output = Join-Path 'artifacts/inbox-deployed' ([Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory((Join-Path (Get-Location).Path $output)) | Out-Null
@{ status = 'PASS'; baseUrl = $base; moduleApi = 'available'; mainAsset = $main; nativeCardsWithEmptyDirectory = 0; modifyingHttpRequests = 0 } |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'result.json') -Encoding UTF8
Write-Host "PASS: installed API/UI/module feed asset; no notification, task or permission mutations."
Write-Host "Evidence: $output"
