$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
Assert-TodoGraphReleaseMetadata ([pscustomobject]@{})
Assert-TodoGraphReleaseMetadata ([pscustomobject]@{releasedAt=$null})
foreach ($value in @('2026-12-14T09:30:00Z','2026-12-14T09:30:00+00:00','2026-12-14T09:30:00.1234567Z')) {
    Assert-TodoGraphReleaseMetadata ([pscustomobject]@{releasedAt=$value})
}
foreach ($value in @($true,123,'','2026-12-14','2026-12-14T09:30:00','2026-12-14T09:30:00+03:00','2026-02-30T09:30:00Z','2026-12-14T09:30:00.12345678Z')) {
    $accepted = $true
    try { Assert-TodoGraphReleaseMetadata ([pscustomobject]@{releasedAt=$value}) } catch { $accepted = $false }
    if ($accepted) { throw 'Invalid release metadata accepted.' }
}
Write-Host 'PASS installer releasedAt: old unknown, UTC syntax/bounds/calendar/types. No package code execution.'
