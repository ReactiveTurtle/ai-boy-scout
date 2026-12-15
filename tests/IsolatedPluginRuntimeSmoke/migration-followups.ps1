$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$fixture = Join-Path (Get-Location) 'artifacts/worktree-removal-queue/ab4c385a75c74979924465b8a6f952fe'
$jobs = [IO.File]::ReadAllText((Join-Path $fixture 'queue/queue.json')) | ConvertFrom-Json
$job = @($jobs | Where-Object { $_.request.requestId -eq '667a8d9f-ccc2-4511-9fdd-3c1e24b5a158' })
if ($job.Count -ne 1) { throw 'Expected one original owned-fixture job; do not infer another target.' }
dotnet run --project tests/WorktreeRemovalQueueSmoke -- --read-only-timing $job[0].repository $job[0].request.directory
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/ApplicationLaunchPluginSmoke -- --package artifacts/launch-isolated-migration-82a4d1f6/application-launch
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderContractSmoke -- artifacts/launch-isolated-migration-82a4d1f6/service-management-launch C:/projects/service-management/.todograph/plugins/service-management-launch/verification-cases.json --engine-package artifacts/launch-isolated-migration-82a4d1f6/application-launch
exit $LASTEXITCODE
