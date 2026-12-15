param([Parameter(Mandatory=$true)][string]$Output,[switch]$ExpectLegacyFailure)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$Output = [IO.Path]::GetFullPath($Output)
if ([IO.Directory]::Exists($Output)) { throw 'Choose a new owned output.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-update.ps1')
$old = Join-Path $Output 'old'; $new = Join-Path $Output 'new'; $installed = Join-Path $Output 'installed'
foreach ($directory in @($old,$new,(Join-Path $installed 'hash-proof'))) { [void][IO.Directory]::CreateDirectory((Join-Path $directory 'ui')) }
$oldJson = '{"id":"hash-proof","name":"Hash scope fixture","version":"1.0.0","apiVersion":1,"contributions":[{"slot":"page","entry":"ui/main.js","element":"hash-proof"}]}'
[IO.File]::WriteAllText((Join-Path $old 'plugin.json'), $oldJson)
[IO.File]::WriteAllText((Join-Path $new 'plugin.json'), $oldJson.Replace('1.0.0','1.1.0'))
[IO.File]::WriteAllText((Join-Path $old 'ui/main.js'), '// original fixture; never executed')
[IO.File]::WriteAllText((Join-Path $new 'ui/main.js'), '// new fixture; never executed')
$destination = Join-Path $installed 'hash-proof'
[IO.File]::Copy((Join-Path $old 'plugin.json'), (Join-Path $destination 'plugin.json'))
[IO.File]::Copy((Join-Path $old 'ui/main.js'), (Join-Path $destination 'ui/main.js'))
$binding = '{"projectId":"c87e7ebd-843e-48f0-bf0f-59a6d2fb401d","projectName":"Owned test fixture"}'
[IO.File]::WriteAllText((Join-Path $destination '.todograph-installation.json'), $binding)
[void][IO.Directory]::CreateDirectory((Join-Path $destination 'state'))
[IO.File]::WriteAllText((Join-Path $destination 'state/user.json'), '{"preserved":true}')
[IO.File]::WriteAllText((Join-Path $destination 'disabled'), 'human disabled marker')

# Reproduce a built-in module first imported into a short-lived nested scope.
# No live packages/processes/locks are changed; this script runs in its own PS5.1.
Remove-Module Microsoft.PowerShell.Utility -ErrorAction SilentlyContinue
& { Import-Module Microsoft.PowerShell.Utility -Scope Local -ErrorAction Stop }
# Some PS5.1 environments restore the export automatically. Inject the observed
# unavailable-unqualified-command boundary explicitly, while keeping the real
# module-qualified built-in and real package/SHA comparisons intact.
Import-Module Microsoft.PowerShell.Utility -Global -ErrorAction Stop
function global:Get-FileHash { throw [Management.Automation.CommandNotFoundException]::new('Owned fixture: Get-FileHash is unavailable through unqualified command resolution.') }
$originalHash = Get-TodoGraphPluginHash $destination @(Get-TodoGraphPluginFiles $destination)
try {
    $prepared = New-TodoGraphPluginUpdate -PackagePath $new -PreviousPackagePath $old -ExpectedVersion '1.0.0' -InstalledDirectory $installed -TransactionDirectory (Join-Path $Output 'transaction')
} catch {
    if (-not $ExpectLegacyFailure -or $_.Exception.Message -notmatch 'Get-FileHash') { throw }
    [IO.File]::WriteAllText((Join-Path $Output 'legacy-failure.txt'), ($_.Exception.Message + "`n" + $_.ScriptStackTrace))
    Write-Output 'PASS injected legacy unqualified Get-FileHash failure before any publication.'
    exit 0
}
if ($ExpectLegacyFailure) { throw 'Legacy failure was not reproduced in this environment.' }
$resolvedHash = Get-Command 'Microsoft.PowerShell.Utility\Get-FileHash' -ErrorAction Stop
if (-not ([IO.Path]::GetFullPath($resolvedHash.Module.Path)).StartsWith($PSHOME.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'SHA command was not resolved from the running interpreter.' }
if ($prepared.State -ne 'Prepared' -or $prepared.ExecutionPossible -or [IO.Directory]::Exists($prepared.Backup)) { throw 'Preparation unexpectedly published a package.' }
if ($originalHash -ne (Get-TodoGraphPluginHash $destination @(Get-TodoGraphPluginFiles $destination))) { throw 'Preparation modified installed fixture.' }
if ([IO.File]::ReadAllText((Join-Path $prepared.Directory '.todograph-installation.json')) -cne $binding -or
    [IO.File]::ReadAllText((Join-Path $prepared.Directory 'state/user.json')) -cne '{"preserved":true}' -or
    [IO.File]::ReadAllText((Join-Path $prepared.Directory 'disabled')) -cne 'human disabled marker') { throw 'Preserved ownership/data/disabled changed.' }
[IO.File]::WriteAllText((Join-Path $destination 'ui/main.js'), '// locally modified; must be rejected')
$refused = $false
try { $null = New-TodoGraphPluginUpdate -PackagePath $new -PreviousPackagePath $old -ExpectedVersion '1.0.0' -InstalledDirectory $installed -TransactionDirectory (Join-Path $Output 'mismatch') }
catch { if ($_.Exception.Message -notmatch 'managed file differs') { throw }; $refused = $true }
if (-not $refused) { throw 'SHA mismatch was not rejected.' }
[IO.File]::WriteAllText((Join-Path $Output 'result.json'), '{"passed":true,"preparedOnly":true,"preservedOwnershipDataDisabled":true,"managedMismatchRejected":true,"realPackagesChanged":false}')
Write-Output 'PASS explicit native Utility: real SHA256 preparation, mismatch refusal, ownership/data/disabled preserved, no publication.'
