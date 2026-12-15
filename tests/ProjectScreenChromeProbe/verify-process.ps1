$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
. ./tests/ProjectScreenChromeProbe/process.ps1
$output = Join-Path 'artifacts/project-screen-chrome' ('process-selftest-' + [Guid]::NewGuid().ToString('N'))
foreach ($code in @(0, 7)) {
    $directory = Join-Path $output ([string]$code)
    $record = Invoke-OwnedProbeProcess -Arguments ('-e "process.stdout.write(''out'');process.stderr.write(''err'');process.exit(' + $code + ')"') -Output $directory -TimeoutMilliseconds 10000
    if ($record.exitCode -ne $code) { throw ('Exit code mismatch: ' + $record.exitCode + ' expected ' + $code) }
    if ([IO.File]::ReadAllText([IO.Path]::GetFullPath((Join-Path $directory 'probe.stdout.log'))) -cne 'out') { throw 'stdout was not preserved.' }
    if ([IO.File]::ReadAllText([IO.Path]::GetFullPath((Join-Path $directory 'probe.stderr.log'))) -cne 'err') { throw 'stderr was not preserved.' }
}
Write-Output ('PASS owned Node exit0/exit7/stdout/stderr, no Chrome started. ' + $output)
