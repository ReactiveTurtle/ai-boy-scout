param(
    [Parameter(Mandatory=$true)][string]$ReleaseRoot,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$BaseUrl = 'http://127.0.0.1:5207'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$release = Get-Content -LiteralPath (Join-Path $ReleaseRoot 'release-preparation.json') -Raw | ConvertFrom-Json
$outputPath = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $outputPath) { throw 'Use a new output directory; preserve previous evidence.' }
[IO.Directory]::CreateDirectory($outputPath) | Out-Null
$result = [ordered]@{ checkedAt=[DateTimeOffset]::UtcNow.ToString('o'); passed=$false; scope='runtime version and served UI bytes only'; visualVerified=$false; sizeFreshnessVerified=$false; writes=@(); expectedVersion=$release.version; expectedSha256=$release.uiSha256 }
try {
    $runtime = Invoke-RestMethod -Uri ($BaseUrl + '/api/plugins') -TimeoutSec 30
    $plugin = @($runtime.plugins | Where-Object id -eq 'git-worktrees')
    if ($plugin.Count -ne 1 -or $plugin[0].version -cne $release.version -or $plugin[0].runtimeMode -cne 'isolated-v1') { throw 'Expected running isolated release was not confirmed.' }
    $asset = @($plugin[0].contributions | Where-Object slot -eq 'repository.content')[0].entry
    if (-not $asset.StartsWith('/api/plugins/git-worktrees/assets/')) { throw 'Unexpected UI asset address.' }
    $result.asset = $asset
    $download = Join-Path $outputPath 'served-main.js'
    Invoke-WebRequest -Uri ($BaseUrl + $asset) -UseBasicParsing -TimeoutSec 30 -OutFile $download
    $result.actualSha256 = (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
    $packageHash = (Get-FileHash -LiteralPath (Join-Path $release.target 'ui/main.js') -Algorithm SHA256).Hash
    if ($result.actualSha256 -cne $release.uiSha256 -or $packageHash -cne $release.uiSha256) { throw 'Served/prepared UI does not match the frozen release receipt.' }
    $result.passed = $true
    Write-Output "PASS runtime $($release.version) and served UI SHA256 $($result.actualSha256). No size freshness or visual PASS claimed."
} catch { $result.error=$_.Exception.Message; throw }
finally { [IO.File]::WriteAllText((Join-Path $outputPath 'result.json'),($result | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false)) }
