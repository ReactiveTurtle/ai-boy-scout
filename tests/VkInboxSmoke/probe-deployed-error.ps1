$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
$base = 'http://127.0.0.1:5207'
$before = Invoke-RestMethod -Uri "$base/api/settings/vk" -TimeoutSec 10
if ($before.configured) { throw 'Diagnostic probe requires an unconfigured VK channel; existing configuration was left untouched.' }

# Intentionally invalid test data, never a user credential. The VK read must reject it before saving settings.
$body = @{ groupId = 1; token = 'diagnostic-intentionally-invalid-community-token'; appUrl = $null } | ConvertTo-Json
$status = 0
$problem = $null
try {
    $response = Invoke-WebRequest -Uri "$base/api/settings/vk" -Method Put -ContentType 'application/json' -Body $body -UseBasicParsing -TimeoutSec 25
    $status = [int]$response.StatusCode
} catch {
    if (-not $_.Exception.Response) { throw 'No HTTP response from installed VK settings API.' }
    $status = [int]$_.Exception.Response.StatusCode
    $reader = [System.IO.StreamReader]::new($_.Exception.Response.GetResponseStream())
    try { $problem = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
}
if ($status -ne 502) { throw "Expected rejected diagnostic token (502); actual HTTP $status. No real credential was used." }
$detail = [string]$problem.detail
if ($detail -notmatch 'groups\.getById; [^;]+: \d+; HTTP: \d+' -or $detail.Contains('diagnostic-intentionally-invalid')) {
    throw 'Installed rejection lacks safe method/code diagnostics or reflects the placeholder credential.'
}
$after = Invoke-RestMethod -Uri "$base/api/settings/vk" -TimeoutSec 10
if ($after.configured -or $after.connected) { throw 'Unexpected diagnostic connection persistence.' }
Write-Host "PASS: installed API -> real VK rejects known invalid diagnostic token, preserves unconfigured state and exposes only safe diagnostics: $detail"
