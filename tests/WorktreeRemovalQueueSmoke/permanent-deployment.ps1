param([ValidateSet('Before','After')][string]$Phase = 'Before')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath('artifacts/permanent-removal-a82f19')
$file = Join-Path $root 'deployment-before.json'
$base = 'http://127.0.0.1:5207'
$project = '37db93da-0111-4b8f-ba22-db7b003d91bb'
$request = 'f0f84b3f-6611-4c41-8e67-fd29ce60794d'
function Get-Api([string]$Path) { Invoke-RestMethod -Uri ($base + $Path) -TimeoutSec 20 }
function Target {
    $job = (Get-Api "/api/plugins/git-worktrees/projects/$project/removal-queue").items | Where-Object requestId -eq $request
    if (-not $job) { throw 'Original user operation missing; never create a substitute.' }
    [ordered]@{ requestId=$job.requestId; directory=$job.directory; branch=$job.branch; state=$job.state;
        decisionId=$job.archive.decisionId; mutationId=$job.archive.mutationId; inboxId=$job.archive.inboxId;
        archives=@($job.archive.archives | ForEach-Object { [ordered]@{ id=$_.id; path=$_.path; keepUntil=$_.keepUntil } }) }
}
$plugins = Get-Api '/api/plugins'
$plugin = $plugins.plugins | Where-Object id -eq git-worktrees
$target = Target
if ($Phase -eq 'Before') {
    if (Test-Path -LiteralPath $file) { throw 'Preflight already exists; preserve the original operation ID.' }
    if ($plugin.version -ne '2.0.10' -or $plugin.runtimeMode -ne 'isolated-v1') { throw 'Installed baseline changed. Recheck the clean original before Update.' }
    if ($target.state -ne 'AwaitingDecision') { throw 'User operation changed. No update assumption or deletion is authorized by this check.' }
    [ordered]@{ capturedAt=[DateTimeOffset]::UtcNow; operationId=[Guid]::NewGuid().ToString(); expectedVersion=$plugin.version;
        original=[IO.Path]::GetFullPath('artifacts/worktree-compact/ui-release-dc416b-r1/git-worktrees');
        package=[IO.Path]::GetFullPath('artifacts/permanent-removal-a82f19/release-v12-final/git-worktrees');
        target=$target; plugins=$plugins.plugins } | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath $file -Encoding UTF8
    Write-Output "PASS preflight, preserved original user decision. $file"
    return
}
$before = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
if ($plugin.version -ne '2.0.12') { throw 'New package is not running.' }
if (($before.target | ConvertTo-Json -Depth 8 -Compress) -cne ($target | ConvertTo-Json -Depth 8 -Compress)) { throw 'The target decision changed; inspect it without retrying deletion.' }
$neighbors = @($plugins.plugins | Where-Object id -ne git-worktrees | Select-Object id,version,runtimeMode,ownerProjectId)
$oldNeighbors = @($before.plugins | Where-Object id -ne git-worktrees | Select-Object id,version,runtimeMode,ownerProjectId)
if (($neighbors | ConvertTo-Json -Depth 5 -Compress) -cne ($oldNeighbors | ConvertTo-Json -Depth 5 -Compress)) { throw 'Neighbor plugin versions changed; do not attribute an unchecked combined state to this update.' }
$entry = @($plugin.contributions)[0].entry
$served = Invoke-WebRequest -UseBasicParsing -Uri ($base + $entry) -TimeoutSec 20
$bytes = $served.RawContentStream.ToArray()
$hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','')
$expected = (Get-FileHash -LiteralPath (Join-Path $before.package 'ui/main.js') -Algorithm SHA256).Hash
if ($hash -cne $expected) { throw 'Served UI is not the prepared release.' }
[ordered]@{ apiPassed=$true; browserPassed=$false; version=$plugin.version; uiSha256=$hash; targetUnchanged=$true; neighborsUnchanged=$true; writes=0; target=$target } |
    ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $root 'deployment-after-api.json') -Encoding UTF8
Write-Output 'PASS actual runtime2.0.12, exact served UI, original user decision/archives and neighbor versions unchanged. This is not browser/visual proof.'
