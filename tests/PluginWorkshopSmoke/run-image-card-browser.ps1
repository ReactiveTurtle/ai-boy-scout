param(
    [Parameter(Mandatory=$true)][string]$PlaywrightModule,
    [string]$Base = 'http://127.0.0.1:5207',
    [switch]$CandidateUi,
    [switch]$RestoreFailure,
    [string]$HistoryInstalledDirectory
)
$ErrorActionPreference = 'Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!(Test-Path -LiteralPath $PlaywrightModule)) { throw 'Pass an existing reviewed Playwright module.' }
$origin = [Uri]$Base
if ($origin.Scheme -ne 'http' -or $origin.Host -ne '127.0.0.1' -or $origin.AbsolutePath -ne '/' -or $origin.Query -or $origin.Fragment) { throw 'Use the explicit loopback host origin only.' }
$logs = Join-Path $root ('artifacts/plugin-workshop/card-browser-run-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($logs) | Out-Null
if ($HistoryInstalledDirectory -and ($RestoreFailure -or $CandidateUi)) { throw 'Installed history check cannot be combined with restore/candidate fixtures.' }
$script = if ($HistoryInstalledDirectory) { 'history-storage-installed-browser.mjs' } elseif ($RestoreFailure) { 'image-restore-browser.mjs' } else { 'images-installed.mjs' }
$arguments = @(('"' + (Join-Path $PSScriptRoot $script) + '"'), ('"' + $PlaywrightModule + '"'))
if ($HistoryInstalledDirectory) {
    $evidence = [IO.Path]::GetFullPath((Join-Path $root $HistoryInstalledDirectory))
    $evidenceRoot = [IO.Path]::GetFullPath((Join-Path $root 'artifacts/plugin-workshop')) + [IO.Path]::DirectorySeparatorChar
    if (!$evidence.StartsWith($evidenceRoot, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath (Join-Path $evidence 'before.json'))) { throw 'Use an existing owned workshop baseline directory.' }
    $arguments += '"' + $evidence + '"'
}
$arguments += '"' + $Base + '"'
if ($CandidateUi) { $arguments += '--candidate-ui' }
$process = Start-Process -FilePath (Get-Command node.exe).Source -ArgumentList $arguments -WorkingDirectory $root -NoNewWindow -PassThru `
    -RedirectStandardOutput (Join-Path $logs 'stdout.log') -RedirectStandardError (Join-Path $logs 'stderr.log')
$null = $process.Handle
try {
    if (!$process.WaitForExit(150000)) {
        # Retained Process handle identifies our exact child, not a process found by name.
        if (!$process.HasExited) { & taskkill.exe /PID $process.Id /T /F | Out-Null }
        if (!$process.WaitForExit(5000)) { throw "Owned browser cleanup is unconfirmed. PID $($process.Id), logs $logs" }
        throw "Owned Chrome scenario exceeded 150 seconds; stopped only this test tree. Logs: $logs"
    }
    if ($process.ExitCode -ne 0) { throw "Image-card browser failed (exit $($process.ExitCode)). Logs: $logs" }
} finally {
    Get-Content -LiteralPath (Join-Path $logs 'stdout.log') -ErrorAction SilentlyContinue | Write-Output
    Get-Content -LiteralPath (Join-Path $logs 'stderr.log') -ErrorAction SilentlyContinue | Write-Output
    $process.Dispose()
}
