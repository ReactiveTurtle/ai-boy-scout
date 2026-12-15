param()
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Read-only postcondition check for the separately approved original operation.
# Never sends a reply, retries deletion, stops a process, or mutates Git.
$preflight = Get-Content -Raw -Encoding UTF8 'artifacts/worktree-locking-processes/removal-after-mcp-preflight-c47a8d.json' | ConvertFrom-Json
$jobId = '5db364e1-485f-4958-be6b-8a5ab92c301b'
$base = 'http://127.0.0.1:5207/api/plugins/git-worktrees/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/removal-queue'
$deadline = [DateTime]::UtcNow.AddSeconds(90)
do {
    $job = (Invoke-RestMethod $base).items | Where-Object { $_.requestId -eq $jobId }
    if (-not $job) { throw 'Original operation missing from history.' }
    if ($job.state -notin @('Running', 'Waiting')) { break }
    Start-Sleep -Milliseconds 500
} while ([DateTime]::UtcNow -lt $deadline)
$target = $preflight.job.directory
$folderAbsent = -not (Test-Path -LiteralPath $target)
$listing = git -C C:\projects\service-management worktree list --porcelain
if ($LASTEXITCODE -ne 0) { throw 'Cannot read Git registration.' }
$registrationAbsent = -not @($listing | Where-Object { $_ -like 'worktree *' -and $_.Substring(9).Replace('/', '\').TrimEnd('\') -eq $target.TrimEnd('\') }).Count
$head = git -C C:\projects\service-management rev-parse --verify ('refs/heads/' + $preflight.job.branch)
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve preserved branch.' }
$archives = @($preflight.archives | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.path -Algorithm SHA256 -ErrorAction Stop).Hash
    [pscustomobject]@{ id = $_.id; path = $_.path; hashUnchanged = $hash -eq $_.hash }
})
$service = Get-Process -Id 10012 -ErrorAction Stop
$serviceUnchanged = $service.StartTime.ToUniversalTime().ToFileTimeUtc() -eq ([DateTimeOffset]::Parse('2026-11-27T13:45:06.4530988+00:00')).ToFileTime()
$result = [pscustomobject]@{
    passed = $job.state -eq 'Completed' -and $folderAbsent -and $registrationAbsent -and $head -eq $preflight.head -and $serviceUnchanged -and -not @($archives | Where-Object { -not $_.hashUnchanged }).Count
    job = $job; folderAbsent = $folderAbsent; registrationAbsent = $registrationAbsent
    branch = $preflight.job.branch; head = $head; archives = $archives
    sharedServicePid = $service.Id; sharedServiceUnchanged = $serviceUnchanged; writes = 0
}
$result | ConvertTo-Json -Depth 14 | Set-Content -Encoding UTF8 'artifacts/worktree-locking-processes/removal-after-mcp-result-c47a8d.json'
if (-not $result.passed) { throw ('Removal postconditions not confirmed. State=' + $job.state + '; inspect saved result. No action was repeated.') }
Write-Output 'PASS actual queue Completed; folder and registration absent; branch HEAD and original archive hashes unchanged; shared OpenCode PID/creation unchanged. Read-only verification.'
