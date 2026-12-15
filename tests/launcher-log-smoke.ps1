$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../scripts/todograph-launcher-log.ps1')
$root = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/log-maintenance/launcher-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
[IO.File]::WriteAllText((Join-Path $root 'api.log'), 'legacy sentinel')
for ($i = 0; $i -lt 100; $i++) {
    Write-TodoGraphLauncherLog -Directory $root -Message ((([string][char]0x044F) * 20) + ('x' * 170)) -MaximumBytes 1024
}
$files = @(Get-ChildItem -LiteralPath $root -Filter 'launcher*.log')
if ($files.Count -gt 2 -or @($files | Where-Object Length -gt 1024).Count) { throw 'Launcher size/count budget failed.' }
if ([IO.File]::ReadAllText((Join-Path $root 'api.log')) -ne 'legacy sentinel') { throw 'Launcher touched legacy history.' }
$previous = Join-Path $root 'launcher.previous.log'
[IO.File]::SetLastWriteTimeUtc($previous, [datetime]::UtcNow.AddDays(-20))
Write-TodoGraphLauncherLog -Directory $root -Message 'age check' -MaximumBytes 1024
if ((Test-Path -LiteralPath $previous) -and (Get-Item -LiteralPath $previous).LastWriteTimeUtc -lt [datetime]::UtcNow.AddDays(-14)) { throw 'Old launcher file survived.' }
Write-Host "PASS: bounded UTF8 launcher count/size/age and legacy preservation: $root"
. (Join-Path $PSScriptRoot '../scripts/todograph-legacy-log-cleanup.ps1')
$fixture = Join-Path $root 'cleanup-fixture'
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$legacy = Join-Path $fixture 'api.log'
[IO.File]::WriteAllText($legacy, 'approved disposable historical log')
[IO.File]::WriteAllText((Join-Path $fixture 'state.db'), 'untouched')
$savedSession = $env:BOY_SCOUT_UPDATE_SESSION
$savedMode = $env:BOY_SCOUT_UPDATE_MODE
try {
    $env:BOY_SCOUT_UPDATE_SESSION = $null
    $refused = $false
    try { Remove-TodoGraphLegacyApiLog -Directory $fixture -StartedAfter ([datetime]::UtcNow.AddMinutes(-1)) } catch { $refused = $true }
    if (-not $refused -or -not (Test-Path $legacy)) { throw 'Cleanup did not require exclusive update admission.' }
    # Simulate the wrapper contract only inside this disposable fixture. No real
    # application stop, production log path or update lock is used by this test.
    $env:BOY_SCOUT_UPDATE_SESSION = 'fixture-only'
    $env:BOY_SCOUT_UPDATE_MODE = 'Exclusive'
    $refused = $false
    try { Remove-TodoGraphLegacyApiLog -Directory $fixture -StartedAfter ([datetime]::UtcNow.AddMinutes(-1)) } catch { $refused = $true }
    if (-not $refused -or -not (Test-Path $legacy)) { throw 'Cleanup accepted missing replacement logs.' }
    $replacement = Join-Path $fixture 'host-20261207.log'
    [IO.File]::WriteAllText($replacement, "2000-01-01 00:00:00.000 +00:00 [INF] stale replacement`n")
    $refused = $false
    try { Remove-TodoGraphLegacyApiLog -Directory $fixture -StartedAfter ([datetime]::UtcNow.AddMinutes(-1)) } catch { $refused = $true }
    if (-not $refused -or -not (Test-Path $legacy)) { throw 'Cleanup accepted a stale replacement log.' }
    $timestamp = [datetimeoffset]::Now.ToString('yyyy-MM-dd HH:mm:ss.fff zzz', [Globalization.CultureInfo]::InvariantCulture)
    # Keep the new writer open: stale FindFirstFile metadata must not reject a
    # real replacement. Inspect stream data, not cached directory-entry size.
    $replacementWriter = [IO.File]::Open($replacement, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
    $line = [Text.Encoding]::UTF8.GetBytes("$timestamp [INF] bounded replacement`n")
    $replacementWriter.Write($line, 0, $line.Length)
    $replacementWriter.Flush()
    $writer = [IO.File]::Open($legacy, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
    try {
        $refused = $false
        try { Remove-TodoGraphLegacyApiLog -Directory $fixture -StartedAfter ([datetime]::UtcNow.AddMinutes(-1)) } catch { $refused = $true }
        if (-not $refused) { throw 'Cleanup deleted an active writer file.' }
    } finally { $writer.Dispose() }
    try { Remove-TodoGraphLegacyApiLog -Directory $fixture -StartedAfter ([datetime]::UtcNow.AddMinutes(-1)) } finally { $replacementWriter.Dispose() }
    if ((Test-Path $legacy) -or [IO.File]::ReadAllText((Join-Path $fixture 'state.db')) -ne 'untouched') { throw 'Cleanup allowlist failed.' }
} finally {
    $env:BOY_SCOUT_UPDATE_SESSION = $savedSession
    $env:BOY_SCOUT_UPDATE_MODE = $savedMode
}
Write-Host 'PASS: explicit legacy cleanup guards, writer refusal and exact-file deletion in disposable fixture.'
