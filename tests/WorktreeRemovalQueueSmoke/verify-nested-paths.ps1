param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [switch]$Browser,
    [ValidateSet('path-guards', 'archive-external', 'archive-nested', 'recovery-external', 'recovery-nested', 'missing-nested', 'recovery-nested-chrome')][string[]]$Profile = @()
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
$env:WORKTREE_REMOVAL_TEST_PACKAGE = [IO.Path]::GetFullPath($PackagePath)
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose a new output directory; keep previous evidence.' }
New-Item -ItemType Directory -Path $output | Out-Null
$profiles = @(
    @{ Name = 'path-guards'; Arguments = @('--path-guards-only') },
    @{ Name = 'archive-external'; Arguments = @('--archive-removal-only') },
    @{ Name = 'archive-nested'; Arguments = @('--archive-removal-only', '--nested-layout') },
    @{ Name = 'recovery-external'; Arguments = @('--recovery-only') },
    @{ Name = 'recovery-nested'; Arguments = @('--recovery-only', '--nested-layout') },
    @{ Name = 'missing-nested'; Arguments = @('--missing-only', '--nested-layout') }
)
if ($Browser) {
    if (-not $env:PLAYWRIGHT_MODULE) { throw 'Set PLAYWRIGHT_MODULE to the existing Playwright installation.' }
    $profiles += @{ Name = 'recovery-nested-chrome'; Arguments = @('--recovery-only', '--nested-layout', '--browser') }
}
if ($Profile.Count -gt 0) {
    if ($Profile -contains 'recovery-nested-chrome' -and -not $Browser) { throw 'The Chrome profile requires -Browser.' }
    $profiles = @($profiles | Where-Object { $Profile -contains $_.Name })
}
$results = @()
foreach ($run in $profiles) {
    $arguments = @('run', '--project', 'tests/WorktreeRemovalQueueSmoke', '--') + $run.Arguments
    # Native stderr is evidence, not a PowerShell exception that should prevent
    # saving the failed profile's exit code. Nonzero still stops the entire run.
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $output ($run.Name + '.log'))
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousPreference }
    $results += [ordered]@{ profile = $run.Name; exitCode = $code }
    [ordered]@{ package = $env:WORKTREE_REMOVAL_TEST_PACKAGE; profiles = $results } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'result.json') -Encoding UTF8
    if ($code -ne 0) { exit $code }
}
