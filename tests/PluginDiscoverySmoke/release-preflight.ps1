param(
    [Parameter(Mandatory=$true)][string]$PreviousPackagePath,
    [Parameter(Mandatory=$true)][string]$PackagePath,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
$previous = [IO.Path]::GetFullPath($PreviousPackagePath)
$next = [IO.Path]::GetFullPath($PackagePath)
$report = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $report) { throw 'Use a new preflight report path.' }
foreach ($path in @($previous, $next)) { Assert-TodoGraphPlainPluginPath $path }
$beforeManifest = Get-Content -LiteralPath (Join-Path $previous 'plugin.json') -Raw | ConvertFrom-Json
$nextManifest = Get-Content -LiteralPath (Join-Path $next 'plugin.json') -Raw | ConvertFrom-Json
if ($beforeManifest.id -cne 'git-changes' -or $nextManifest.id -cne $beforeManifest.id -or [Version]$nextManifest.version -le [Version]$beforeManifest.version) {
    throw 'This addressed migration preflight requires the original and newer Diff packages.'
}
$installed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts/todo-graph/plugins/git-changes'))
$actualManifest = Get-Content -LiteralPath (Join-Path $installed 'plugin.json') -Raw | ConvertFrom-Json
if ($actualManifest.id -cne $beforeManifest.id -or $actualManifest.version -cne $beforeManifest.version) { throw 'Installed identity/version changed.' }
$binding = Get-TodoGraphInstalledPluginBinding $installed
if ($null -ne $binding.projectId -or (Test-Path -LiteralPath (Join-Path $installed 'disabled'))) { throw 'Expected the existing enabled global installation; ownership/disabled were not changed.' }
$files = @()
foreach ($file in Get-TodoGraphPluginFiles $previous) {
    $relative = $file.Substring($previous.TrimEnd('\','/').Length + 1)
    if ($relative -eq '.todograph-installation.json') { throw 'Previous must be a clean original, not a copied installed tree.' }
    $actual = Join-Path $installed $relative
    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if (-not (Test-Path -LiteralPath $actual -PathType Leaf) -or (Get-FileHash -LiteralPath $actual -Algorithm SHA256).Hash -cne $digest) { throw "Original managed file mismatch: $relative" }
    $files += [ordered]@{ path=$relative; sha256=$digest }
}
# This is read-only preparation, not the updater's authoritative admission. The
# updater repeats fingerprints and contract checks while holding both locks.
Assert-TodoGraphUpdateRequiresHost $previous $next
$catalog = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/plugins' -TimeoutSec 15
$running = @($catalog.plugins | Where-Object { $_.id -ceq $beforeManifest.id })
$runtimeErrors = @($catalog.errors | Where-Object { $_.id -ceq $beforeManifest.id })
$available = $running.Count -eq 1
if ($available) {
    if ($running[0].version -cne $beforeManifest.version -or $null -ne $running[0].ownerProjectId) { throw 'Running package/version/global binding differs from the verified original.' }
} elseif ($running.Count -ne 0 -or $runtimeErrors.Count -ne 1 -or $runtimeErrors[0].state -cne 'Failed') {
    throw 'Current runtime state is neither the verified running package nor an explicit failed-package state; inspect it before maintenance.'
}
New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($report)) -Force | Out-Null
[ordered]@{ capturedAt=[DateTimeOffset]::UtcNow.ToString('o'); previous=$previous; next=$next; installed=$installed;
    previousVersion=$beforeManifest.version; nextVersion=$nextManifest.version; global=$true; requiresHostUpdate=$true;
    managedFiles=$files; currentRuntimeAvailable=$available; currentRuntimeErrors=$runtimeErrors;
    readOnly=$true; authoritativeUpdateAdmission=$false } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $report -Encoding UTF8
Write-Host "PASS read-only package preflight: $($files.Count) original managed files match installed $($beforeManifest.version); host-contract change requires standard full updater. $report"
if (-not $available) { Write-Warning 'Current package is FAILED, not operational. This preflight verifies original files/identity only; the coordinated host+package update must restore availability.' }
